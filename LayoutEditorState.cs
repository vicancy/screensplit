using System;
using System.Collections.Generic;
using System.Linq;

namespace ScreenSplit;

internal sealed record LayoutSaveSnapshot(int Revision, Dictionary<string, MonitorLayout> Layouts);

// Owns editable layouts and selection independently of controls and pixel rendering.
internal sealed class LayoutEditorState
{
    private readonly Dictionary<string, MonitorLayout> _drafts = new();
    private int _savedRevision;
    public MonitorInfo? Monitor { get; private set; }
    public MonitorLayout? Draft { get; private set; }
    public string? SelectedId { get; private set; }
    public LayoutPreset? SelectedPreset { get; private set; }
    public int Revision { get; private set; }
    public bool IsDirty => Revision != _savedRevision;
    public int ZoneCount => Draft?.Root.Leaves().Count() ?? 0;
    private LayoutNode? SelectedParent => SelectedId is null ? null : Draft?.Root.ParentOf(SelectedId);
    public bool CanMerge => SelectedParent is { First.IsLeaf: true, Second.IsLeaf: true };

    public void SelectMonitor(MonitorInfo? monitor, AppSettings settings)
    {
        bool sameLayout = Monitor?.LayoutKey == monitor?.LayoutKey;
        Monitor = monitor;
        if (sameLayout) return;
        Draft = null;
        if (monitor is not null)
        {
            if (!_drafts.TryGetValue(monitor.LayoutKey, out var draft))
                _drafts[monitor.LayoutKey] = draft = settings.For(monitor).Clone();
            Draft = draft;
        }
        SelectedId = Draft?.Root.Leaves().First().Id;
        SelectedPreset = null;
    }
    public void SelectZone(string id)
    {
        if (Draft?.Root.Find(id) is { IsLeaf: true }) SelectedId = id;
    }
    public void ApplyPreset(LayoutPreset preset)
    {
        if (Draft is null) return;
        Draft.Root = LayoutNode.Preset(preset);
        SelectedId = Draft.Root.Leaves().First().Id;
        SelectedPreset = preset;
        Revision++;
    }
    public bool CanSplit(string axis)
    {
        if (axis is not ("vertical" or "horizontal") || Monitor is null || SelectedId is null ||
            Draft?.Root.Find(SelectedId) is not { IsLeaf: true } || ZoneCount >= LayoutLimits.MaximumZones) return false;
        var bounds = LayoutGeometry.Zones(Draft.Root, Monitor.WorkArea, Draft.Gap).First(z => z.Id == SelectedId).Bounds;
        return axis == "vertical" ? bounds.Width >= 2 * LayoutLimits.MinimumZoneWidth : bounds.Height >= 2 * LayoutLimits.MinimumZoneHeight;
    }
    public void SplitSelected(string axis)
    {
        if (!CanSplit(axis)) return;
        var node = Draft!.Root.Find(SelectedId!)!;
        node.Split(axis); SelectedId = node.First!.Id;
        SelectedPreset = null; Revision++;
    }
    public void MergeSelected()
    {
        if (!CanMerge) return;
        var parent = SelectedParent!;
        parent.Merge(); SelectedId = parent.Id;
        SelectedPreset = null; Revision++;
    }
    public void ResizeDivider(string id, double ratio)
    {
        if (!double.IsFinite(ratio) || Monitor is null || Draft?.Root.Find(id) is not { IsLeaf: false } node) return;
        bool vertical = node.Axis == "vertical";
        double span = 0;
        LayoutGeometry.Walk(Draft.Root, Monitor.WorkArea, (_, _) => { }, (branch, bounds, _) =>
        {
            if (branch.Id == id) span = vertical ? bounds.Width : bounds.Height;
        });
        if (span <= 0) return;
        var first = LayoutGeometry.MinimumSize(node.First!);
        var second = LayoutGeometry.MinimumSize(node.Second!);
        double min = Math.Max(LayoutLimits.MinimumRatio, (vertical ? first.Width : first.Height) / span);
        double max = Math.Min(LayoutLimits.MaximumRatio, 1 - (vertical ? second.Width : second.Height) / span);
        if (min > max) return;
        ratio = Math.Clamp(ratio, min, max);
        if (node.Ratio == ratio) return;
        node.Ratio = ratio; SelectedPreset = null; Revision++;
    }
    public void SetGap(int gap)
    {
        gap = Math.Clamp(gap, 0, LayoutLimits.MaximumGap);
        if (Draft is null || Draft.Gap == gap) return;
        Draft.Gap = gap; Revision++;
    }
    public void SetEnabled(bool enabled)
    {
        if (Draft is null || Draft.Enabled == enabled) return;
        Draft.Enabled = enabled; Revision++;
    }
    public LayoutSaveSnapshot CreateSaveSnapshot() =>
        new(Revision, _drafts.ToDictionary(p => p.Key, p => p.Value.Clone()));
    public void AcceptSaved(LayoutSaveSnapshot snapshot) => _savedRevision = snapshot.Revision;
}
