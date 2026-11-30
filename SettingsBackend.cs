using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ScreenSplit;

public interface ISettingsBackend
{
    Task<AppSettings> SaveLayoutsAsync(Dictionary<string, MonitorLayout> layouts);
    Task<AppSettings> SetEnabledAsync(bool enabled);
    Task<AppSettings> SetLanguageAsync(string language);
}

// The background process is the only writer. A stale editor cannot overwrite a tray pause.
internal sealed class SettingsService : ISettingsBackend
{
    private readonly SettingsStore _store;
    private readonly Action<AppSettings> _apply;
    public AppSettings Current { get; private set; }
    public event Action? Changed;
    public SettingsService(AppSettings settings, SettingsStore store, Action<AppSettings> apply)
    { Current = settings; _store = store; _apply = apply; }

    public Task<AppSettings> SaveLayoutsAsync(Dictionary<string, MonitorLayout> layouts) =>
        Task.FromResult(Commit(Current.WithLayouts(layouts)));
    public Task<AppSettings> SetEnabledAsync(bool enabled)
    {
        var next = Current.Clone(); next.Enabled = enabled;
        return Task.FromResult(Commit(next));
    }
    public Task<AppSettings> SetLanguageAsync(string language)
    {
        var next = Current.Clone(); next.Language = language;
        return Task.FromResult(Commit(next, applyLayout: false));
    }
    private AppSettings Commit(AppSettings next, bool applyLayout = true)
    {
        // Do not change live behavior if persistence fails.
        _store.Save(next);
        if (applyLayout) _apply(next);
        Current = next;
        Changed?.Invoke();
        return next.Clone();
    }
}
