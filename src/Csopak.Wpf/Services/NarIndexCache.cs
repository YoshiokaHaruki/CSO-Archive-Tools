using System.IO;
using System.Text;
using Csopak.Wpf.Models;

namespace Csopak.Wpf.Services;

// Kept separate from PAK cache and stored beside the application executable.
public static class NarIndexCache
{
    private static readonly byte[] Magic = "CSNARIDX"u8.ToArray();
    private const int Version = 1;
    private const int MaxArchives = 100_000;
    private const int MaxEntriesPerArchive = 2_000_000;

    public static bool Load(string directory, IReadOnlyList<ArchiveInfo> archives)
    {
        var narArchives = archives.Where(a => a.Kind == ArchiveKind.Nar).ToList();
        string cachePath = Path.Combine(directory, "nar-index.db");
        if (!File.Exists(cachePath)) return narArchives.Count == 0;
        try
        {
            var byPath = archives.Where(a => a.Kind == ArchiveKind.Nar)
                .ToDictionary(a => Path.GetFullPath(a.Path), StringComparer.OrdinalIgnoreCase);
            var staged = new Dictionary<ArchiveInfo, List<ResourceInfo>>();
            using var reader = new BinaryReader(File.OpenRead(cachePath), Encoding.UTF8);
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic) || reader.ReadInt32() != Version) return false;
            int count = reader.ReadInt32();
            if (count is < 0 or > MaxArchives) return false;
            for (int i = 0; i < count; i++)
            {
                string fullPath = ReadString(reader);
                long length = reader.ReadInt64();
                long archiveWriteTicks = reader.ReadInt64();
                int resourcesCount = reader.ReadInt32();
                if (resourcesCount is < 0 or > MaxEntriesPerArchive) throw new InvalidDataException("NAR cache entry count is invalid.");
                bool matches = byPath.TryGetValue(fullPath, out var archive) && archive.Size == length &&
                    archive.ModifiedUtc.Ticks == archiveWriteTicks;
                var entries = matches ? new List<ResourceInfo>(resourcesCount) : null;
                for (int j = 0; j < resourcesCount; j++)
                {
                    string path = ReadString(reader);
                    uint size = reader.ReadUInt32();
                    uint flags = reader.ReadUInt32();
                    long modifiedTicks = reader.ReadInt64();
                    entries?.Add(new ResourceInfo(path, size, flags, j, new DateTime(modifiedTicks, DateTimeKind.Utc), true,
                        flags switch { 0 => "Raw", 1 => "Encoded", _ => "Encoded + compressed" }));
                }
                if (entries is not null) staged[archive!] = entries;
            }
            foreach (var (archive, entries) in staged)
            {
                archive.Resources.Clear();
                archive.Resources.AddRange(entries);
                archive.IsIndexed = true;
            }
            return narArchives.All(a => a.IsIndexed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            // This cache is disposable; corrupt or stale entries are rebuilt from the NAR source.
            return false;
        }
    }

    public static void Save(string directory, IReadOnlyList<ArchiveInfo> archives)
    {
        string target = Path.Combine(directory, "nar-index.db");
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var indexed = archives.Where(a => a.Kind == ArchiveKind.Nar && a.IsIndexed).ToList();
            using (var writer = new BinaryWriter(new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None), Encoding.UTF8))
            {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(indexed.Count);
                foreach (var archive in indexed)
                {
                    WriteString(writer, Path.GetFullPath(archive.Path));
                    writer.Write(archive.Size);
                    writer.Write(archive.ModifiedUtc.Ticks);
                    writer.Write(archive.Resources.Count);
                    foreach (var resource in archive.Resources)
                    {
                        WriteString(writer, resource.Path);
                        writer.Write(resource.Size);
                        writer.Write(resource.Flags);
                        writer.Write((resource.ModifiedUtc ?? archive.ModifiedUtc).ToUniversalTime().Ticks);
                    }
                }
            }
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string ReadString(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length is < 0 or > 1_048_576) throw new InvalidDataException("NAR cache string length is invalid.");
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length) throw new EndOfStreamException();
        return Encoding.UTF8.GetString(bytes);
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }
}
