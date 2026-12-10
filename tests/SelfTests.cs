using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ScreenSplit;

internal static class SelfTests
{
    private static StreamWriter? _log;
    private static int _passed;
    public static int RunFixture(bool wpf)
    {
        if (wpf)
        {
            var app = new System.Windows.Application();
            var window = new Window { Title = "ScreenSplit verification · WPF", Width = 420, Height = 300,
                Content = new System.Windows.Controls.TextBlock { Text = "ScreenSplit window verification", FontSize = 22, Margin = new Thickness(30) } };
            window.SourceInitialized += (_, _) => Native.SetProp(new System.Windows.Interop.WindowInteropHelper(window).Handle, "ScreenSplit.Ignore", 1);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            timer.Tick += (_, _) => { timer.Stop(); Native.ShowWindow(new System.Windows.Interop.WindowInteropHelper(window).Handle, 5); };
            timer.Start();
            return app.Run(window);
        }
        Forms.Application.EnableVisualStyles();
        using var form = new Forms.Form { Text = "ScreenSplit verification · WinForms", Width = 420, Height = 300 };
        form.HandleCreated += (_, _) => Native.SetProp(form.Handle, "ScreenSplit.Ignore", 1);
        form.Controls.Add(new Forms.Label { Text = "ScreenSplit window verification", Dock = Forms.DockStyle.Fill, TextAlign = System.Drawing.ContentAlignment.MiddleCenter });
        using var showTimer = new Forms.Timer { Interval = 200 };
        showTimer.Tick += (_, _) => { showTimer.Stop(); Native.ShowWindow(form.Handle, 5); }; showTimer.Start();
        Forms.Application.Run(form);
        return 0;
    }
    public static int Run(bool coreOnly = false, bool pointerResize = false)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "self-test.log");
        using var log = new StreamWriter(path, false) { AutoFlush = true }; _log = log;
        try
        {
            GeometryTests();
            EditorStateTests();
            EditorConstraintTests();
            PersistenceTests();
            LayoutValidationTests();
            OrientationCapacityTests();
            LocalizationTests();
            ProtocolTests();
            ProtocolCompatibilityTests();
            EventQueueTests();
            if (coreOnly) { Log($"PASS: {_passed} checks"); return 0; }
            var monitors = Native.Monitors();
            Assert(monitors.Count > 0, "Detect physical monitors");
            foreach (var monitor in monitors) Log($"MONITOR {monitor.DeviceName}: bounds={monitor.Bounds}, work={monitor.WorkArea}");
            foreach (string arguments in new[] { "--test-window", "--test-window --wpf",
                         "--test-chromium-window", "--test-chromium-window --frameless" })
                ResizeRegression(monitors, arguments, pointerResize);
            var settings = new AppSettings();
            foreach (var m in monitors) settings.Monitors[m.StableId] = new() { Root = LayoutNode.Preset(m.IsPortrait ? LayoutPreset.TwoRows : LayoutPreset.TwoColumns) };
            // Test the hook across process boundaries, using both common desktop window frameworks.
            foreach (bool wpf in new[] { false, true })
            {
                using var fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--test-window" + (wpf ? " --wpf" : "")) { UseShellExecute = false })!;
                using var manager = new WindowManager(settings, new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher), (uint)fixture.Id);
                manager.Notice += notice => Log("NOTICE " + notice);
                try
                {
                    WaitUntil(() => { fixture.Refresh(); return fixture.MainWindowHandle != 0; }, "fixture startup");
                    nint hwnd = fixture.MainWindowHandle;
                    foreach (var monitor in monitors)
                    {
                        var layout = settings.For(monitor);
                        var zones = LayoutGeometry.Zones(layout.Root, monitor.WorkArea);
                        foreach (var zone in zones)
                        {
                            Native.ShowWindow(hwnd, Native.SW_RESTORE); Pump(200);
                            var r = zone.Bounds;
                            var normal = new PixelRect(r.X + r.Width / 4, r.Y + r.Height / 4, Math.Min(400, r.Width / 2), Math.Min(300, r.Height / 2));
                            Native.SetWindowPos(hwnd, 0, normal.X, normal.Y, normal.Width, normal.Height, 0x14);
                            Pump(300);
                            var original = Native.WindowBounds(hwnd);
                            Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
                            WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), zone.Bounds), $"maximize {(wpf ? "WPF" : "WinForms")} {monitor.DeviceName} {zone.Bounds}", () => $"actual={Native.VisibleBounds(hwnd)} outer={Native.WindowBounds(hwnd)} zoomed={Native.IsZoomed(hwnd)}");
                            Assert(Native.IsZoomed(hwnd), "Maximized state retained");
                            Native.ShowWindow(hwnd, Native.SW_MINIMIZE); Pump(150);
                            Native.ShowWindow(hwnd, Native.SW_RESTORE);
                            WaitUntil(() => !Native.IsIconic(hwnd) && Native.Near(Native.VisibleBounds(hwnd), zone.Bounds), "minimize / return to zone",
                                () => $"actual={Native.VisibleBounds(hwnd)} zoomed={Native.IsZoomed(hwnd)} iconic={Native.IsIconic(hwnd)}");
                            Native.ShowWindow(hwnd, Native.SW_RESTORE);
                            WaitUntil(() => !Native.IsZoomed(hwnd) && Native.Near(Native.WindowBounds(hwnd), original), "restore original position and size", () => $"expected={original} actual={Native.WindowBounds(hwnd)}");
                            Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
                            WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), zone.Bounds), "repeat maximize");
                            settings.Enabled = false; manager.Update(settings);
                            WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), monitor.WorkArea), "pause restores full-screen maximize");
                            settings.Enabled = true; manager.Update(settings);
                            WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), zone.Bounds), "resume reapplies zone");
                        }
                    }
                    var current = monitors.First(m => m.Handle == Native.MonitorFromWindow(hwnd, 2));
                    settings.Monitors[current.StableId].Root = LayoutNode.Preset(LayoutPreset.Grid);
                    settings.Monitors[current.StableId].Gap = 12;
                    manager.Update(settings);
                    var picked = LayoutGeometry.Pick(LayoutGeometry.Zones(settings.For(current).Root, current.WorkArea, 12), Native.NormalBounds(hwnd, current));
                    WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), picked.Bounds), "apply changed layout and gap to maximized window");
                    settings.Monitors[current.StableId].Enabled = false; manager.Update(settings);
                    WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), current.WorkArea), "disable one monitor");
                    settings.Monitors[current.StableId] = new() { Root = LayoutNode.Preset(current.IsPortrait ? LayoutPreset.TwoRows : LayoutPreset.TwoColumns) };
                    manager.Update(settings);
                    Pump(250);
                    Native.ShowWindow(hwnd, Native.SW_MINIMIZE); Pump(150);
                    settings.Enabled = false; manager.Update(settings);
                    Assert(Native.IsIconic(hwnd), "pausing leaves minimized windows minimized");
                    Native.ShowWindow(hwnd, Native.SW_RESTORE);
                    WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), current.WorkArea), "pause while minimized restores full monitor");
                    settings.Enabled = true; manager.Update(settings);
                    var resumed = LayoutGeometry.Pick(LayoutGeometry.Zones(settings.For(current).Root, current.WorkArea), Native.NormalBounds(hwnd, current));
                    WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), resumed.Bounds), "resume after minimized pause");
                    manager.RefreshDisplays();
                    WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), resumed.Bounds), "display refresh keeps monitor assignment");
                    Native.PostMessage(hwnd, 0x0112, 0xF120, 0);
                    WaitUntil(() => !Native.IsZoomed(hwnd), "titlebar restore system command");
                    Native.PostMessage(hwnd, 0x0112, 0xF030, 0);
                    WaitUntil(() => Native.IsZoomed(hwnd) && Native.Near(Native.VisibleBounds(hwnd), resumed.Bounds), "titlebar maximize system command");
                    manager.Dispose();
                    WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), current.WorkArea), "exit returns managed windows to full maximize");
                }
                finally
                {
                    fixture.Refresh();
                    if (!fixture.HasExited) { fixture.CloseMainWindow(); if (!fixture.WaitForExit(2000)) fixture.Kill(); }
                }
            }
            ChromiumRegression(monitors);
            ChromiumRegression(monitors, frameless: true);
            UiTests();
            OrientationRefreshTests(monitors);
            Log($"PASS: {_passed} checks"); return 0;
        }
        catch (Exception ex) { Log("FAIL: " + ex); return 1; }
    }
    private static void GeometryTests()
    {
        var area = new PixelRect(-1440, -2560, 1440, 2512);
        foreach (var preset in Enum.GetValues<LayoutPreset>())
        {
            var zones = LayoutGeometry.Zones(LayoutNode.Preset(preset), area);
            Assert(zones.Sum(z => (long)z.Bounds.Width * z.Bounds.Height) == (long)area.Width * area.Height, $"preset {preset}: exact coverage at negative coordinates");
            Assert(zones.All(a => zones.All(b => a.Id == b.Id || a.Bounds.Overlap(b.Bounds) == 0)), "zones do not overlap");
        }
        var split = LayoutNode.Preset(LayoutPreset.TwoRows);
        var regions = LayoutGeometry.Zones(split, area);
        Assert(LayoutGeometry.Pick(regions, new(-1400, -700, 800, 300)).Id == regions[1].Id, "pick region from normal window overlap");
        var gapZones = LayoutGeometry.Zones(split, area, 12);
        Assert(gapZones[1].Bounds.Y - gapZones[0].Bounds.Bottom == 12, "requested gap between regions");
        split.First!.Split("vertical"); split.First.Ratio = 0.65;
        var clone = split.Clone();
        Assert(LayoutGeometry.Zones(clone, area).SequenceEqual(LayoutGeometry.Zones(split, area)), "custom tree roundtrip");
        Assert(LayoutGeometry.MinimumSize(split) == (240, 160), "nested divider minimum accounts for all descendants");
    }
    private static void PersistenceTests()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ScreenSplit-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new SettingsStore(Path.Combine(folder, "settings.json"));
            var settings = new AppSettings(); settings.Monitors["stable-monitor-id"] = new() { Root = LayoutNode.Preset(LayoutPreset.Grid), Gap = 10 };
            store.Save(settings);
            var loaded = store.Load(out var warning);
            Assert(warning is null && loaded.Monitors["stable-monitor-id"].Gap == 10, "settings saved and loaded");
            var incoming = new MonitorLayout { Root = LayoutNode.Preset(LayoutPreset.TwoColumns) };
            var merged = loaded.WithLayouts(new Dictionary<string, MonitorLayout> { ["other-display"] = incoming });
            incoming.Root.Merge();
            merged.Monitors["stable-monitor-id"].Gap = 30;
            Assert(loaded.Monitors["stable-monitor-id"].Gap == 10 && merged.Monitors["other-display"].Root.Leaves().Count() == 2,
                "merged settings own independent copies of existing and incoming layouts");
            var landscape = new MonitorInfo(1, "DISPLAY1", "stable-monitor-id", "Test display",
                new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true);
            var portrait = landscape with { Bounds = new(0, 0, 1080, 1920), WorkArea = new(0, 0, 1080, 1880) };
            Assert(loaded.For(landscape).Gap == 10 && loaded.For(portrait).Gap == 10,
                "legacy layout is available in both orientations before an orientation is saved");
            var service = new SettingsService(loaded, store, _ => { });
            var landscapeDraft = loaded.For(landscape).Clone();
            landscapeDraft.Root = LayoutNode.Preset(LayoutPreset.TwoColumns); landscapeDraft.Gap = 6;
            var firstSave = service.SaveLayoutsAsync(new() { [landscape.LayoutKey] = landscapeDraft }).GetAwaiter().GetResult();
            Assert(firstSave.For(landscape).Gap == 6 && firstSave.For(portrait).Gap == 10 &&
                firstSave.Monitors[landscape.StableId].Root.Id == loaded.Monitors[landscape.StableId].Root.Id,
                "saving one orientation preserves the legacy layout for the other");
            var portraitDraft = firstSave.For(portrait).Clone();
            portraitDraft.Root = LayoutNode.Preset(LayoutPreset.ThreeRows); portraitDraft.Gap = 16; portraitDraft.Enabled = false;
            service.SaveLayoutsAsync(new() { [portrait.LayoutKey] = portraitDraft }).GetAwaiter().GetResult();
            loaded = store.Load(out warning);
            Assert(warning is null && loaded.For(landscape).Root.Axis == "vertical" && loaded.For(landscape).Gap == 6 &&
                loaded.For(landscape).Enabled && loaded.For(portrait).Root.Axis == "horizontal" &&
                LayoutGeometry.Zones(loaded.For(portrait).Root, portrait.WorkArea).Count == 3 &&
                loaded.For(portrait).Gap == 16 && !loaded.For(portrait).Enabled,
                "landscape and portrait retain independent zones, gaps and enabled state after restart");
            var reconnected = landscape with { Handle = 2, DeviceName = "DISPLAY3", Primary = false,
                Bounds = new(-2560, 0, 2560, 1440), WorkArea = new(-2560, 0, 2560, 1400) };
            Assert(loaded.For(reconnected).Root.Id == landscapeDraft.Root.Id,
                "reconnecting or changing resolution in the same orientation keeps its layout");
            var otherDisplay = landscape with { StableId = "other-display" };
            Assert(loaded.For(otherDisplay).Root.IsLeaf && loaded.For(otherDisplay).Gap == 0,
                "a different display does not inherit another display's orientation layout");
            var fresh = new AppSettings();
            fresh.Monitors[landscape.LayoutKey] = landscapeDraft;
            Assert(fresh.For(portrait).Root.IsLeaf && fresh.For(portrait).Gap == 0,
                "an unconfigured orientation starts with the whole display when no legacy layout exists");
            File.WriteAllText(store.FilePath, "{\"Enabled\":false,\"Monitors\":{}}");
            var legacy = store.Load(out warning);
            Assert(warning is null && legacy.Language == "system" && !legacy.Enabled, "legacy settings use system language without resetting pause");
            File.WriteAllText(store.FilePath, "{bad json");
            var recovered = store.Load(out warning);
            Assert(warning is not null && recovered.Monitors.Count == 0 && Directory.GetFiles(folder, "*.invalid-*").Length == 1, "invalid configuration preserved for recovery");
        }
        finally { Directory.Delete(folder, true); }
    }
    private static void EditorStateTests()
    {
        var landscape = new MonitorInfo(1, "DISPLAY1", "editor-display", "Test display",
            new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true);
        var portrait = landscape with { Bounds = new(0, 0, 1080, 1920), WorkArea = new(0, 0, 1080, 1880) };
        var settings = new AppSettings();
        settings.Monitors[landscape.StableId] = new() { Root = LayoutNode.Preset(LayoutPreset.TwoColumns), Gap = 4 };
        var editor = new LayoutEditorState();
        editor.SelectMonitor(landscape, settings);
        Assert(editor.ZoneCount == 2 && !editor.IsDirty, "selecting a display creates an unchanged editing draft");
        string sibling = editor.Draft!.Root.Leaves().First().Id;
        string selected = editor.Draft.Root.Leaves().Last().Id;
        editor.SelectZone(selected);
        editor.SplitSelected("horizontal");
        Assert(editor.ZoneCount == 3 && editor.CanMerge && editor.Draft.Root.Leaves().Any(n => n.Id == sibling),
            "splitting the selected zone preserves its sibling and selects a mergeable child");
        editor.MergeSelected();
        Assert(editor.ZoneCount == 2 && editor.SelectedId == selected && editor.IsDirty,
            "merging restores the selected parent zone");
        editor.ApplyPreset(LayoutPreset.Grid);
        Assert(editor.ZoneCount == 4 && editor.SelectedPreset == LayoutPreset.Grid &&
            editor.SelectedId == editor.Draft.Root.Leaves().First().Id,
            "applying a named preset selects its first zone");
        editor.ResizeDivider(editor.Draft.Root.Id, 0.6);
        editor.SetGap(8);
        Assert(editor.Draft.Root.Ratio == 0.6 && editor.SelectedPreset is null &&
            settings.For(landscape).Gap == 4 && settings.For(landscape).Root.Leaves().Count() == 2,
            "custom edits update the draft without changing saved settings");
        editor.AcceptSaved(editor.CreateSaveSnapshot());
        selected = editor.Draft.Root.Leaves().Last().Id;
        editor.SelectZone(selected);
        editor.SelectMonitor(landscape with { DeviceName = "DISPLAY2" }, settings);
        Assert(editor.SelectedId == selected && !editor.IsDirty, "refreshing the same display preserves selection without creating edits");
        editor.SelectMonitor(portrait, settings);
        Assert(editor.ZoneCount == 2 && editor.Draft!.Gap == 4, "a new orientation starts from the saved legacy layout");
        editor.ApplyPreset(LayoutPreset.ThreeRows); editor.SetGap(18); editor.SetEnabled(false);
        editor.SelectMonitor(landscape, settings);
        Assert(editor.ZoneCount == 4 && editor.Draft!.Gap == 8 && editor.Draft.Enabled,
            "orientation switching retains independent landscape edits");
        editor.SelectMonitor(null, settings);
        editor.SelectMonitor(portrait, settings);
        Assert(editor.ZoneCount == 3 && editor.Draft!.Gap == 18 && !editor.Draft.Enabled,
            "reconnecting retains the portrait draft and enabled state");
        var pending = editor.CreateSaveSnapshot();
        editor.SetGap(20);
        editor.AcceptSaved(pending);
        Assert(editor.IsDirty && pending.Layouts[portrait.LayoutKey].Gap == 18 && editor.Draft!.Gap == 20 &&
            pending.Layouts[landscape.LayoutKey].Gap == 8,
            "a completed save preserves newer edits and includes the inactive orientation snapshot");
        editor.AcceptSaved(editor.CreateSaveSnapshot());
        Assert(!editor.IsDirty, "saving the latest revision clears pending edits");
    }
    private static void EditorConstraintTests()
    {
        var monitor = new MonitorInfo(1, "DISPLAY1", "editor-limits", "Test display",
            new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true);
        var editor = new LayoutEditorState();
        editor.SelectMonitor(monitor, new());
        foreach (string axis in new[] { "vertical", "horizontal", "vertical", "horizontal" })
            foreach (var leaf in editor.Draft!.Root.Leaves().ToArray())
            {
                editor.SelectZone(leaf.Id);
                editor.SplitSelected(axis);
            }
        int revision = editor.Revision;
        editor.SplitSelected("vertical"); editor.SplitSelected("horizontal");
        Assert(editor.ZoneCount == 16 && editor.Revision == revision && !editor.CanSplit("vertical") && !editor.CanSplit("horizontal"),
            "editor stops at 16 zones even when the selected zone has room to split");

        editor.ApplyPreset(LayoutPreset.Whole);
        editor.SelectMonitor(monitor with { WorkArea = new(0, 0, 240, 160) }, new());
        editor.SplitSelected("vertical");
        revision = editor.Revision;
        editor.SplitSelected("vertical"); editor.SplitSelected("diagonal");
        Assert(editor.ZoneCount == 2 && editor.Revision == revision && !editor.CanSplit("vertical") && editor.CanSplit("horizontal"),
            "editor rejects undersized and invalid-axis splits without changing the draft");
        editor.SplitSelected("horizontal");
        revision = editor.Revision;
        editor.SplitSelected("horizontal");
        Assert(editor.ZoneCount == 3 && editor.Revision == revision && !editor.CanSplit("horizontal"),
            "horizontal splits also preserve the minimum zone height");

        editor.SelectMonitor(monitor with { WorkArea = new(0, 0, 600, 400) }, new());
        editor.ApplyPreset(LayoutPreset.TwoColumns);
        editor.SplitSelected("vertical");
        var root = editor.Draft!.Root;
        editor.ResizeDivider(root.Id, -1);
        Assert(root.Ratio == 0.4 && LayoutGeometry.Zones(root, editor.Monitor!.WorkArea).All(z => z.Bounds.Width >= 120),
            "divider lower bound accounts for every descendant zone");
        editor.ResizeDivider(root.Id, 2);
        Assert(root.Ratio == 0.8 && LayoutGeometry.Zones(root, editor.Monitor!.WorkArea).All(z => z.Bounds.Width >= 120),
            "divider upper bound leaves enough space for its other subtree");
        editor.ResizeDivider(root.First!.Id, 0);
        Assert(root.First.Ratio == 0.25, "nested divider limits use the subtree's physical span");
        editor.SelectMonitor(monitor with { WorkArea = new(0, 0, 240, 160) }, new());
        revision = editor.Revision;
        editor.ResizeDivider(root.Id, 0.5); editor.ResizeDivider(root.Id, double.NaN);
        Assert(root.Ratio == 0.8 && editor.Revision == revision,
            "an infeasible display size or non-finite ratio does not corrupt a divider");
        editor.SelectMonitor(monitor, new());
        editor.ApplyPreset(LayoutPreset.TwoRows);
        editor.ResizeDivider(editor.Draft.Root.Id, 0);
        Assert(editor.Draft.Root.Ratio == 0.1, "divider ratios retain the model limit on larger displays");
        editor.SetGap(100);
        Assert(editor.Draft.Gap == 48, "editor caps a requested gap before saving");
        editor.SetGap(-1);
        Assert(editor.Draft.Gap == 0, "editor does not retain a negative gap");
        new AppSettings().WithLayouts(editor.CreateSaveSnapshot().Layouts).Validate();
    }
    private static void LayoutValidationTests()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ScreenSplit-validation-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new SettingsStore(Path.Combine(folder, "settings.json"));
            var settings = new AppSettings();
            settings.Monitors["display"] = new() { Root = LayoutNode.Preset(LayoutPreset.Grid) };
            store.Save(settings);
            var service = new SettingsService(settings, store, _ => { });
            string before = File.ReadAllText(store.FilePath);
            foreach (string collision in new[] { "parent and leaf", "two parents", "two leaves" })
            {
                var invalid = settings.Monitors["display"].Clone();
                var root = invalid.Root;
                if (collision == "parent and leaf") root.Id = root.First!.First!.Id;
                else if (collision == "two parents") root.First!.Id = root.Second!.Id;
                else root.First!.First!.Id = root.Second!.First!.Id;
                bool rejected = false;
                try { service.SaveLayoutsAsync(new() { ["display"] = invalid }).GetAwaiter().GetResult(); }
                catch (InvalidDataException) { rejected = true; }
                Assert(rejected && File.ReadAllText(store.FilePath) == before &&
                    service.Current.Monitors["display"].Root.Id == settings.Monitors["display"].Root.Id,
                    $"duplicate IDs between {collision} cannot overwrite saved or active settings");
            }
            var corrupt = settings.Clone();
            corrupt.Monitors["display"].Root.Id = corrupt.Monitors["display"].Root.First!.First!.Id;
            string invalidJson = JsonSerializer.Serialize(corrupt);
            File.WriteAllText(store.FilePath, invalidJson);
            var recovered = store.Load(out var warning);
            Assert(warning is not null && recovered.Monitors.Count == 0 &&
                File.ReadAllText(Directory.GetFiles(folder, "*.invalid-*").Single()) == invalidJson,
                "duplicate node IDs on disk trigger recovery with an intact backup");
        }
        finally { Directory.Delete(folder, true); }
    }
    private static void OrientationCapacityTests()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ScreenSplit-capacity-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new SettingsStore(Path.Combine(folder, "settings.json"));
            var legacy = new AppSettings();
            for (int i = 0; i < 128; i++) legacy.Monitors[i == 0 ? new string('a', 512) : $"display-{i}"] = new() { Gap = 4 };
            store.Save(legacy);
            var loaded = store.Load(out _);
            var edits = new Dictionary<string, MonitorLayout>();
            foreach (string id in loaded.Monitors.Keys)
            {
                edits[new MonitorLayoutKey(id, false).ToString()] = new() { Gap = 8 };
                edits[new MonitorLayoutKey(id, true).ToString()] = new() { Gap = 16 };
            }
            var service = new SettingsService(loaded, store, _ => { });
            service.SaveLayoutsAsync(edits).GetAwaiter().GetResult();
            var saved = store.Load(out var warning);
            Assert(warning is null && saved.Monitors.Count == 384 && legacy.Monitors.Keys.All(id =>
                saved.Monitors[id].Gap == 4 && saved.Monitors[new MonitorLayoutKey(id, false).ToString()].Gap == 8 &&
                saved.Monitors[new MonitorLayoutKey(id, true).ToString()].Gap == 16),
                "128 legacy devices, including a 512-character ID, can persist both orientations");
            string before = File.ReadAllText(store.FilePath);
            foreach (string invalidId in new[] { "device-129", new string('b', 513) })
            {
                bool rejected = false;
                try { service.SaveLayoutsAsync(new() { [new MonitorLayoutKey(invalidId, true).ToString()] = new() }).GetAwaiter().GetResult(); }
                catch (InvalidDataException) { rejected = true; }
                Assert(rejected && File.ReadAllText(store.FilePath) == before,
                    $"device limits remain enforced for {(invalidId.Length > 512 ? "an overlong identity" : "a 129th device")}");
            }
        }
        finally { Directory.Delete(folder, true); }
    }
    private static void UiTests()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ScreenSplit-ui-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var settings = new AppSettings { Enabled = false };
        // Keep visual verification isolated from all of the user's windows and saved settings.
        using var manager = new WindowManager(settings, new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher), (uint)Environment.ProcessId);
        var store = new SettingsStore(Path.Combine(folder, "settings.json"));
        var window = new MainWindow(settings, new SettingsService(settings, store, manager.Update));
        try
        {
            window.Show();
            Native.ShowWindow(new System.Windows.Interop.WindowInteropHelper(window).Handle, 5);
            Pump(300);
            var gridPreset = window.Presets.Items.Cast<System.Windows.Controls.ComboBoxItem>().Single(i => Equals(i.Tag, LayoutPreset.Grid));
            window.Presets.Items.Remove(gridPreset); window.Presets.Items.Insert(0, gridPreset);
            window.Presets.SelectedValue = LayoutPreset.Grid;
            window.SplitVertical.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert(window.SelectionHint.Text.StartsWith("5 "), "editor splits selected region");
            window.Merge.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert(window.SelectionHint.Text.StartsWith("4 "), "editor merges sibling regions");
            window.GapSlider.Value = 12;
            if (window.MonitorList.Items.Count > 1)
            {
                window.MonitorList.SelectedIndex = 1; window.Presets.SelectedValue = LayoutPreset.TwoRows;
                window.MonitorList.SelectedIndex = 0;
                Assert(window.SelectionHint.Text.StartsWith("4 ") && window.GapSlider.Value == 12, "switching displays preserves unsaved layouts");
            }
            window.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var saved = store.Load(out var warning);
            Assert(warning is null && saved.Monitors[manager.Monitors[0].LayoutKey].Gap == 12 &&
                LayoutGeometry.Zones(saved.Monitors[manager.Monitors[0].LayoutKey].Root, new(0, 0, 1000, 1000)).Count == 4,
                "editor save persists custom layout");
            if (window.MonitorList.Items.Count > 1)
                Assert(saved.Monitors.ContainsKey(manager.Monitors[1].LayoutKey), "save applies all edited monitors");
            Pump(200);
            CapturePreview(window, "preview.png");
            window.SplitVertical.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            window.GapSlider.Value = 14;
            window.LanguagePicker.SelectedValue = "zh-Hans";
            Pump(200);
            var chinese = Localization.Resources.GetResourceSet(CultureInfo.GetCultureInfo("zh-Hans"), true, false)!;
            Assert(window.Title == chinese.GetString("WindowTitle") && window.SaveButton.Content.ToString() == chinese.GetString("SaveApply"),
                "language picker updates window title and bound controls immediately");
            Assert(window.SelectionHint.Text == Localization.Current.Format("SelectionHint", 5) && window.GapSlider.Value == 14,
                "language switch preserves unsaved zone edits");
            var languageSaved = store.Load(out warning);
            Assert(languageSaved.Language == "zh-Hans" && !languageSaved.Enabled && languageSaved.Monitors[manager.Monitors[0].LayoutKey].Gap == 12,
                "language is persisted independently of layout edits and pause");
            CapturePreview(window, "preview-zh-Hans.png");
            window.LanguagePicker.SelectedValue = "en";
            Pump(200);
            Assert(window.SaveButton.Content.ToString() == "Save and apply" && store.Load(out _).Language == "en", "switch back to English and remember selection");
            window.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert(store.Load(out _).Language == "en" && store.Load(out _).Monitors[manager.Monitors[0].LayoutKey].Gap == 14,
                "saving layouts retains the selected language");
            window.Width = window.MinWidth; window.Height = window.MinHeight;
            Pump(200);
            CapturePreview(window, "preview-en-compact.png");
        }
        finally { window.CloseForExit(); Directory.Delete(folder, true); }
    }
    private static void OrientationRefreshTests(List<MonitorInfo> monitors)
    {
        string folder = Path.Combine(Path.GetTempPath(), "ScreenSplit-orientation-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var physical = monitors.OrderByDescending(m => Math.Min(m.WorkArea.Width, m.WorkArea.Height)).First();
        // Both simulated work areas fit inside one physical display; only the fixture is resized.
        int side = Math.Min(physical.WorkArea.Width, physical.WorkArea.Height) - 60;
        var area = new PixelRect(physical.WorkArea.X + 30, physical.WorkArea.Y + 30, side, side / 2);
        var landscape = physical with { Bounds = area, WorkArea = area };
        var portrait = landscape with { Bounds = area with { Width = side / 2, Height = side },
            WorkArea = area with { Width = side / 2, Height = side } };
        List<MonitorInfo> currentMonitors = new() { landscape };
        using var fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--test-window")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden })!;
        var settings = new AppSettings { Enabled = false };
        using var manager = new WindowManager(settings, new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher),
            (uint)fixture.Id, () => currentMonitors);
        var store = new SettingsStore(Path.Combine(folder, "settings.json"));
        var service = new SettingsService(settings, store, manager.Update);
        var window = new MainWindow(settings, service, () => currentMonitors);
        void Rotate(MonitorInfo monitor)
        {
            currentMonitors = new() { monitor };
            window.RefreshMonitorList();
            manager.RefreshDisplays();
        }
        try
        {
            window.Show(); Pump(300);
            WaitUntil(() => { fixture.Refresh(); return fixture.MainWindowHandle != 0; }, "rotation fixture startup");
            nint hwnd = fixture.MainWindowHandle;
            window.Presets.SelectedValue = LayoutPreset.TwoColumns; window.GapSlider.Value = 8;
            Rotate(portrait);
            window.Presets.SelectedValue = LayoutPreset.ThreeRows; window.GapSlider.Value = 18; window.ScreenEnabled.IsChecked = false;
            Rotate(landscape);
            Rotate(portrait);
            window.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var saved = store.Load(out var warning);
            Assert(warning is null && saved.For(landscape).Root.Axis == "vertical" && saved.For(landscape).Gap == 8 &&
                saved.For(landscape).Enabled && saved.For(portrait).Root.Axis == "horizontal" &&
                saved.For(portrait).Gap == 18 && !saved.For(portrait).Enabled,
                "saving after rotation persists both orientations including the inactive draft");
            window.ScreenEnabled.IsChecked = true;
            window.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            window.MasterEnabled.IsChecked = true;
            Native.SetWindowPos(hwnd, 0, area.X + 40, area.Y + 40, 300, 200, 0x14); Pump(200);
            Rotate(landscape);
            Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
            foreach (var monitor in new[] { landscape, portrait, landscape })
            {
                Rotate(monitor);
                var layout = service.Current.For(monitor);
                var zones = LayoutGeometry.Zones(layout.Root, monitor.WorkArea, layout.Gap);
                WaitUntil(() => zones.Any(z => Native.Near(Native.VisibleBounds(hwnd), z.Bounds)),
                    $"background refresh applies the {(monitor.IsPortrait ? "portrait" : "landscape")} layout to a maximized window",
                    () => $"actual={Native.VisibleBounds(hwnd)} expected={string.Join(", ", zones.Select(z => z.Bounds))}");
                Assert(Native.IsZoomed(hwnd), "orientation refresh retains the maximized state");
            }
        }
        finally
        {
            window.CloseForExit(); manager.Dispose();
            fixture.Refresh();
            if (!fixture.HasExited) { fixture.CloseMainWindow(); if (!fixture.WaitForExit(2000)) fixture.Kill(); }
            Directory.Delete(folder, true);
        }
    }
    private static void ChromiumRegression(System.Collections.Generic.List<MonitorInfo> monitors, bool frameless = false)
    {
        var monitor = monitors.OrderByDescending(m => m.WorkArea.Width).First();
        var settings = new AppSettings();
        settings.Monitors[monitor.StableId] = new() { Root = LayoutNode.Preset(LayoutPreset.TwoColumns) };
        var zones = LayoutGeometry.Zones(settings.For(monitor).Root, monitor.WorkArea);
        using var fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--test-chromium-window" + (frameless ? " --frameless" : ""))
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden })!;
        try
        {
            WaitUntil(() => { fixture.Refresh(); return fixture.MainWindowHandle != 0; }, "Chromium-style fixture startup");
            var hwnd = fixture.MainWindowHandle;
            Assert(Native.Eligible(hwnd, includeIgnored: true), $"{(frameless ? "Frameless" : "Captioned")} Chromium window is eligible for zoning");
            if (frameless)
            {
                foreach (var (style, role) in new[] { (0x00030000L, "fullscreen"), (0x80070000L, "popup"), (0x00060000L, "non-maximizable") })
                {
                    Native.PostMessage(hwnd, 0x8002, (nint)style, 0); Pump(100);
                    Assert(!Native.Eligible(hwnd, includeIgnored: true), $"Frameless Chromium {role} window is excluded");
                }
                Native.PostMessage(hwnd, 0x8002, 0x00070000, 0); Pump(100);
            }
            var first = zones[0].Bounds;
            Native.SetWindowPos(hwnd, 0, first.X + 100, first.Y + 100, Math.Min(600, first.Width - 150), 400, 0x14);
            Pump(200);
            var original = Native.WindowBounds(hwnd);
            Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
            WaitUntil(() => Native.IsZoomed(hwnd), "Chromium-style native maximize");
            Pump(150);
            var outer = Native.WindowBounds(hwnd); var visible = Native.VisibleBounds(hwnd);
            Native.SetWindowPos(hwnd, 0, first.X - (visible.X - outer.X), first.Y - (visible.Y - outer.Y),
                first.Width + outer.Width - visible.Width, first.Height + outer.Height - visible.Height, 0x4214);
            Pump(200);
            Assert(Native.VisibleBounds(hwnd).Width > first.Width, "Chromium-style fixture rejects an ordinary maximized resize");
            using var manager = new WindowManager(settings, new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher), (uint)fixture.Id);
            WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), first), "Chromium-style maximize fits zone despite bounds negotiation");
            Assert(Native.IsZoomed(hwnd), "Chromium-style resize preserves native maximized state");
            Native.ShowWindow(hwnd, Native.SW_RESTORE);
            WaitUntil(() => !Native.IsZoomed(hwnd) && Native.Near(Native.WindowBounds(hwnd), original), "Chromium-style restore preserves original rectangle");
            var second = zones[1].Bounds;
            Native.SetWindowPos(hwnd, 0, second.X + 100, second.Y + 100, Math.Min(600, second.Width - 150), 400, 0x14);
            Pump(200);
            Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
            WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), second), "Chromium-style window selects a different zone after moving");
            for (int cycle = 1; cycle <= 5; cycle++)
            {
                Native.ShowWindow(hwnd, Native.SW_MINIMIZE); Pump(150);
                Native.ShowWindow(hwnd, Native.SW_RESTORE);
                WaitUntil(() => Native.IsZoomed(hwnd) && Native.Near(Native.VisibleBounds(hwnd), second), $"Chromium-style minimize and restore {cycle} keeps zone bounds",
                    () => $"expected={second} actual={Native.VisibleBounds(hwnd)} zoomed={Native.IsZoomed(hwnd)} iconic={Native.IsIconic(hwnd)}");
            }
            settings.Enabled = false; manager.Update(settings);
            WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), monitor.WorkArea), "Chromium-style pause restores full-monitor maximize");
            settings.Enabled = true; manager.Update(settings);
            WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), second), "Chromium-style resume reapplies zone");
            manager.Dispose();
            WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), monitor.WorkArea), "Chromium-style exit restores full-monitor bounds");
            Native.PostMessage(hwnd, 0x8001, 1, 0); Pump(100);
            using var boundedManager = new WindowManager(settings, new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher), (uint)fixture.Id);
            Pump(1800);
            int resizes = (int)Native.GetProp(hwnd, "ScreenSplit.Test.ZoneResizes");
            Assert(resizes > 0 && resizes <= 3, $"stop fighting an app that undoes successful resizes (observed {resizes})");
            Pump(600);
            Assert((int)Native.GetProp(hwnd, "ScreenSplit.Test.ZoneResizes") == resizes, "resize attempts stay stopped while the window remains maximized");
            Native.PostMessage(hwnd, 0x8001, 0, 0); Pump(100);
        }
        finally
        {
            fixture.Refresh();
            if (!fixture.HasExited) { fixture.CloseMainWindow(); if (!fixture.WaitForExit(2000)) fixture.Kill(); }
        }
    }
    private static void ResizeRegression(List<MonitorInfo> monitors, string arguments, bool pointerResize)
    {
        var settings = new AppSettings();
        using var fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arguments)
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden })!;
        using var manager = new WindowManager(settings, new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher),
            (uint)fixture.Id, resizeButtonDown: pointerResize ? null : () => false);
        ResizeTestInput.GetCursorPos(out var cursor);
        bool buttonDown = false, movedCursor = false;
        try
        {
            WaitUntil(() => { fixture.Refresh(); return fixture.MainWindowHandle != 0; }, "resize fixture startup " + arguments);
            nint hwnd = fixture.MainWindowHandle;
            foreach (var preset in new[] { LayoutPreset.TwoColumns, LayoutPreset.TwoRows, LayoutPreset.Grid })
            {
                var monitor = preset == LayoutPreset.Grid ? monitors.OrderBy(m => m.WorkArea.Y).First() :
                    monitors.OrderByDescending(m => m.WorkArea.Width).First();
                Native.ShowWindow(hwnd, Native.SW_RESTORE); Pump(150);
                settings.Monitors[monitor.StableId] = new() { Root = LayoutNode.Preset(preset) };
                manager.Update(settings);
                var zone = LayoutGeometry.Zones(settings.For(monitor).Root, monitor.WorkArea)[0].Bounds;
                var normal = new PixelRect(zone.X + 40, zone.Y + 40, Math.Min(400, zone.Width - 80), Math.Min(300, zone.Height - 80));
                Native.SetWindowPos(hwnd, 0, normal.X, normal.Y, normal.Width, normal.Height, 0x14);
                if (pointerResize) Assert(ResizeTestInput.SetForegroundWindow(hwnd), "pointer tests require foreground access to the fixture");
                Pump(150);
                // Crossing displays can asynchronously reapply the framework's old size for DPI.
                Native.FitVisibleBounds(hwnd, normal);
                WaitUntil(() => Native.Near(Native.VisibleBounds(hwnd), normal), "fixture settles inside the target zone after a display change");
                var restoreAnchor = Native.NormalBounds(hwnd, monitor);
                Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
                bool width = preset != LayoutPreset.TwoRows, height = preset != LayoutPreset.TwoColumns;
                var point = new Native.POINT { X = width ? zone.Right - 1 : zone.X + zone.Width / 2,
                    Y = height ? zone.Bottom - 1 : zone.Y + zone.Height / 2 };
                WaitUntil(() => Native.IsZoomed(hwnd) && Native.Near(Native.VisibleBounds(hwnd), zone) &&
                    ResizeTestInput.BorderFor(hwnd) != 0,
                    "zone exposes resize edge " + preset + " " + arguments,
                    () => $"bounds={Native.VisibleBounds(hwnd)} border={ResizeTestInput.BorderFor(hwnd)} anchor={restoreAnchor}");
                nint border = ResizeTestInput.BorderFor(hwnd);
                Assert(!ResizeTestInput.Contains(border, zone.Width / 2, zone.Height / 2) &&
                    ResizeTestInput.Contains(border, point.X - zone.X, point.Y - zone.Y), "resize border catches edges and leaves content accessible");
                nint packedPoint = (nint)((point.X & 0xffff) | (point.Y << 16));
                int hit = (int)ResizeTestInput.SendMessage(border, 0x0084, 0, packedPoint);
                Assert(hit == (width ? height ? 17 : 11 : 15), "resize edge selects the correct native direction");
                if (pointerResize)
                {
                    Assert(ResizeTestInput.GetForegroundWindow() == hwnd && ResizeTestInput.WindowFromPoint(point) == border,
                        "pointer tests require an uncovered foreground fixture");
                    ResizeTestInput.SetCursorPos(point.X, point.Y); movedCursor = true; Pump(100);
                    ResizeTestInput.GetCursorPos(out var positioned);
                    Assert(positioned.X == point.X && positioned.Y == point.Y, "test pointer reaches the resize edge without interference");
                    ResizeTestInput.Button(true); buttonDown = true;
                }
                else
                {
                    ResizeTestInput.SendMessage(border, 0x00A1, hit, packedPoint);
                }
                WaitUntil(() => !Native.IsZoomed(hwnd) && Native.Near(Native.VisibleBounds(hwnd), zone),
                    "edge press restores at the current zone size",
                    () => $"actual={Native.VisibleBounds(hwnd)} zoomed={Native.IsZoomed(hwnd)} pointer={Forms.Cursor.Position} expectedPointer={point.X},{point.Y}");
                Assert(ResizeTestInput.BorderFor(hwnd) == 0, "restored window uses its own resize borders");
                Pump(150);
                var beforeDrag = Native.VisibleBounds(hwnd);
                ResizeTestInput.GetCursorPos(out var beforePointer);
                if (pointerResize) ResizeTestInput.SetCursorPos(point.X + (width ? 90 : 0), point.Y + (height ? 90 : 0));
                else Native.FitVisibleBounds(hwnd, zone with { Width = zone.Width + (width ? 90 : 0), Height = zone.Height + (height ? 90 : 0) });
                Pump(200);
                if (buttonDown) { ResizeTestInput.Button(false); buttonDown = false; }
                Pump(200);
                var resized = Native.VisibleBounds(hwnd);
                ResizeTestInput.GetCursorPos(out var afterPointer);
                Assert((!width || resized.Width >= zone.Width + 70) && (!height || resized.Height >= zone.Height + 70),
                    $"{(pointerResize ? "drag" : "resize")} grows {preset} window beyond zone: {zone} -> {resized}; start={beforeDrag}, pointer={beforePointer.X},{beforePointer.Y} -> {afterPointer.X},{afterPointer.Y}");
                Assert(Math.Abs(resized.X - zone.X) <= 2 && Math.Abs(resized.Y - zone.Y) <= 2,
                    "resize keeps the opposite corner anchored");
                Pump(500);
                Assert(!Native.IsZoomed(hwnd) && Native.Near(Native.VisibleBounds(hwnd), resized), "released resize does not snap back");
                Native.ShowWindow(hwnd, Native.SW_MINIMIZE); Pump(150);
                Native.ShowWindow(hwnd, Native.SW_RESTORE);
                WaitUntil(() => !Native.IsIconic(hwnd) && Native.Near(Native.VisibleBounds(hwnd), resized), "minimize preserves manual size");
                manager.RefreshDisplays(); Pump(150);
                Assert(Native.Near(Native.VisibleBounds(hwnd), resized), "display refresh preserves manual size");
                Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
                WaitUntil(() => Native.IsZoomed(hwnd) && Native.Near(Native.VisibleBounds(hwnd), zone), "maximize after resizing fills zone again");
            }
        }
        finally
        {
            if (buttonDown) ResizeTestInput.Button(false);
            if (movedCursor) ResizeTestInput.SetCursorPos(cursor.X, cursor.Y);
            manager.Dispose();
            fixture.Refresh();
            if (!fixture.HasExited) { fixture.CloseMainWindow(); if (!fixture.WaitForExit(2000)) fixture.Kill(); }
        }
    }
    private static void CapturePreview(Window window, string name)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        string image = Path.Combine(AppContext.BaseDirectory, name);
        using var output = File.Create(image); encoder.Save(output); Log("PREVIEW " + image);
    }
    private static void LocalizationTests()
    {
        var english = Localization.Resources.GetResourceSet(CultureInfo.GetCultureInfo("en"), true, true)!;
        var chinese = Localization.Resources.GetResourceSet(CultureInfo.GetCultureInfo("zh-Hans"), true, false)
            ?? throw new InvalidOperationException("The Simplified Chinese satellite resource is missing.");
        int entries = 0;
        foreach (DictionaryEntry item in english)
        {
            string key = (string)item.Key;
            string translated = chinese.GetString(key) ?? throw new InvalidOperationException("Missing translation: " + key);
            if (string.IsNullOrWhiteSpace(translated) || CompositeFormat.Parse(translated).MinimumArgumentCount !=
                CompositeFormat.Parse((string)item.Value!).MinimumArgumentCount)
                throw new InvalidOperationException("Invalid translation placeholders: " + key);
            entries++;
        }
        Assert(entries > 0, "all localized messages are present with compatible format placeholders");
        Assert(Localization.Resources.GetString("SaveApply", CultureInfo.GetCultureInfo("fr-FR")) == "Save and apply",
            "unsupported system culture falls back to neutral English");
        Assert(Localization.Resources.GetString("SaveApply", CultureInfo.GetCultureInfo("zh-CN")) == chinese.GetString("SaveApply"),
            "regional Chinese uses its Simplified Chinese parent resource");
        Assert(Localization.ResolveCulture("system", CultureInfo.GetCultureInfo("fr-CA")).Name == "fr-CA",
            "follow-system preserves the user's UI culture for fallback");
    }
    private static void ProtocolTests()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ScreenSplit-protocol-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new SettingsStore(Path.Combine(folder, "settings.json"));
            var service = new SettingsService(new(), store, _ => { });
            string name = "ScreenSplit-test-" + Guid.NewGuid().ToString("N");
            var requests = new HostRequestHandler(service);
            using var server = new HostServer(new SynchronizationContext(), requests.HandleAsync, name);
            var client = new HostConnection(name, startIfMissing: false);
            Assert(client.GetSettingsAsync().GetAwaiter().GetResult().Enabled, "background status across named pipe");
            client.SetEnabledAsync(false).GetAwaiter().GetResult();
            var edits = new Dictionary<string, MonitorLayout> { ["test-display"] = new() { Root = LayoutNode.Preset(LayoutPreset.Grid), Gap = 8 } };
            var result = client.SaveLayoutsAsync(edits).GetAwaiter().GetResult();
            Assert(!result.Enabled && !store.Load(out _).Enabled, "saving a stale editor preserves background pause");
            var translated = client.SetLanguageAsync("zh-Hans").GetAwaiter().GetResult();
            Assert(translated.Language == "zh-Hans" && !translated.Enabled && translated.Monitors["test-display"].Gap == 8 &&
                store.Load(out _).Language == "zh-Hans", "language IPC persists selection without changing pause or zones");
            string validLanguageSettings = File.ReadAllText(store.FilePath);
            bool languageRejected = false;
            try { client.SetLanguageAsync("invalid-locale").GetAwaiter().GetResult(); }
            catch (IOException) { languageRejected = true; }
            Assert(languageRejected && File.ReadAllText(store.FilePath) == validLanguageSettings, "unsupported language cannot corrupt saved configuration");
            string before = File.ReadAllText(store.FilePath);
            var legacyReply = SendRawRequestAsync(name, JsonSerializer.Serialize(new
            {
                Command = "layouts",
                Layouts = new Dictionary<string, MonitorLayout> { ["legacy-client"] = new() }
            })).GetAwaiter().GetResult();
            Assert(legacyReply is { Success: false } && File.ReadAllText(store.FilePath) == before &&
                !service.Current.Monitors.ContainsKey("legacy-client"),
                "legacy editors cannot change settings without a compatible handshake");
            edits["test-display"].Gap = -1;
            bool rejected = false;
            try { client.SaveLayoutsAsync(edits).GetAwaiter().GetResult(); }
            catch (IOException) { rejected = true; }
            Assert(rejected && before == File.ReadAllText(store.FilePath), "invalid IPC settings cannot overwrite saved configuration");
            Assert(client.GetSettingsAsync().GetAwaiter().GetResult().Monitors["test-display"].Gap == 8, "background survives rejected edit");
            foreach (var (label, payload, negotiate) in new[]
            {
                ("null handshake", "null", false),
                ("oversized request", new string(' ', 128 * 1024), true)
            })
            {
                var response = SendRawRequestAsync(name, payload, negotiate).GetAwaiter().GetResult();
                Assert(response is null && client.GetSettingsAsync().GetAwaiter().GetResult().Monitors["test-display"].Gap == 8 &&
                    File.ReadAllText(store.FilePath) == before, $"background survives {label} without changing settings");
            }
            foreach (string command in new[] { "unknown", "layouts", "language" })
            {
                var request = new HostRequest(command, ProtocolVersion: HostProtocol.Version);
                var response = SendRawRequestAsync(name, JsonSerializer.Serialize(request), negotiate: true).GetAwaiter().GetResult();
                Assert(response is { Success: false } && File.ReadAllText(store.FilePath) == before,
                    $"production handler rejects unsupported or incomplete {command} requests");
            }
            bool shutdown = false;
            server.ShutdownRequested += () => Volatile.Write(ref shutdown, true);
            client.ShutdownAsync().GetAwaiter().GetResult();
            Assert(SpinWait.SpinUntil(() => Volatile.Read(ref shutdown), 1000), "shutdown acknowledges request before ending host");
        }
        finally { Directory.Delete(folder, true); }
    }
    private static async Task<HostResponse?> SendRawRequestAsync(string name, string request, bool negotiate = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        if (negotiate)
        {
            var hello = new HostRequest("hello", ProtocolVersion: HostProtocol.Version);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(hello) + "\n"), timeout.Token);
            var response = JsonSerializer.Deserialize<HostResponse>((await reader.ReadLineAsync(timeout.Token))!);
            if (response is not { Success: true }) throw new InvalidOperationException("Test handshake failed.");
        }
        try
        {
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), timeout.Token);
            string? line = await reader.ReadLineAsync(timeout.Token);
            return line is null ? null : JsonSerializer.Deserialize<HostResponse>(line);
        }
        catch (IOException) { return null; } // A malformed request may be disconnected before its write finishes.
    }
    private static void ProtocolCompatibilityTests()
    {
        foreach (int version in new[] { 0, HostProtocol.Version + 1 })
        {
            string name = "ScreenSplit-incompatible-test-" + Guid.NewGuid().ToString("N");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            async Task<bool> ServeIncompatibleAsync()
            {
                await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                string request = (await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false))!;
                // An older host omits the version entirely, even on a successful response.
                string response = version == 0 ? JsonSerializer.Serialize(new { Success = true, Settings = new AppSettings() }) :
                    JsonSerializer.Serialize(new HostResponse(true, new(), ProtocolVersion: version));
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(response + "\n"), timeout.Token).ConfigureAwait(false);
                string? next = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                return JsonSerializer.Deserialize<HostRequest>(request)!.Command == "hello" && next is null;
            }
            var peer = ServeIncompatibleAsync();
            var client = new HostConnection(name, startIfMissing: false);
            bool rejected = false;
            try { client.SaveLayoutsAsync(new() { ["display|portrait"] = new() }).GetAwaiter().GetResult(); }
            catch (IOException ex) { rejected = ex.Message == Localization.Current["ErrorHostVersion"]; }
            Assert(rejected && peer.GetAwaiter().GetResult(),
                $"an incompatible {(version == 0 ? "legacy" : "future")} host receives no layout mutation");
        }
    }
    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _work = new();
        public int Count => _work.Count;
        public override void Post(SendOrPostCallback callback, object? state) => _work.Enqueue((callback, state));
        public void Drain() { while (_work.TryDequeue(out var work)) work.Callback(work.State); }
    }
    private static void EventQueueTests()
    {
        var context = new QueuedContext();
        using var manager = new WindowManager(new() { Enabled = false }, context, (uint)Environment.ProcessId);
        var callback = (Native.WinEventDelegate)typeof(WindowManager).GetField("_callback",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(manager)!;
        // Model a busy UI thread while the same window generates a large notification burst.
        for (int i = 0; i < 10000; i++) callback(0, Native.EVENT_OBJECT_LOCATIONCHANGE, 42, 0, 0, 0, 0);
        Thread.Sleep(100);
        Assert(context.Count <= 1, $"window event burst cannot flood the UI queue (queued {context.Count})");
        context.Drain();
        callback(0, Native.EVENT_OBJECT_DESTROY, 42, 0, 0, 0, 0);
        Thread.Sleep(100);
        manager.Dispose();
        context.Drain();
        Assert(context.Count == 0, "queued window events drain safely after shutdown");
    }
    private static void WaitUntil(Func<bool> condition, string label, Func<string>? diagnostic = null)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 4000)
        {
            Pump(50);
            if (condition()) { Assert(true, label); return; }
        }
        throw new InvalidOperationException(label + " timed out. " + diagnostic?.Invoke());
    }
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame);
    }
    private static void Assert(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        _passed++; Log("OK " + label);
    }
    private static void Log(string message) => _log?.WriteLine(message);
}
