using System.IO;
using System.Text;
using Csopak.Wpf.Models;

namespace Csopak.Wpf.Services;

// The application's pak-index.db is stored beside the executable. Legacy Qt
// CSPKIDX3 files are read for one-time cache migration, but never written back.
public static class IndexReader
{
    private const string CacheName = "pak-index.db";
    private const string LegacyCacheName = "csopak-index.db";
    private const uint LegacyVersion = 3;
    private const uint CacheVersion = 2;
    private const int MaxArchives = 100_000;
    private const int MaxResources = 1_000_000;

    public static bool Load(string cacheDirectory, IReadOnlyList<ArchiveInfo> archives)
    {
        var pakArchives = archives.Where(a => a.Kind == ArchiveKind.Pak).ToList();
        string path = Path.Combine(cacheDirectory, CacheName);
        if (!File.Exists(path)) return pakArchives.Count == 0;
        try
        {
            var byPath = pakArchives.ToDictionary(a => Path.GetFullPath(a.Path), StringComparer.OrdinalIgnoreCase);
            var staged = new Dictionary<ArchiveInfo, List<ResourceInfo>>();
            using var input = new BinaryReader(File.OpenRead(path), Encoding.Unicode);
            if (Encoding.ASCII.GetString(input.ReadBytes(8)) != "CSPKPAK1") return false;
            uint cacheVersion = input.ReadUInt32();
            if (cacheVersion is not (1 or CacheVersion)) return false;
            uint count = input.ReadUInt32();
            if (count > MaxArchives) return false;
            for (int i = 0; i < count; i++)
            {
                string fullPath = ReadString(input);
                long size = input.ReadInt64();
                long modifiedTicks = input.ReadInt64();
                uint entryCount = input.ReadUInt32();
                if (entryCount > MaxResources) throw new InvalidDataException("PAK cache resource count is too large.");
                bool matches = byPath.TryGetValue(Path.GetFullPath(fullPath), out var archive) &&
                    archive!.Size == size && archive.ModifiedUtc.Ticks == modifiedTicks;
                var resources = matches ? new List<ResourceInfo>((int)entryCount) : null;
                var previous = !matches && archive is not null ? new List<ResourceInfo>((int)entryCount) : null;
                for (int j = 0; j < entryCount; j++)
                {
                    string resourcePath = ReadString(input);
                    uint realSize = input.ReadUInt32();
                    uint flags = input.ReadUInt32();
                    DateTime? indexed = cacheVersion >= 2 ? ReadIndexedUtc(input) : archive?.ModifiedUtc;
                    ResourceChangeKind change = cacheVersion >= 2 ? ReadChangeKind(input) : ResourceChangeKind.None;
                    byte[]? hash = cacheVersion >= 2 ? ReadHash(input) : null;
                    var resource = new ResourceInfo(resourcePath, realSize, flags, j,
                        archive?.ModifiedUtc, false, null, indexed, change, hash);
                    resources?.Add(resource);
                    previous?.Add(resource);
                }
                if (resources is not null) staged[archive!] = resources;
                if (cacheVersion == 1 && resources is not null)
                {
                    archive!.PreviousResources.Clear();
                    archive.PreviousResources.AddRange(resources);
                }
                if (previous is not null)
                {
                    archive!.PreviousResources.Clear();
                    archive.PreviousResources.AddRange(previous);
                }
            }
            long trailingBytes = input.BaseStream.Length - input.BaseStream.Position;
            if (trailingBytes != 0)
            {
                if (trailingBytes != 9 || Encoding.ASCII.GetString(input.ReadBytes(8)) != "CSPKTHM1" ||
                    input.ReadByte() > 2 || input.BaseStream.Position != input.BaseStream.Length)
                    throw new InvalidDataException("PAK index trailing data is invalid.");
            }
            foreach (var (archive, resources) in staged)
            {
                if (cacheVersion == CacheVersion)
                {
                    archive.Resources.AddRange(resources);
                    archive.IsIndexed = true;
                }
            }
            return cacheVersion == CacheVersion && pakArchives.All(a => a.IsIndexed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException or ArgumentException)
        {
            return false; // A damaged cache is disposable; source archives are authoritative.
        }
    }

    public static void LoadLegacy(string directory, IReadOnlyList<ArchiveInfo> archives)
    {
        var pakArchives = archives.Where(a => a.Kind == ArchiveKind.Pak && !a.IsIndexed).ToList();
        string path = Path.Combine(directory, LegacyCacheName);
        if (!File.Exists(path) || pakArchives.Count == 0) return;
        try
        {
            var byName = pakArchives.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
            var staged = new Dictionary<ArchiveInfo, List<ResourceInfo>>();
            using var input = new BinaryReader(File.OpenRead(path), Encoding.Unicode);
            if (Encoding.ASCII.GetString(input.ReadBytes(8)) != "CSPKIDX3" || input.ReadUInt32() != LegacyVersion) return;
            uint count = input.ReadUInt32();
            if (count > MaxArchives) return;
            for (int i = 0; i < count; i++)
            {
                string name = ReadString(input);
                ulong size = input.ReadUInt64();
                long modified = input.ReadInt64();
                uint entryCount = input.ReadUInt32();
                if (entryCount > MaxResources) throw new InvalidDataException("Legacy cache resource count is too large.");
                bool matches = byName.TryGetValue(name, out var archive) && (ulong)archive!.Size == size &&
                    archive.ModifiedUtc.ToFileTimeUtc() == modified;
                var resources = matches ? new List<ResourceInfo>((int)entryCount) : null;
                var previous = !matches && archive is not null ? new List<ResourceInfo>((int)entryCount) : null;
                for (int j = 0; j < entryCount; j++)
                {
                    string resourcePath = ReadString(input);
                    uint realSize = input.ReadUInt32();
                    uint flags = input.ReadUInt32();
                    var resource = new ResourceInfo(resourcePath, realSize, flags, j, archive?.ModifiedUtc, false,
                        null, archive?.ModifiedUtc, ResourceChangeKind.None, null);
                    resources?.Add(resource);
                    previous?.Add(resource);
                }
                if (resources is not null) staged[archive!] = resources;
                if (previous is not null)
                {
                    archive!.PreviousResources.Clear();
                    archive.PreviousResources.AddRange(previous);
                }
            }
            foreach (var (archive, resources) in staged)
            {
                archive.Resources.AddRange(resources);
                archive.IsIndexed = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException or ArgumentException)
        {
            // Legacy caches are imported only when their archive identity still matches.
        }
    }

    public static void Save(string cacheDirectory, IReadOnlyList<ArchiveInfo> archives)
    {
        string target = Path.Combine(cacheDirectory, CacheName);
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var indexed = archives.Where(a => a.IsIndexed && a.Kind == ArchiveKind.Pak).ToList();
            using (var output = new BinaryWriter(new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None), Encoding.Unicode))
            {
                output.Write(Encoding.ASCII.GetBytes("CSPKPAK1"));
                output.Write(CacheVersion);
                output.Write(checked((uint)indexed.Count));
                foreach (var archive in indexed)
                {
                    WriteString(output, Path.GetFullPath(archive.Path));
                    output.Write(archive.Size);
                    output.Write(archive.ModifiedUtc.Ticks);
                    output.Write(checked((uint)archive.Resources.Count));
                    foreach (var resource in archive.Resources)
                    {
                        WriteString(output, resource.Path);
                        output.Write(resource.Size);
                        output.Write(resource.Flags);
                        output.Write(resource.IndexedUtc?.Ticks ?? 0L);
                        output.Write((byte)resource.ChangeKind);
                        byte[] hash = resource.ContentHash is { Length: <= 64 } value ? value : [];
                        output.Write((byte)hash.Length);
                        output.Write(hash);
                    }
                }
            }
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static int? ReadLegacyTheme(string cacheDirectory)
    {
        string path = Path.Combine(cacheDirectory, CacheName);
        if (!File.Exists(path)) return null;
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length < 9) return null;
            input.Seek(-9, SeekOrigin.End);
            Span<byte> footer = stackalloc byte[9];
            input.ReadExactly(footer);
            return Encoding.ASCII.GetString(footer[..8]) == "CSPKTHM1" && footer[8] <= 2 ? footer[8] : null;
        }
        catch (IOException) { return null; }
    }

    private static string ReadString(BinaryReader input)
    {
        uint length = input.ReadUInt32();
        if (length > 1_048_576) throw new InvalidDataException("Index string is too long.");
        int byteCount = checked((int)length * 2);
        byte[] bytes = input.ReadBytes(byteCount);
        if (bytes.Length != byteCount) throw new EndOfStreamException("Index string is truncated.");
        return Encoding.Unicode.GetString(bytes);
    }

    private static DateTime? ReadIndexedUtc(BinaryReader input)
    {
        long ticks = input.ReadInt64();
        return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
    }

    private static ResourceChangeKind ReadChangeKind(BinaryReader input)
    {
        byte value = input.ReadByte();
        return value <= (byte)ResourceChangeKind.Edited ? (ResourceChangeKind)value : ResourceChangeKind.None;
    }

    private static byte[]? ReadHash(BinaryReader input)
    {
        int length = input.ReadByte();
        if (length > 64) throw new InvalidDataException("PAK resource hash is too long.");
        byte[] hash = input.ReadBytes(length);
        if (hash.Length != length) throw new EndOfStreamException("PAK resource hash is truncated.");
        return length == 0 ? null : hash;
    }

    private static void WriteString(BinaryWriter output, string value)
    {
        output.Write(checked((uint)value.Length));
        output.Write(Encoding.Unicode.GetBytes(value));
    }
}
