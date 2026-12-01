using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenSplit;

internal static class HostProtocol
{
    public const int Version = 1;
}

// Missing versions deserialize as zero so a legacy peer cannot appear compatible.
internal sealed record HostRequest(string Command, bool Enabled = false, Dictionary<string, MonitorLayout>? Layouts = null,
    string? Language = null, int ProtocolVersion = 0);
internal sealed record HostResponse(bool Success, AppSettings? Settings = null, string? Error = null, int ProtocolVersion = 0);

internal sealed class HostRequestHandler
{
    private readonly SettingsService _settings;
    public HostRequestHandler(SettingsService settings) => _settings = settings;
    public async Task<HostResponse> HandleAsync(HostRequest request) => request.Command switch
    {
        "status" or "shutdown" => new(true, _settings.Current.Clone()),
        "enabled" => new(true, await _settings.SetEnabledAsync(request.Enabled)),
        "language" when request.Language is not null => new(true, await _settings.SetLanguageAsync(request.Language)),
        "layouts" when request.Layouts is not null => new(true, await _settings.SaveLayoutsAsync(request.Layouts)),
        _ => new(false, Error: Localization.Current["ErrorUnsupportedCommand"])
    };
}

internal sealed class HostConnection : ISettingsBackend
{
    private readonly string _pipeName;
    private readonly bool _startIfMissing;
    public HostConnection(string? pipeName = null, bool startIfMissing = true)
    { _pipeName = pipeName ?? AppIdentity.PipeName; _startIfMissing = startIfMissing; }
    public Task<AppSettings> GetSettingsAsync() => SendAsync(new("status"));
    public Task<AppSettings> SaveLayoutsAsync(Dictionary<string, MonitorLayout> layouts) => SendAsync(new("layouts", Layouts: layouts));
    public Task<AppSettings> SetEnabledAsync(bool enabled) => SendAsync(new("enabled", enabled));
    public Task<AppSettings> SetLanguageAsync(string language) => SendAsync(new("language", Language: language));
    public Task<AppSettings> ShutdownAsync() => SendAsync(new("shutdown"));
    private async Task<AppSettings> SendAsync(HostRequest request)
    {
        using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(250).ConfigureAwait(false); }
        catch (TimeoutException) when (_startIfMissing)
        {
            using var started = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--background")
                { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            await pipe.ConnectAsync(5000).ConfigureAwait(false);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        async Task<HostResponse> ExchangeAsync(HostRequest message)
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(message with { ProtocolVersion = HostProtocol.Version }).AsMemory(), timeout.Token).ConfigureAwait(false);
            string? line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            return (line is null ? null : JsonSerializer.Deserialize<HostResponse>(line))
                ?? throw new IOException(Localization.Current["ErrorDisconnected"]);
        }
        // Negotiate on the same connection before any settings change can reach the host.
        var hello = await ExchangeAsync(new("hello")).ConfigureAwait(false);
        if (!hello.Success || hello.ProtocolVersion != HostProtocol.Version)
            throw new IOException(Localization.Current["ErrorHostVersion"]);
        var response = await ExchangeAsync(request).ConfigureAwait(false);
        if (response.ProtocolVersion != HostProtocol.Version) throw new IOException(Localization.Current["ErrorHostVersion"]);
        if (!response.Success) throw new IOException(response.Error ?? Localization.Current["ErrorDisconnected"]);
        return response.Settings ?? new();
    }
}

internal sealed class HostServer : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SynchronizationContext _context;
    private readonly Func<HostRequest, Task<HostResponse>> _handler;
    private readonly string _pipeName;
    private readonly Task _loop;
    public event Action? ShutdownRequested;
    public HostServer(SynchronizationContext context, Func<HostRequest, Task<HostResponse>> handler, string? pipeName = null)
    {
        _context = context; _handler = handler; _pipeName = pipeName ?? AppIdentity.PipeName;
        _loop = ServeAsync();
    }
    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                var hello = await ReadRequestAsync(reader, timeout.Token).ConfigureAwait(false);
                bool compatible = hello.Command == "hello" && hello.ProtocolVersion == HostProtocol.Version;
                await writer.WriteLineAsync(JsonSerializer.Serialize(new HostResponse(compatible,
                    Error: compatible ? null : Localization.Current["ErrorHostVersion"], ProtocolVersion: HostProtocol.Version)).AsMemory(), timeout.Token).ConfigureAwait(false);
                if (!compatible) continue;
                var request = await ReadRequestAsync(reader, timeout.Token).ConfigureAwait(false);
                if (request.ProtocolVersion != HostProtocol.Version)
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new HostResponse(false,
                        Error: Localization.Current["ErrorHostVersion"], ProtocolVersion: HostProtocol.Version)).AsMemory(), timeout.Token).ConfigureAwait(false);
                    continue;
                }
                var completion = new TaskCompletionSource<HostResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                _context.Post(async _ =>
                {
                    if (_stop.IsCancellationRequested) { completion.TrySetCanceled(); return; }
                    try { completion.TrySetResult(await _handler(request)); }
                    catch (Exception ex) { completion.TrySetResult(new(false, Error: ex.Message)); }
                }, null);
                var response = await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
                await writer.WriteLineAsync(JsonSerializer.Serialize(response with { ProtocolVersion = HostProtocol.Version }).AsMemory(), timeout.Token).ConfigureAwait(false);
                if (request.Command == "shutdown" && response.Success) _context.Post(_ => ShutdownRequested?.Invoke(), null);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or JsonException)
            {
                if (!_stop.IsCancellationRequested) CrashLog.Write("ipc", ex);
            }
            catch (Exception ex)
            {
                CrashLog.Write("ipc-fatal", ex);
                _context.Post(_ => throw new InvalidOperationException(Localization.Current["ErrorIpcFatal"], ex), null);
                break;
            }
        }
    }
    private static async Task<HostRequest> ReadRequestAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        // Bound local requests as well; never accept paths, arbitrary commands, or code.
        var buffer = new char[128 * 1024];
        int count = 0;
        while (count < buffer.Length)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(count, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0 || buffer[count] == '\n') break;
            count += read;
        }
        if (count == buffer.Length) throw new InvalidDataException(Localization.Current["ErrorRequestTooLarge"]);
        return JsonSerializer.Deserialize<HostRequest>(new string(buffer, 0, count))
            ?? throw new InvalidDataException(Localization.Current["ErrorRequestEmpty"]);
    }
    public void Dispose() => _stop.Cancel();
}
