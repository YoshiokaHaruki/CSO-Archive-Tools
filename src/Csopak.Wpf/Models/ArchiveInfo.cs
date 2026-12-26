using System.Windows.Media;
using Csopak.Wpf.Services;

namespace Csopak.Wpf.Models;

public sealed class ArchiveInfo
{
    public required string Path { get; init; }
    public ArchiveKind Kind { get; init; }
    public string FormatName => Kind == ArchiveKind.Nar ? "NAR" : "PAK";
    public string Name => System.IO.Path.GetFileName(Path);
    public long Size { get; init; }
    public DateTime ModifiedUtc { get; init; }
    public List<ResourceInfo> Resources { get; } = [];
    // Kept only while a stale archive is being rebuilt so the new index can classify entries.
    public List<ResourceInfo> PreviousResources { get; } = [];
    public bool IsIndexed { get; set; }
    public int MatchCount { get; set; }
    public string DisplayName => MatchCount > 0 ? $"{Name} ({MatchCount})" : Name;
}

public sealed record ResourceInfo(string Path, uint Size, uint Flags, int Index,
    DateTime? ModifiedUtc = null, bool HasEntryTimestamp = false, string? StorageLabel = null,
    DateTime? IndexedUtc = null, ResourceChangeKind ChangeKind = ResourceChangeKind.None,
    byte[]? ContentHash = null)
{
    public string Name => System.IO.Path.GetFileName(Path.Replace('\\', '/'));
}

public enum ResourceChangeKind { None, New, Edited }

public enum ArchiveKind { Pak, Nar }

public enum ResourceKind { Folder, Audio, Image, Text, Object, Texture, Video, Table, Database, Other, Back }

public sealed class ResourceRow
{
    public required string Name { get; init; }
    public required ResourceKind Kind { get; init; }
    public string? FolderPath { get; init; }
    public ResourceInfo? Resource { get; init; }
    public string SizeText => Resource is null ? "—" : ByteSize.Format(Resource.Size);
    public string StorageText => Resource is null ? "—" : Resource.StorageLabel ?? Storage.Format(Resource.Flags);
    public DateTime? ModifiedUtc => Resource?.ModifiedUtc;
    public DateTime? IndexedUtc => Resource?.IndexedUtc;
    public ResourceChangeKind ChangeKind => Resource?.ChangeKind ?? ResourceChangeKind.None;
    public string ModifiedText => ModifiedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
    public string ModifiedToolTip => Resource?.HasEntryTimestamp == true ? "NAR entry timestamp" : "Archive modified date";
    public string IndexedText => Resource?.IndexedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
    public string ChangeText => Resource?.ChangeKind switch
    {
        ResourceChangeKind.New => "NEW",
        ResourceChangeKind.Edited => "EDITED",
        _ => ""
    };
    public string ChangeToolTip => Resource?.ChangeKind switch
    {
        ResourceChangeKind.New => "New resource path detected during PAK reindexing",
        ResourceChangeKind.Edited => "Resource content changed since the previous PAK index",
        _ => ""
    };
    public string ChangeColor => Resource?.ChangeKind switch
    {
        ResourceChangeKind.New => "#40AF88",
        ResourceChangeKind.Edited => "#DA9850",
        _ => "Transparent"
    };
    public Geometry IconGeometry => Kind switch
    {
        ResourceKind.Folder => FluentIcons.Folder,
        ResourceKind.Audio => FluentIcons.Audio,
        ResourceKind.Image => FluentIcons.Image,
        ResourceKind.Text => FluentIcons.Text,
        ResourceKind.Object => FluentIcons.Object,
        ResourceKind.Texture => FluentIcons.Texture,
        ResourceKind.Video => FluentIcons.Video,
        ResourceKind.Table => FluentIcons.Table,
        ResourceKind.Database => FluentIcons.Database,
        ResourceKind.Back => FluentIcons.Back,
        _ => FluentIcons.Other
    };
    public string IconColor => Kind switch
    {
        ResourceKind.Folder => "#258BF2",
        ResourceKind.Audio => "#09BCE8",
        ResourceKind.Image => "#9D6CF4",
        ResourceKind.Text => "#8EA3BF",
        ResourceKind.Object => "#8175F1",
        ResourceKind.Texture => "#00BEBE",
        ResourceKind.Video => "#C377EC",
        ResourceKind.Table => "#40AF88",
        ResourceKind.Database => "#DA9850",
        ResourceKind.Back => "#8EA3BF",
        _ => "#8EA3BF"
    };
}

public static class ByteSize
{
    public static string Format(ulong bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = -1;
        do { value /= 1024; unit++; } while (value >= 1024 && unit < units.Length - 1);
        return $"{value:0.##} {units[unit]}";
    }
}

public static class Storage
{
    public static string Format(uint flags)
    {
        if (flags == 0) return "Raw";
        var parts = new List<string>();
        if ((flags & 1) != 0) parts.Add("Compressed");
        if ((flags & 6) == 6) parts.Add("Encrypted ×2");
        else if ((flags & 2) != 0) parts.Add("Encrypted");
        else if ((flags & 4) != 0) parts.Add("Encrypted (secondary)");
        if ((flags & ~7u) != 0) parts.Add($"Unknown (0x{flags & ~7u:X})");
        return string.Join(" + ", parts);
    }
}
