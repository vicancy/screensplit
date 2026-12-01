using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ScreenSplit;

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public long Overlap(PixelRect other) => (long)Math.Max(0, Math.Min(Right, other.Right) - Math.Max(X, other.X)) *
        Math.Max(0, Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y));
    public double DistanceSquared(PixelRect other)
    {
        double dx = X + Width / 2.0 - other.X - other.Width / 2.0;
        double dy = Y + Height / 2.0 - other.Y - other.Height / 2.0;
        return dx * dx + dy * dy;
    }
}

public enum LayoutPreset { Whole, TwoColumns, TwoRows, WideLeft, ThreeColumns, ThreeRows, Grid }

internal static class LayoutLimits
{
    public const int MaximumZones = 16, MaximumGap = 48;
    public const int MinimumZoneWidth = 120, MinimumZoneHeight = 80;
    public const double MinimumRatio = 0.1, MaximumRatio = 0.9;
}

public sealed class LayoutNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    // Vertical is a vertical divider (left/right panes); horizontal is top/bottom.
    public string? Axis { get; set; }
    public double Ratio { get; set; } = 0.5;
    public LayoutNode? First { get; set; }
    public LayoutNode? Second { get; set; }
    public bool IsLeaf => First is null || Second is null;
    public LayoutNode Clone() => JsonSerializer.Deserialize<LayoutNode>(JsonSerializer.Serialize(this))!;
    public LayoutNode? Find(string id) => Id == id ? this : First?.Find(id) ?? Second?.Find(id);
    public LayoutNode? ParentOf(string id) => First?.Id == id || Second?.Id == id ? this : First?.ParentOf(id) ?? Second?.ParentOf(id);
    public IEnumerable<LayoutNode> Leaves()
    {
        if (IsLeaf) { yield return this; yield break; }
        foreach (var leaf in First!.Leaves()) yield return leaf;
        foreach (var leaf in Second!.Leaves()) yield return leaf;
    }
    public void Split(string axis)
    {
        Axis = axis; Ratio = 0.5; First = new(); Second = new();
    }
    public void Merge() { Axis = null; First = null; Second = null; }

    public static LayoutNode Preset(LayoutPreset preset)
    {
        var root = new LayoutNode();
        if (preset == LayoutPreset.Whole) return root;
        root.Split(preset is LayoutPreset.TwoRows or LayoutPreset.ThreeRows ? "horizontal" : "vertical");
        if (preset == LayoutPreset.WideLeft) root.Ratio = 0.65;
        if (preset is LayoutPreset.ThreeColumns or LayoutPreset.ThreeRows)
        {
            root.Ratio = 1.0 / 3;
            root.Second!.Split(root.Axis!);
        }
        if (preset == LayoutPreset.Grid) { root.First!.Split("horizontal"); root.Second!.Split("horizontal"); }
        return root;
    }

    public void Validate() => Validate(new HashSet<string>(StringComparer.Ordinal), 0);
    private void Validate(HashSet<string> ids, int depth)
    {
        if (depth > 16 || string.IsNullOrWhiteSpace(Id)) throw new InvalidDataException(Localization.Current["ErrorInvalidStructure"]);
        if (!ids.Add(Id)) throw new InvalidDataException(Localization.Current["ErrorInvalidZones"]);
        if (First is null && Second is null) return;
        if (First is null || Second is null || Axis is not ("vertical" or "horizontal") ||
            !double.IsFinite(Ratio) || Ratio < LayoutLimits.MinimumRatio || Ratio > LayoutLimits.MaximumRatio)
            throw new InvalidDataException(Localization.Current["ErrorInvalidRatio"]);
        First.Validate(ids, depth + 1); Second.Validate(ids, depth + 1);
    }
}

public sealed record Zone(string Id, PixelRect Bounds);
public static class LayoutGeometry
{
    public static (int Width, int Height) MinimumSize(LayoutNode node)
    {
        if (node.IsLeaf) return (LayoutLimits.MinimumZoneWidth, LayoutLimits.MinimumZoneHeight);
        var first = MinimumSize(node.First!); var second = MinimumSize(node.Second!);
        return node.Axis == "vertical" ? (first.Width + second.Width, Math.Max(first.Height, second.Height)) :
            (Math.Max(first.Width, second.Width), first.Height + second.Height);
    }
    public static List<Zone> Zones(LayoutNode node, PixelRect area, int gap = 0)
    {
        var result = new List<Zone>();
        Walk(node, area, (leaf, bounds) =>
        {
            int inset = Math.Clamp(gap, 0, Math.Max(0, Math.Min(bounds.Width, bounds.Height) / 4));
            int leading = inset / 2, trailing = inset - leading;
            result.Add(new(leaf.Id, new(bounds.X + leading, bounds.Y + leading,
                Math.Max(1, bounds.Width - leading - trailing), Math.Max(1, bounds.Height - leading - trailing))));
        });
        return result;
    }

    public static void Walk(LayoutNode node, PixelRect area, Action<LayoutNode, PixelRect> leaf,
        Action<LayoutNode, PixelRect, int>? divider = null)
    {
        if (node.IsLeaf) { leaf(node, area); return; }
        bool vertical = node.Axis == "vertical";
        int total = vertical ? area.Width : area.Height;
        int cut = Math.Clamp((int)Math.Round(total * node.Ratio), 1, Math.Max(1, total - 1));
        divider?.Invoke(node, area, cut);
        Walk(node.First!, vertical ? area with { Width = cut } : area with { Height = cut }, leaf, divider);
        Walk(node.Second!, vertical ? new(area.X + cut, area.Y, area.Width - cut, area.Height) :
            new(area.X, area.Y + cut, area.Width, area.Height - cut), leaf, divider);
    }

    public static Zone Pick(IReadOnlyList<Zone> zones, PixelRect window) => zones
        .OrderByDescending(z => z.Bounds.Overlap(window)).ThenBy(z => z.Bounds.DistanceSquared(window)).First();
}

public readonly record struct MonitorLayoutKey(string MonitorId, bool? IsPortrait = null)
{
    private const string PortraitSuffix = "|portrait";
    private const string LandscapeSuffix = "|landscape";
    public override string ToString() => MonitorId + (IsPortrait switch
        { true => PortraitSuffix, false => LandscapeSuffix, null => "" });
    public static MonitorLayoutKey Parse(string key)
    {
        if (key.EndsWith(PortraitSuffix, StringComparison.Ordinal)) return new(key[..^PortraitSuffix.Length], true);
        if (key.EndsWith(LandscapeSuffix, StringComparison.Ordinal)) return new(key[..^LandscapeSuffix.Length], false);
        return new(key);
    }
}

public sealed class MonitorLayout
{
    public bool Enabled { get; set; } = true;
    public int Gap { get; set; }
    public LayoutNode Root { get; set; } = new();
    public MonitorLayout Clone() => new() { Enabled = Enabled, Gap = Gap, Root = Root.Clone() };
}

public sealed class AppSettings
{
    public string Language { get; set; } = "system";
    public bool Enabled { get; set; } = true;
    public Dictionary<string, MonitorLayout> Monitors { get; set; } = new();
    public MonitorLayout For(MonitorInfo monitor)
    {
        if (Monitors.TryGetValue(monitor.LayoutKey, out var layout)) return layout;
        // Keep legacy layouts as the starting point until each orientation is saved.
        return Monitors.TryGetValue(monitor.StableId, out layout) ? layout : new();
    }
    public AppSettings Clone() => new() { Enabled = Enabled, Language = Language, Monitors = Monitors.ToDictionary(p => p.Key, p => p.Value.Clone()) };
    public AppSettings WithLayouts(IReadOnlyDictionary<string, MonitorLayout> layouts)
    {
        var merged = new AppSettings { Enabled = Enabled, Language = Language, Monitors = new(Monitors) };
        foreach (var (id, layout) in layouts) merged.Monitors[id] = layout;
        // Validate incoming trees before cloning; the result owns one independent copy.
        merged.Validate();
        return merged.Clone();
    }
    public void Validate()
    {
        if (!Localization.IsSupportedLanguage(Language)) throw new InvalidDataException(Localization.Current["ErrorUnsupportedLanguage"]);
        if (Monitors is null) throw new InvalidDataException(Localization.Current["ErrorInvalidMonitors"]);
        var monitorIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, layout) in Monitors)
        {
            var identity = MonitorLayoutKey.Parse(key);
            if (string.IsNullOrWhiteSpace(identity.MonitorId) || identity.MonitorId.Length > 512 || layout?.Root is null || layout.Gap is < 0 or > LayoutLimits.MaximumGap)
                throw new InvalidDataException(Localization.Current["ErrorInvalidLayout"]);
            monitorIds.Add(identity.MonitorId);
            if (monitorIds.Count > 128) throw new InvalidDataException(Localization.Current["ErrorInvalidMonitors"]);
            layout.Root.Validate();
            if (layout.Root.Leaves().Count() > LayoutLimits.MaximumZones)
                throw new InvalidDataException(Localization.Current["ErrorInvalidZones"]);
        }
    }
}

public sealed class SettingsStore
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenSplit");
    public string FilePath { get; }
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public SettingsStore(string? path = null) => FilePath = path ?? Path.Combine(Folder, "settings.json");
    public AppSettings Load(out string? warning)
    {
        warning = null;
        if (!File.Exists(FilePath)) return new();
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? throw new InvalidDataException(Localization.Current["ErrorEmptyConfig"]);
            settings.Validate();
            return settings;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            // Keep the original for recovery before any future save can replace it.
            var backup = FilePath + ".invalid-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            File.Copy(FilePath, backup);
            warning = Localization.Current.Format("ConfigRecovered", backup, ex.Message);
            return new();
        }
    }
    public void Save(AppSettings settings)
    {
        settings.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporary, FilePath, true);
    }
}
