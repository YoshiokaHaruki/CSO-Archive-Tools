using Csopak.Wpf.Models;

namespace Csopak.Wpf.Services;

public sealed class ResourceNavigator
{
    private readonly Stack<string> history = new();
    public string RootPath { get; private set; } = "lstrike";
    public string CurrentPath { get; private set; } = "lstrike";
    public bool CanGoBack => history.Count > 0;

    public void Reset(IReadOnlyList<ResourceInfo>? resources = null)
    {
        history.Clear();
        RootPath = FindRoot(resources) ?? "lstrike";
        CurrentPath = RootPath;
    }

    public void EnsureRoot(IReadOnlyList<ResourceInfo> resources)
    {
        if (history.Count > 0) return;
        RootPath = FindRoot(resources) ?? "lstrike";
        CurrentPath = RootPath;
    }

    private static string? FindRoot(IReadOnlyList<ResourceInfo>? resources)
    {
        if (resources is null || resources.Count == 0) return null;
        var roots = resources.Select(r => Normalize(r.Path).Split('/', 2)[0])
            .Where(root => root.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (roots.Contains("lstrike", StringComparer.OrdinalIgnoreCase)) return "lstrike";
        return roots.OrderBy(root => root, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    public void Open(string path)
    {
        history.Push(CurrentPath);
        CurrentPath = path;
    }

    public void Back()
    {
        if (history.Count > 0) CurrentPath = history.Pop();
    }

    public void NavigateTo(string path)
    {
        string normalized = Normalize(path).TrimEnd('/');
        if (normalized != RootPath && !normalized.StartsWith(RootPath + "/", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Breadcrumb path is outside {RootPath}.", nameof(path));
        history.Clear();
        string[] parts = normalized.Split('/');
        for (int i = 1; i < parts.Length; i++)
            history.Push(string.Join('/', parts.Take(i)));
        CurrentPath = normalized;
    }

    public IReadOnlyList<ResourceRow> Browse(IReadOnlyList<ResourceInfo> resources)
    {
        var rows = new List<ResourceRow>
        {
            new() { Name = "Back", Kind = ResourceKind.Back }
        };
        string prefix = CurrentPath.TrimEnd('/') + "/";
        var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<ResourceInfo>();
        foreach (var resource in resources)
        {
            string path = Normalize(resource.Path);
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string remaining = path[prefix.Length..];
            int slash = remaining.IndexOf('/');
            if (slash >= 0) folders.Add(remaining[..slash]);
            else if (remaining.Length > 0) files.Add(resource);
        }

        foreach (string folder in folders)
        {
            string actual = prefix + folder;
            string label = folder;
            while (TryOnlySubfolder(resources, actual, out string? child))
            {
                actual += "/" + child;
                label += "/" + child;
            }
            rows.Add(new ResourceRow { Name = label + "/", Kind = ResourceKind.Folder, FolderPath = actual });
        }

        foreach (var file in files.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            rows.Add(new ResourceRow { Name = file.Name, Kind = KindOf(file.Path), Resource = file });
        return rows;
    }

    private static bool TryOnlySubfolder(IReadOnlyList<ResourceInfo> resources, string path, out string? child)
    {
        child = null;
        string prefix = path.TrimEnd('/') + "/";
        foreach (var resource in resources)
        {
            string full = Normalize(resource.Path);
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string relative = full[prefix.Length..];
            int slash = relative.IndexOf('/');
            if (slash < 0) return false; // A direct file prevents compression.
            string candidate = relative[..slash];
            if (child is not null && !candidate.Equals(child, StringComparison.OrdinalIgnoreCase)) return false;
            child = candidate;
        }
        return child is not null;
    }

    public static ResourceKind KindOf(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".wav" or ".mp3" or ".ogg" or ".flac" => ResourceKind.Audio,
        ".tga" or ".png" or ".bmp" or ".jpg" or ".jpeg" or ".gif" or ".dds" => ResourceKind.Image,
        ".txt" or ".json" or ".env" or ".cfg" or ".ini" or ".xml" or ".log" or ".lst" or ".res" => ResourceKind.Text,
        ".bsp" or ".mdl" => ResourceKind.Object,
        ".wad" or ".spr" => ResourceKind.Texture,
        ".webm" => ResourceKind.Video,
        ".csv" => ResourceKind.Table,
        ".db" => ResourceKind.Database,
        _ => ResourceKind.Other
    };

    public static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
}
