using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ScreenSplit;

public partial class MainWindow : Window
{
    private AppSettings _settings;
    private readonly ISettingsBackend _backend;
    private readonly Func<List<MonitorInfo>> _readMonitors;
    private List<MonitorInfo> _monitors = new();
    private readonly LayoutEditorState _editor = new();
    private bool _loading = true;
    private LayoutNode? _dragNode;
    private PixelRect _dragBounds;
    private Point _previewOrigin;
    private double _previewScale;
    private bool _allowClose;
    private string _statusKey = "StatusReady";
    private readonly DispatcherTimer _displayTimer;
    private sealed record DisplayItem(MonitorInfo Monitor, string Title, string Detail);

    public MainWindow(AppSettings settings, ISettingsBackend backend, Func<List<MonitorInfo>>? readMonitors = null)
    {
        _readMonitors = readMonitors ?? Native.Monitors;
        _settings = settings; _backend = backend;
        Localization.Current.SetLanguage(settings.Language);
        InitializeComponent();
        LanguagePicker.SelectedValue = settings.Language;
        MasterEnabled.IsChecked = settings.Enabled;
        StartOnLogin.IsChecked = StartupRegistration.IsEnabled;
        _displayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _displayTimer.Tick += (_, _) => { _displayTimer.Stop(); RefreshMonitorList(); };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Native.SetProp(handle, "ScreenSplit.Ignore", 1);
            HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
        };
        RefreshMonitorList();
        Localization.Current.LanguageChanged += RefreshLanguage;
        Closed += (_, _) => Localization.Current.LanguageChanged -= RefreshLanguage;
        _loading = false;
    }

    private void SetStatus(string key)
    {
        _statusKey = key;
        Status.Text = Localization.Current[key];
    }

    private void RefreshLanguage()
    {
        RefreshMonitorList();
        SetStatus(_statusKey);
    }

    private async void LanguagePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguagePicker.SelectedValue is not string language) return;
        LanguagePicker.IsEnabled = false;
        try
        {
            _settings = await _backend.SetLanguageAsync(language);
            Localization.Current.SetLanguage(_settings.Language);
            SetStatus("StatusLanguageChanged");
        }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _loading = true; LanguagePicker.SelectedValue = _settings.Language; _loading = false;
            LanguagePicker.IsEnabled = true;
        }
    }

    private nint WindowProc(nint hwnd, int msg, nint wparam, nint lparam, ref bool handled)
    {
        // Display topology, taskbar work area, and DPI changes can arrive in bursts.
        if (msg is 0x007E or 0x001A or 0x02E0) { _displayTimer.Stop(); _displayTimer.Start(); }
        return 0;
    }
    internal void RefreshMonitorList()
    {
        string? selected = _editor.Monitor?.StableId;
        _monitors = _readMonitors();
        var items = _monitors.Select((m, i) => new DisplayItem(m,
            Localization.Current.Format(m.Primary ? "PrimaryDisplayLabel" : "DisplayLabel", i + 1), m.Summary)).ToList();
        MonitorList.ItemsSource = items;
        MonitorList.SelectedItem = items.FirstOrDefault(i => i.Monitor.StableId == selected) ?? items.FirstOrDefault();
        if (items.Count == 0) { _editor.SelectMonitor(null, _settings); RenderPreview(); SetStatus("NoDisplays"); }
    }
    private void MonitorList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MonitorList.SelectedItem is not DisplayItem item) return;
        _dragNode = null; Preview.ReleaseMouseCapture();
        _editor.SelectMonitor(item.Monitor, _settings);
        ScreenTitle.Text = item.Title;
        ScreenDetail.Text = Localization.Current.Format("DisplayDetail", item.Monitor.Summary, item.Monitor.WorkArea.Width, item.Monitor.WorkArea.Height);
        RefreshLayoutControls();
    }
    private void RefreshLayoutControls()
    {
        bool loading = _loading; _loading = true;
        if (_editor.Draft is { } draft)
        {
            ScreenEnabled.IsChecked = draft.Enabled;
            GapSlider.Value = draft.Gap;
            GapLabel.Text = Localization.Current.Format("GapValue", draft.Gap);
        }
        Presets.SelectedValue = _editor.SelectedPreset;
        if (_editor.SelectedPreset is null) Presets.Text = Localization.Current["PresetCustom"];
        _loading = loading;
        RenderPreview();
    }
    private void RefreshAfterEdit()
    {
        if (_editor.IsDirty) SetStatus("StatusDirty");
        RefreshLayoutControls();
    }

    private void RenderPreview()
    {
        Preview.Children.Clear();
        if (_editor.Draft is not { } draft || _editor.Monitor is not { } monitor || Preview.ActualWidth < 10 || Preview.ActualHeight < 10) return;
        var area = monitor.WorkArea;
        double scale = Math.Min(Preview.ActualWidth / area.Width, Preview.ActualHeight / area.Height);
        _previewScale = scale;
        int width = Math.Max(1, (int)(area.Width * scale)), height = Math.Max(1, (int)(area.Height * scale));
        _previewOrigin = new((Preview.ActualWidth - width) / 2, (Preview.ActualHeight - height) / 2);
        var previewRect = new PixelRect(0, 0, width, height);
        var physical = LayoutGeometry.Zones(draft.Root, area, draft.Gap).ToDictionary(z => z.Id);
        var dividers = new List<(LayoutNode node, PixelRect bounds, int cut)>();
        int count = 0;
        LayoutGeometry.Walk(draft.Root, previewRect, (node, rect) =>
        {
            count++;
            bool selected = node.Id == _editor.SelectedId;
            var text = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = count.ToString("00"), FontSize = rect.Height < 70 ? 16 : 27,
                FontWeight = FontWeights.SemiBold, Foreground = Brush(selected ? "#3967E8" : "#7A91C7"), HorizontalAlignment = HorizontalAlignment.Center });
            var real = physical[node.Id].Bounds;
            if (rect.Width > 80 && rect.Height > 65)
                text.Children.Add(new TextBlock { Text = $"{real.Width} × {real.Height}", FontSize = 11,
                    Foreground = Brush("#7B89A5"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) });
            var border = new Border { Width = Math.Max(1, rect.Width - 4), Height = Math.Max(1, rect.Height - 4), CornerRadius = new CornerRadius(7),
                Background = Brush(selected ? "#E2EBFF" : "#EAF0FA"), BorderBrush = Brush(selected ? "#527BEA" : "#CED9EE"), BorderThickness = new Thickness(selected ? 2 : 1),
                Child = text, Cursor = Cursors.Hand, ToolTip = Localization.Current.Format("ZoneTooltip", count, real.Width, real.Height) };
            border.MouseLeftButtonDown += (_, e) => { _editor.SelectZone(node.Id); RenderPreview(); e.Handled = true; };
            Place(border, rect.X + 2, rect.Y + 2);
        }, (node, bounds, cut) => dividers.Add((node, bounds, cut)));
        foreach (var (node, bounds, cut) in dividers)
        {
            bool vertical = node.Axis == "vertical";
            var handle = new Rectangle { Width = vertical ? 10 : bounds.Width, Height = vertical ? bounds.Height : 10,
                Fill = Brushes.Transparent, Cursor = vertical ? Cursors.SizeWE : Cursors.SizeNS,
                ToolTip = Localization.Current.Format("DividerTooltip", node.Ratio, 1 - node.Ratio) };
            handle.MouseLeftButtonDown += (_, e) =>
            {
                _dragNode = node; _dragBounds = bounds; Preview.CaptureMouse(); e.Handled = true;
            };
            Place(handle, bounds.X + (vertical ? cut - 5 : 0), bounds.Y + (vertical ? 0 : cut - 5));
        }
        Merge.IsEnabled = _editor.CanMerge;
        var selectedBounds = _editor.SelectedId is { } selectedId && physical.TryGetValue(selectedId, out var selectedZone) ? selectedZone.Bounds : default;
        SplitVertical.IsEnabled = count < 16 && selectedBounds.Width >= 240;
        SplitHorizontal.IsEnabled = count < 16 && selectedBounds.Height >= 160;
        SelectionHint.Text = Localization.Current.Format("SelectionHint", count);
    }
    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));
    private void Place(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x + _previewOrigin.X); Canvas.SetTop(element, y + _previewOrigin.Y); Preview.Children.Add(element);
    }
    private void Preview_SizeChanged(object sender, SizeChangedEventArgs e) => RenderPreview();
    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragNode is null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(Preview);
        double ratio = _dragNode.Axis == "vertical" ? (point.X - _previewOrigin.X - _dragBounds.X) / _dragBounds.Width :
            (point.Y - _previewOrigin.Y - _dragBounds.Y) / _dragBounds.Height;
        var first = LayoutGeometry.MinimumSize(_dragNode.First!);
        var second = LayoutGeometry.MinimumSize(_dragNode.Second!);
        bool vertical = _dragNode.Axis == "vertical";
        double span = vertical ? _dragBounds.Width : _dragBounds.Height;
        double min = Math.Max(0.1, (vertical ? first.Width : first.Height) * _previewScale / span);
        double max = Math.Min(0.9, 1 - (vertical ? second.Width : second.Height) * _previewScale / span);
        if (min > max) return;
        _editor.ResizeDivider(_dragNode.Id, Math.Clamp(ratio, min, max));
        RefreshAfterEdit();
    }
    private void Preview_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) { _dragNode = null; Preview.ReleaseMouseCapture(); }
    private void Split(string axis)
    {
        _editor.SplitSelected(axis); RefreshAfterEdit();
    }
    private void SplitVertical_Click(object sender, RoutedEventArgs e) => Split("vertical");
    private void SplitHorizontal_Click(object sender, RoutedEventArgs e) => Split("horizontal");
    private void Merge_Click(object sender, RoutedEventArgs e)
    {
        _editor.MergeSelected(); RefreshAfterEdit();
    }
    private void Presets_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Presets.SelectedValue is not LayoutPreset preset) return;
        _editor.ApplyPreset(preset); RefreshAfterEdit();
    }
    private void ScreenOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _editor.SetEnabled(ScreenEnabled.IsChecked == true); RefreshAfterEdit();
    }
    private void GapChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _editor.SetGap((int)GapSlider.Value); RefreshAfterEdit();
    }
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        var snapshot = _editor.CreateSaveSnapshot();
        try
        {
            _settings = await _backend.SaveLayoutsAsync(snapshot.Layouts);
            _loading = true; MasterEnabled.IsChecked = _settings.Enabled; _loading = false;
            _editor.AcceptSaved(snapshot);
            SetStatus(_editor.IsDirty ? "StatusSavedStillDirty" : _settings.Enabled ? "StatusSavedApplied" : "StatusSavedPaused");
        }
        catch (Exception ex) { ShowError(ex); }
        finally { SaveButton.IsEnabled = true; }
    }
    private async void MasterChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        MasterEnabled.IsEnabled = false;
        try { _settings = await _backend.SetEnabledAsync(MasterEnabled.IsChecked == true); }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _loading = true; MasterEnabled.IsChecked = _settings.Enabled; _loading = false;
            MasterEnabled.IsEnabled = true;
        }
        SetStatus(_settings.Enabled ? "StatusEnabled" : "StatusPaused");
    }
    private void StartupChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try { StartupRegistration.SetEnabled(StartOnLogin.IsChecked == true); }
        catch (Exception ex)
        {
            _loading = true; StartOnLogin.IsChecked = StartupRegistration.IsEnabled; _loading = false; ShowError(ex);
        }
    }
    private void ShowError(Exception ex) => MessageBox.Show(this, ex.Message, Localization.Current["ErrorSettingsTitle"], MessageBoxButton.OK, MessageBoxImage.Error);
    private void Identify_Click(object sender, RoutedEventArgs e)
    {
        int i = 0;
        foreach (var monitor in _monitors)
        {
            i++;
            var label = new Window { Width = 280, Height = 135, WindowStyle = WindowStyle.None, AllowsTransparency = true,
                Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize,
                Content = new Border { CornerRadius = new CornerRadius(14), Background = Brush("#263964"), Padding = new Thickness(24),
                    Child = new TextBlock { Text = Localization.Current.Format("IdentifyText", Localization.Current.Format("DisplayLabel", i), monitor.Summary), Foreground = Brushes.White, FontSize = 24, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center } } };
            label.Show();
            // SetWindowPos is in physical pixels, unlike WPF's Left/Top at mixed DPI.
            Native.SetWindowPos(new WindowInteropHelper(label).Handle, 0, monitor.WorkArea.X + 60, monitor.WorkArea.Y + 60, 350, 170, 0x14);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) => { timer.Stop(); label.Close(); }; timer.Start();
        }
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose && _editor.IsDirty && MessageBox.Show(this, Localization.Current["ConfirmDiscard"], "ScreenSplit",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) e.Cancel = true;
        if (!e.Cancel) _displayTimer.Stop();
        base.OnClosing(e);
    }
    public void Open()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Native.ShowWindow(new WindowInteropHelper(this).Handle, 5);
        Activate();
    }
    public void CloseForExit() { _allowClose = true; Close(); }
}
