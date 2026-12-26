using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Csopak.Wpf.Models;
using Csopak.Wpf.Nar;
using Csopak.Wpf.Pak;

namespace Csopak.Wpf.Services;

public sealed class MapResourcePlan(string mapPath, string gameRoot, string name)
{
    public string MapPath { get; } = mapPath;
    public string GameRoot { get; } = gameRoot;
    public string Name { get; } = name;
    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Errors { get; } = [];
    public List<string> Excluded { get; } = [];
    public HashSet<string> ExternalTextures { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> CleanupFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ResourcePathErrors { get; } = [];
}

/// <summary>Finds explicit GoldSrc dependencies without modifying the source archives.</summary>
public sealed class MapResourceProcessing
{
    private sealed class ForwardProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
    private sealed record Source(TextureArchive Archive, ResourceInfo Resource, string FullPath);
    private readonly string destination;
    private readonly MapProcessingSettings options;
    private readonly IProgress<ModelProcessingProgress> progress;
    private readonly Dictionary<string, List<Source>> index = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> exclusions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> createdFiles;
    private readonly Dictionary<MapResourcePlan, string> completedPacks = [];
    private static readonly Regex Tokens = new("\\\"([^\\\"]*)\\\"|([{}])|//[^\\r\\n]*", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private static readonly Regex Resource = new(@"(?:^|[\s;])([^\s;""<>]+\.(?:mdl|spr|wav|mp3|tga|bmp|dds|wad))(?=$|[\s;])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    public MapResourceProcessing(string destination, IReadOnlyList<TextureArchive> archives,
        MapProcessingSettings options, string settingsDirectory, IProgress<ModelProcessingProgress> progress,
        IEnumerable<string>? extractedFiles = null, IProgress<WorkProgress>? updates = null,
        CancellationToken cancellation = default)
    {
        this.destination = Root(destination);
        this.options = options;
        this.progress = progress;
        createdFiles = new HashSet<string>((extractedFiles ?? []).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var dependencies = LoadDependencyArchives(archives, settingsDirectory);
        int indexed = 0;
        foreach (var snapshot in dependencies)
        {
            cancellation.ThrowIfCancellationRequested();
            updates?.Report(new("Indexing map resources", snapshot.Path, indexed++, dependencies.Count));
            var archive = snapshot;
            if (archive.Resources.Count == 0)
            {
                // The main window may still be indexing other archives in the background.
                try
                {
                    var info = new FileInfo(archive.Path);
                    if (info.Length != archive.Size || info.LastWriteTimeUtc != archive.ModifiedUtc)
                        throw new InvalidDataException("Archive changed after indexing; refresh it before extraction.");
                    IReadOnlyList<ResourceInfo> resources;
                    if (archive.Kind == ArchiveKind.Nar) resources = NarArchive.ReadIndex(archive.Path);
                    else
                    {
                        var pak = new PakFile(File.ReadAllBytes(archive.Path), Path.GetFileName(archive.Path));
                        pak.Parse();
                        resources = pak.Entries.Select(entry => entry.ToResourceInfo()).ToArray();
                    }
                    archive = archive with { Resources = resources };
                }
                catch (Exception ex) when (Expected(ex))
                {
                    progress.Report(new($"Map resource index unavailable: {archive.Path} — {ex.Message}", IsFailure: true));
                    continue;
                }
            }
            foreach (var resource in archive.Resources)
            {
                string path;
                try { path = ModelTextureCatalog.NormalizePath(resource.Path); }
                catch (InvalidDataException) { continue; }
                var source = new Source(archive, resource, path);
                AddIndex(path, source);
                AddIndex(Normalize(path), source);
                int slash = path.IndexOf('/');
                if (slash >= 0 && IsGameFolder(path[..slash])) AddIndex(path[(slash + 1)..], source);
            }
        }
        if (!string.IsNullOrWhiteSpace(options.ExclusionList))
        {
            string file = Path.GetFullPath(options.ExclusionList, settingsDirectory);
            if (new FileInfo(file).Length > 4 * 1024 * 1024) throw new InvalidDataException("Resource exclusion list is too large.");
            foreach (string line in File.ReadLines(file))
            {
                string path = line.Trim();
                if (path.Length > 0 && !path.StartsWith('#') && !path.StartsWith("//")) exclusions.Add(Normalize(path));
            }
        }
    }

    private IReadOnlyList<TextureArchive> LoadDependencyArchives(IReadOnlyList<TextureArchive> archives, string settingsDirectory)
    {
        var found = archives.ToDictionary(a => Path.GetFullPath(a.Path), StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var archive in archives)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(archive.Path))!;
            directories.Add(directory);
            if (Path.GetFileName(directory).Equals("Packer", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileName(Path.GetDirectoryName(directory)), "Data", StringComparison.OrdinalIgnoreCase))
                directories.Add(Path.GetDirectoryName(directory)!);
            if (Path.GetFileName(directory).Equals("Data", StringComparison.OrdinalIgnoreCase))
                directories.Add(Path.Combine(directory, "Packer"));
        }
        foreach (string directory in directories)
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                foreach (string path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                    .Where(p => Path.GetExtension(p).Equals(".pak", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(p).Equals(".nar", StringComparison.OrdinalIgnoreCase)))
                {
                    if (found.ContainsKey(path)) continue;
                    var info = new FileInfo(path);
                    found[path] = new(path, info.Length, info.LastWriteTimeUtc,
                        Path.GetExtension(path).Equals(".nar", StringComparison.OrdinalIgnoreCase) ? ArchiveKind.Nar : ArchiveKind.Pak, []);
                }
            }
            catch (Exception ex) when (Expected(ex))
            { progress.Report(new($"Map dependency archive discovery failed: {directory} — {ex.Message}", IsFailure: true)); }
        }
        var missing = found.Values.Where(a => a.Resources.Count == 0).Select(a => new ArchiveInfo
        { Path = a.Path, Size = a.Size, ModifiedUtc = a.ModifiedUtc, Kind = a.Kind }).ToArray();
        IndexReader.Load(settingsDirectory, missing);
        NarIndexCache.Load(settingsDirectory, missing);
        foreach (var archive in missing.Where(a => a.IsIndexed))
        {
            found[archive.Path] = new(archive.Path, archive.Size, archive.ModifiedUtc, archive.Kind, archive.Resources.ToArray());
            progress.Report(new($"Map dependency index loaded from database: {archive.Name} ({archive.Resources.Count} resources)"));
        }
        return found.Values.ToArray();
    }

    private void AddIndex(string key, Source value)
    {
        if (!index.TryGetValue(key, out var values)) index[key] = values = [];
        if (!values.Contains(value)) values.Add(value);
    }

    public IReadOnlyList<MapResourcePlan> Collect(IReadOnlyList<string> paths, CancellationToken cancellation,
        IProgress<WorkProgress>? updates = null)
    {
        var plans = new List<MapResourcePlan>();
        var maps = paths.Where(p => p.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        int map = 0;
        foreach (string bsp in maps)
        {
            cancellation.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(destination, bsp).Replace('\\', '/');
            updates?.Report(new("Finding map resources", relative, map++, maps.Length));
            string context = $"Map {map}/{maps.Length}";
            string gameRoot = Path.GetDirectoryName(Path.GetDirectoryName(bsp))!;
            if (!string.Equals(Path.GetFileName(Path.GetDirectoryName(bsp)), "maps", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(new($"Map skipped: {relative} — BSP is not inside a maps folder.", IsFailure: true));
                continue;
            }
            var plan = new MapResourcePlan(bsp, gameRoot, Path.GetFileNameWithoutExtension(bsp));
            plans.Add(plan);
            var queue = new Queue<(string Path, bool Required)>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            plan.Files["maps/" + Path.GetFileName(bsp)] = bsp;
            try
            {
                foreach (string dependency in ReadBsp(bsp)) queue.Enqueue((dependency, true));
                ReadExternalTextures(bsp, plan.ExternalTextures);
                foreach (string companion in new[] { $"maps/{plan.Name}.res", $"maps/{plan.Name}.txt", $"maps/{plan.Name}.nav",
                    $"maps/{plan.Name}.pwf", $"maps/{plan.Name}_detail.txt", $"overviews/{plan.Name}.txt",
                    $"overviews/{plan.Name}.bmp", $"overviews/{plan.Name}.tga" }) queue.Enqueue((companion, false));
                while (queue.Count > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (visited.Count > 10000) throw new InvalidDataException("Map dependency count exceeds the limit.");
                    var wave = new List<(string Path, Source? Source, string Target)>();
                    var targets = new Dictionary<TextureArchive, HashSet<int>>();
                    int pending = queue.Count;
                    while (queue.TryDequeue(out var item))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        updates?.Report(new($"{context} • Finding resources", item.Path, pending - queue.Count - 1, pending));
                        string path;
                        try { path = Normalize(item.Path); }
                        catch (InvalidDataException ex) { Fail(plan, ex.Message); continue; }
                        if (!visited.Add(path)) continue;
                        if (exclusions.Contains(path)) { plan.Excluded.Add(path); continue; }
                        string target = SafeFile(gameRoot, path);
                        if (File.Exists(target))
                        {
                            RecordPathDifference(plan, path, ActualRelativeCase(gameRoot, path));
                            wave.Add((path, null, target));
                            continue;
                        }
                        Source? source;
                        try { source = Resolve(path, relative.Split('/')[0]); }
                        catch (InvalidDataException ex) { Fail(plan, ex.Message); continue; }
                        if (source is null)
                        {
                            if (item.Required) Fail(plan, $"Missing map resource: {path}");
                            continue;
                        }
                        RecordPathDifference(plan, path, Normalize(source.FullPath));
                        string extracted = SafeFile(destination, source.FullPath);
                        if (!File.Exists(extracted))
                        {
                            if (!targets.TryGetValue(source.Archive, out var indices)) targets[source.Archive] = indices = [];
                            indices.Add(source.Resource.Index);
                        }
                        wave.Add((path, source, target));
                    }
                    if (targets.Count > 0)
                    {
                        var extraction = targets.Select(t => new ExtractionTarget(t.Key.Path, t.Key.Size, t.Key.ModifiedUtc,
                            t.Key.Resources.Count, t.Key.Kind, t.Value)).ToArray();
                        var extracted = ExtractionService.Run(extraction, destination, new ForwardProgress<ExtractionProgress>(p =>
                        {
                            updates?.Report(new($"{context} • Extracting resources", p.ResourcePath, p.FilesDone, p.FilesTotal));
                            if (p.Action is not null && p.Action != "Started")
                                progress.Report(new($"Map resource {p.Action}: {p.ResourcePath}", IsFailure:
                                    p.Action.StartsWith("Failed") || p.Action.StartsWith("Archive failed")));
                        }), cancellation);
                        createdFiles.UnionWith(extracted.ExtractedPaths.Select(Path.GetFullPath));
                    }
                    int scanned = 0;
                    foreach (var item in wave)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        updates?.Report(new($"{context} • Reading dependencies", item.Path, scanned++, wave.Count));
                        try
                        {
                            // Process the model at its original logical path so the JSON catalog can match it.
                            // Copy it into the map folder after conversion and texture restoration.
                            string workingPath = item.Source is null ? item.Target : SafeFile(destination, item.Source.FullPath);
                            if (!File.Exists(workingPath)) throw new FileNotFoundException("Resource was not extracted.");
                            CheckLinks(workingPath);
                            plan.Files[item.Path] = workingPath;
                            progress.Report(new($"Map {plan.Name}: {item.Path}"));
                            foreach (var dependency in ReadDependencies(workingPath, item.Path)) queue.Enqueue(dependency);
                        }
                        catch (Exception ex) when (Expected(ex)) { Fail(plan, $"{item.Path}: {ex.Message}"); }
                    }
                }
            }
            catch (Exception ex) when (Expected(ex)) { Fail(plan, ex.Message); }
        }
        return plans;
    }

    private Source? Resolve(string path, string game)
    {
        if (!index.TryGetValue(path, out var matches))
        {
            // Some BSP files reference ambience/shelter while the archive uses sound/shelter.
            const string ambience = "sound/ambience/";
            if (!path.StartsWith(ambience, StringComparison.OrdinalIgnoreCase) ||
                !index.TryGetValue("sound/" + path[ambience.Length..], out matches)) return null;
        }
        foreach (string prefix in new[] { game + "/", "cstrike/" })
        {
            var preferred = matches.Where(m => m.FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (preferred.Length == 1) return preferred[0];
            if (preferred.Length > 1) throw new InvalidDataException($"Ambiguous map resource: {path} ({prefix}).");
        }
        if (matches.Count == 1) return matches[0];
        throw new InvalidDataException($"Ambiguous map resource: {path}.");
    }

    private void RecordPathDifference(MapResourcePlan plan, string requested, string actual)
    {
        string? message = null;
        if (!string.Equals(requested, actual, StringComparison.Ordinal))
            message = string.Equals(requested, actual, StringComparison.OrdinalIgnoreCase)
                ? $"Filename case mismatch: requested '{requested}', available '{actual}'. Included using the requested path."
                : $"Resource path mismatch: requested '{requested}', available '{actual}'. Included using the requested path.";
        if (message is not null && !plan.ResourcePathErrors.Contains(message))
        {
            plan.ResourcePathErrors.Add(message);
            progress.Report(new($"Map {plan.Name}: {message}"));
        }
        string requestedName = Path.GetFileName(requested), actualName = Path.GetFileName(actual);
        if (!string.Equals(requested, actual, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(requestedName, actualName, StringComparison.Ordinal) &&
            string.Equals(requestedName, actualName, StringComparison.OrdinalIgnoreCase))
        {
            string caseMessage = $"Filename case mismatch: requested '{requestedName}', available '{actualName}'.";
            if (!plan.ResourcePathErrors.Contains(caseMessage)) plan.ResourcePathErrors.Add(caseMessage);
        }
    }

    private static string ActualRelativeCase(string root, string relative)
    {
        string current = root;
        var actual = new List<string>();
        foreach (string part in relative.Split('/'))
        {
            string? match = Directory.EnumerateFileSystemEntries(current).Select(Path.GetFileName)
                .FirstOrDefault(name => string.Equals(name, part, StringComparison.OrdinalIgnoreCase));
            actual.Add(match ?? part);
            current = Path.Combine(current, match ?? part);
        }
        return string.Join('/', actual);
    }

    public void Validate(MapResourcePlan plan, CancellationToken cancellation, IProgress<WorkProgress>? updates = null)
    {
        if (!options.CheckFiles && !options.CreatePack) return;
        var wadTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int checkedFiles = 0;
        foreach (var pair in plan.Files)
        {
            cancellation.ThrowIfCancellationRequested();
            updates?.Report(new("Checking map resources", pair.Key, checkedFiles++, plan.Files.Count));
            try
            {
                CheckLinks(pair.Value);
                using var file = File.OpenRead(pair.Value);
                if (file.Length == 0) throw new InvalidDataException("Empty resource file.");
                byte[] header = new byte[12];
                int read = file.Read(header);
                string ext = Path.GetExtension(pair.Key).ToLowerInvariant();
                if (ext == ".mdl" && (read < 8 || Encoding.ASCII.GetString(header, 0, 4) is not ("IDST" or "IDSQ") || I32(header, 4) != 10))
                    throw new InvalidDataException("Model is not in GoldSrc v10 format; conversion may have been declined or failed.");
                if (ext == ".mdl" && Encoding.ASCII.GetString(header, 0, 4) == "IDST" && file.Length >= 244)
                {
                    file.Position = 212;
                    file.ReadExactly(header.AsSpan(0, 4));
                    if (I32(header, 0) > 4) throw new InvalidDataException("Model exceeds the CS 1.6 limit of 4 attachments.");
                }
                if (ext == ".spr" && (read < 8 || Encoding.ASCII.GetString(header, 0, 4) != "IDSP" || I32(header, 4) != 2))
                    throw new InvalidDataException("Sprite is not in GoldSrc v2 format; conversion may have been declined or failed.");
                if (ext == ".wad")
                {
                    if (read < 12 || Encoding.ASCII.GetString(header, 0, 4) is not ("WAD2" or "WAD3"))
                        throw new InvalidDataException("Invalid WAD header.");
                    Range(file.Length, I32(header, 8), (long)I32(header, 4) * 32);
                    int entries = I32(header, 4);
                    if (entries > 1000000) throw new InvalidDataException("WAD entry count exceeds the limit.");
                    file.Position = I32(header, 8);
                    byte[] entry = new byte[32];
                    for (int i = 0; i < entries; i++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        file.ReadExactly(entry);
                        Range(file.Length, I32(entry, 0), I32(entry, 4));
                        wadTextures.Add(CString(entry, 16, 16));
                    }
                }
                if (ext == ".wav" && (read < 12 || Encoding.ASCII.GetString(header, 0, 4) != "RIFF" || Encoding.ASCII.GetString(header, 8, 4) != "WAVE"))
                    throw new InvalidDataException("Invalid WAV header.");
            }
            catch (Exception ex) when (Expected(ex)) { Fail(plan, $"{pair.Key}: {ex.Message}"); }
        }
        if (!plan.Excluded.Any(p => p.EndsWith(".wad", StringComparison.OrdinalIgnoreCase)))
            foreach (string texture in plan.ExternalTextures)
                if (!wadTextures.Contains(texture)) Fail(plan, $"External BSP texture not found in collected WAD files: {texture}");
    }

    public void Finish(MapResourcePlan plan, bool buildPack, CancellationToken cancellation, IProgress<WorkProgress>? updates = null)
    {
        cancellation.ThrowIfCancellationRequested();
        int prepared = 0;
        foreach (var pair in plan.Files)
        {
            cancellation.ThrowIfCancellationRequested();
            updates?.Report(new("Preparing map resources", pair.Key, prepared++, plan.Files.Count));
            string target = SafeFile(plan.GameRoot, pair.Key);
            plan.CleanupFiles[Path.GetFullPath(pair.Value)] = pair.Key;
            plan.CleanupFiles[target] = pair.Key;
            if (File.Exists(pair.Value) && CopyNew(pair.Value, target, cancellation)) createdFiles.Add(target);
        }
        string[] listed = plan.Files.Keys.Where(p => !p.EndsWith(".res", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        if (options.ShowResourceList)
            progress.Report(new($"Map resource list: {plan.Name}\n" + string.Join("\n", listed)));
        if (options.GenerateRes)
        {
            string path = SafeFile(plan.GameRoot, $"maps/{plan.Name}.res");
            if (!File.Exists(path))
            {
                WriteNew(path, string.Join("\r\n", listed) + "\r\n", cancellation);
                createdFiles.Add(path);
            }
            else progress.Report(new($"RES preserved (already exists): {path}"));
            plan.Files[$"maps/{plan.Name}.res"] = path;
            plan.CleanupFiles[path] = $"maps/{plan.Name}.res";
        }
        if (!buildPack) return;
        string folder = Normalize(options.PackDirectory);
        if (folder.Contains('/') || new[] { "maps", "models", "sprites", "sound", "gfx" }.Contains(folder, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Map pack folder must be a separate folder name.");
        string output = SafeFile(plan.GameRoot, folder + "/" + plan.Name);
        if (Directory.Exists(output) || File.Exists(output))
        {
            progress.Report(new($"Map pack skipped (already exists): {output}"));
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        CheckLinks(Path.GetDirectoryName(output)!);
        string temporary = output + ".csopak-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temporary);
        try
        {
            int packed = 0;
            foreach (var file in plan.Files)
            {
                cancellation.ThrowIfCancellationRequested();
                updates?.Report(new("Building map pack", file.Key, packed++, plan.Files.Count));
                if (File.Exists(file.Value)) CopyNew(file.Value, SafeFile(temporary, file.Key), cancellation);
            }
            // Preserve the user's existing RES file and generate a fresh list for the new pack.
            if (options.GenerateRes)
                File.WriteAllText(SafeFile(temporary, $"maps/{plan.Name}.res"), string.Join("\r\n", listed) + "\r\n", new UTF8Encoding(false));
            string report = "# " + plan.Name + "\n\n" +
                (plan.Errors.Count == 0 ? "Resources collected. In-game compatibility has not been verified.\n" : "Incomplete pack or compatibility issues:\n" + string.Join("\n", plan.Errors.Select(e => "- " + e)) + "\n") +
                "\nCopy the contents of this folder into cstrike. After successful packaging, duplicate resources created by the current task are removed from the regular extraction folders. Pre-existing and unrelated files are preserved.\n" +
                (plan.ResourcePathErrors.Count > 0 ? "\n## Resource filename and path errors\n\n" + string.Join("\n", plan.ResourcePathErrors.Select(e => "- " + e)) + "\n" : "") +
                "\n## Resource tree\n\n```\n" + ResourceTree(plan.Name,
                    Directory.EnumerateFiles(temporary, "*", SearchOption.AllDirectories)
                        .Select(path => Path.GetRelativePath(temporary, path)).Append("RESOURCES.md")) + "```\n" +
                (plan.Excluded.Count > 0 ? "\n## Excluded by settings\n\n" + string.Join("\n", plan.Excluded.Select(e => "- " + e)) : "");
            File.WriteAllText(Path.Combine(temporary, "RESOURCES.md"), report, new UTF8Encoding(false));
            cancellation.ThrowIfCancellationRequested();
            Directory.Move(temporary, output);
            completedPacks[plan] = output;
            progress.Report(new($"Map pack created: {output}"));
        }
        finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
    }

    /// <summary>Remove only duplicates created by the app after all packs finish. Maps without a completed pack may still need shared resources.</summary>
    public void CleanupPackedFiles(IReadOnlyList<MapResourcePlan> plans, CancellationToken cancellation,
        IProgress<WorkProgress>? updates = null)
    {
        var protectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var plan in plans.Where(p => !completedPacks.ContainsKey(p)))
        {
            protectedFiles.UnionWith(plan.CleanupFiles.Keys);
            foreach (var pair in plan.Files)
            {
                protectedFiles.Add(Path.GetFullPath(pair.Value));
                protectedFiles.Add(SafeFile(plan.GameRoot, pair.Key));
            }
        }
        var copies = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pack in completedPacks)
            foreach (var pair in pack.Key.CleanupFiles)
                {
                    string source = pair.Key;
                    if (!createdFiles.Contains(source) || protectedFiles.Contains(source)) continue;
                    if (!copies.TryGetValue(source, out var matches)) copies[source] = matches = [];
                    matches.Add(SafeFile(pack.Value, pair.Value));
                }
        var emptiedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int processed = 0;
        foreach (var pair in copies)
        {
            cancellation.ThrowIfCancellationRequested();
            updates?.Report(new("Cleaning up map resources", pair.Key, processed++, copies.Count));
            try
            {
                CheckLinks(pair.Key);
                if (!File.Exists(pair.Key)) continue;
                bool matches = false;
                foreach (string packed in pair.Value)
                {
                    if (SameContent(pair.Key, packed, cancellation)) { matches = true; break; }
                }
                if (!matches)
                {
                    progress.Report(new($"Map resource preserved (pack copy differs or is missing): {pair.Key}", IsFailure: true));
                    continue;
                }
                File.Delete(pair.Key);
                emptiedDirectories.Add(Path.GetDirectoryName(pair.Key)!);
                progress.Report(new($"Removed packed map resource duplicate: {pair.Key}"));
            }
            catch (Exception ex) when (Expected(ex))
            { progress.Report(new($"Map resource cleanup failed: {pair.Key} — {ex.Message}", IsFailure: true)); }
        }
        foreach (string directory in emptiedDirectories.OrderByDescending(path => path.Length))
        {
            string? current = directory;
            while (current is not null && Root(current).StartsWith(destination, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(Root(current), destination, StringComparison.OrdinalIgnoreCase))
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    CheckLinks(current);
                    if (!Directory.Exists(current)) { current = Path.GetDirectoryName(current); continue; }
                    if (Directory.EnumerateFileSystemEntries(current).Any()) break;
                    Directory.Delete(current, false);
                    progress.Report(new($"Removed empty map resource folder: {current}"));
                }
                catch (Exception ex) when (Expected(ex))
                {
                    progress.Report(new($"Map folder cleanup failed: {current} — {ex.Message}", IsFailure: true));
                    break;
                }
                current = Path.GetDirectoryName(current);
            }
        }
    }

    private static bool SameContent(string source, string packed, CancellationToken cancellation)
    {
        CheckLinks(packed);
        if (!File.Exists(packed)) return false;
        using var input = File.OpenRead(source);
        using var copy = File.OpenRead(packed);
        if (input.Length != copy.Length) return false;
        byte[] left = new byte[65536], right = new byte[65536];
        while (input.Position < input.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            int count = (int)Math.Min(left.Length, input.Length - input.Position);
            input.ReadExactly(left.AsSpan(0, count));
            copy.ReadExactly(right.AsSpan(0, count));
            if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
        }
        return true;
    }

    private sealed class ResourceTreeNode
    {
        public Dictionary<string, ResourceTreeNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static string ResourceTree(string name, IEnumerable<string> paths)
    {
        var root = new ResourceTreeNode();
        foreach (string path in paths)
        {
            var current = root;
            foreach (string part in path.Replace('\\', '/').Split('/'))
            {
                if (!current.Children.TryGetValue(part, out var next)) current.Children[part] = next = new();
                current = next;
            }
        }
        var result = new StringBuilder().Append(name).Append("/\n");
        void AppendChildren(ResourceTreeNode node, string prefix)
        {
            var children = node.Children.OrderByDescending(child => child.Value.Children.Count > 0)
                .ThenBy(child => child.Key, StringComparer.OrdinalIgnoreCase).ToArray();
            for (int i = 0; i < children.Length; i++)
            {
                bool last = i == children.Length - 1;
                bool directory = children[i].Value.Children.Count > 0;
                result.Append(prefix).Append(last ? "└── " : "├── ").Append(children[i].Key).Append(directory ? "/\n" : "\n");
                if (directory) AppendChildren(children[i].Value, prefix + (last ? "    " : "│   "));
            }
        }
        AppendChildren(root, "");
        return result.ToString();
    }

    private static IEnumerable<string> ReadBsp(string path)
    {
        byte[] data = ReadBounded(path);
        if (data.Length < 124 || I32(data, 0) != 30) throw new InvalidDataException("Unsupported BSP format (GoldSrc BSP v30 required).");
        for (int i = 0; i < 15; i++) Range(data.Length, I32(data, 4 + i * 8), I32(data, 8 + i * 8));
        string entities = Encoding.Latin1.GetString(data, I32(data, 4), I32(data, 8)).TrimEnd('\0');
        var tokens = Tokens.Matches(entities).Cast<Match>().Where(m => !m.Value.StartsWith("//")).ToArray();
        int pos = 0;
        while (pos < tokens.Length)
        {
            if (tokens[pos++].Value != "{") throw new InvalidDataException("Invalid BSP entity block.");
            while (pos < tokens.Length && tokens[pos].Value != "}")
            {
                if (pos + 1 >= tokens.Length || !tokens[pos].Groups[1].Success || !tokens[pos + 1].Groups[1].Success)
                    throw new InvalidDataException("Invalid BSP entity key/value.");
                string key = tokens[pos++].Groups[1].Value;
                string value = tokens[pos++].Groups[1].Value.Replace('\\', '/');
                if (key.Equals("wad", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string wad in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        yield return wad[(wad.LastIndexOf('/') + 1)..];
                }
                else if (key.Equals("skyname", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
                {
                    foreach (string side in new[] { "bk", "dn", "ft", "lf", "rt", "up" }) yield return "gfx/env/" + value + side + ".tga";
                }
                else if (value.Length > 0 && !value.StartsWith('*'))
                {
                    // Allow spaces in whole values. For embedded paths, accept only explicit references.
                    if (new[] { ".mdl", ".spr", ".wav", ".mp3", ".tga", ".bmp", ".dds" }.Contains(Path.GetExtension(value), StringComparer.OrdinalIgnoreCase))
                        yield return SoundPath(value);
                    else foreach (Match match in Resource.Matches(value)) yield return SoundPath(match.Groups[1].Value);
                }
            }
            if (pos >= tokens.Length) throw new InvalidDataException("Unterminated BSP entity block.");
            pos++;
        }
    }

    private static void ReadExternalTextures(string path, HashSet<string> names)
    {
        byte[] data = ReadBounded(path);
        int offset = I32(data, 20), length = I32(data, 24);
        if (length == 0) return;
        if (length < 4) throw new InvalidDataException("Invalid BSP texture lump.");
        int count = I32(data, offset);
        if (count < 0 || 4L + count * 4L > length) throw new InvalidDataException("Invalid BSP texture directory.");
        for (int i = 0; i < count; i++)
        {
            int entry = I32(data, offset + 4 + i * 4);
            if (entry == -1) continue;
            Range(length, entry, 40);
            if (I32(data, offset + entry + 24) == 0) names.Add(CString(data, offset + entry, 16));
        }
    }

    private static IEnumerable<(string Path, bool Required)> ReadDependencies(string file, string relative)
    {
        string ext = Path.GetExtension(relative).ToLowerInvariant();
        if (ext == ".res")
        {
            foreach (string line in Encoding.UTF8.GetString(ReadBounded(file, 4 * 1024 * 1024)).Split('\n'))
            {
                string value = line.Trim();
                if (value.Length == 0 || value.StartsWith("//") || value.StartsWith('#')) continue;
                value = value.Split("//", 2)[0].Trim().Trim('"');
                if (!value.EndsWith(".res", StringComparison.OrdinalIgnoreCase)) yield return (value, true);
            }
        }
        else if (relative.EndsWith("_detail.txt", StringComparison.OrdinalIgnoreCase))
        {
            string text = Encoding.Latin1.GetString(ReadBounded(file, 4 * 1024 * 1024));
            foreach (string line in text.Split('\n'))
            {
                string[] fields = line.Split("//", 2)[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length >= 2)
                {
                    string texture = fields[1].Trim('"').Replace('\\', '/');
                    if (texture.StartsWith("gfx/", StringComparison.OrdinalIgnoreCase)) texture = texture[4..];
                    while (texture.StartsWith("detail/", StringComparison.OrdinalIgnoreCase)) texture = texture[7..];
                    yield return ("gfx/detail/" + texture + (Path.HasExtension(texture) ? "" : ".tga"), true);
                }
            }
        }
        else if (relative.StartsWith("overviews/", StringComparison.OrdinalIgnoreCase) && ext == ".txt")
        {
            foreach (Match match in Resource.Matches(Encoding.Latin1.GetString(ReadBounded(file, 4 * 1024 * 1024)).Replace('"', ' ')))
                yield return (match.Groups[1].Value, true);
        }
        else if (ext == ".mdl")
        {
            byte[] data = ReadBounded(file);
            // In v20/v21, geometry and texture buffers are encrypted but dependency tables remain readable.
            if (data.Length < 244 || Encoding.ASCII.GetString(data, 0, 4) != "IDST" || I32(data, 4) is not (10 or 20 or 21)) yield break;
            if (I32(data, 180) == 0) yield return (relative[..^4] + "T.mdl", true);
            int groups = I32(data, 172), groupOffset = I32(data, 176);
            Range(data.Length, groupOffset, (long)groups * 104);
            for (int i = 1; i < groups; i++)
            {
                string name = CString(data, groupOffset + i * 104 + 32, 64).Replace('\\', '/');
                if (!name.Contains('/')) name = relative[..(relative.LastIndexOf('/') + 1)] + name;
                yield return (name, true);
            }
            int sequences = I32(data, 164), offset = I32(data, 168);
            Range(data.Length, offset, (long)sequences * 176);
            for (int i = 0; i < sequences; i++)
            {
                int events = I32(data, offset + i * 176 + 48), eventOffset = I32(data, offset + i * 176 + 52);
                Range(data.Length, eventOffset, (long)events * 76);
                for (int j = 0; j < events; j++)
                {
                    int code = I32(data, eventOffset + j * 76 + 4);
                    if (code is 1004 or 1008 or 5004)
                    {
                        string sound = CString(data, eventOffset + j * 76 + 12, 64);
                        if (sound.Length > 0) yield return (SoundPath(sound), true);
                    }
                }
            }
        }
    }

    private static string SoundPath(string path)
    {
        path = path.Replace('\\', '/');
        if ((path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) &&
            !path.StartsWith("sound/", StringComparison.OrdinalIgnoreCase)) return "sound/" + path.TrimStart('*', '+', '#', '@', '>', '<', '^', ')');
        return path;
    }

    private static string Normalize(string path)
    {
        string value = ModelTextureCatalog.NormalizePath(path);
        int slash = value.IndexOf('/');
        if (slash > 0 && IsGameFolder(value[..slash]))
        {
            value = value[(slash + 1)..];
            if (value.StartsWith("common/", StringComparison.OrdinalIgnoreCase)) value = value[7..];
        }
        return value;
    }

    private static bool IsGameFolder(string folder) => folder.EndsWith("strike", StringComparison.OrdinalIgnoreCase) || folder.Equals("valve", StringComparison.OrdinalIgnoreCase);
    private static string Root(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    private static string SafeFile(string root, string path)
    {
        string result = ExtractionService.SafeOutputPath(Root(root), path);
        CheckLinks(result);
        return result;
    }
    private static void CheckLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Resource path contains a symbolic link or junction.");
    }
    private static bool CopyNew(string source, string target, CancellationToken cancellation)
    {
        CheckLinks(source);
        CheckLinks(target);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase) || File.Exists(target)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temporary = target + ".csopak-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                byte[] buffer = new byte[65536];
                int count;
                while ((count = input.Read(buffer)) > 0) { cancellation.ThrowIfCancellationRequested(); output.Write(buffer, 0, count); }
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, target);
            return true;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static void WriteNew(string path, string content, CancellationToken cancellation)
    {
        CheckLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".csopak-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static byte[] ReadBounded(string path, int maximum = 256 * 1024 * 1024)
    {
        CheckLinks(path);
        using var file = File.OpenRead(path);
        if (file.Length > maximum) throw new InvalidDataException("Map resource exceeds the analysis size limit.");
        byte[] data = new byte[(int)file.Length];
        file.ReadExactly(data);
        return data;
    }
    private void Fail(MapResourcePlan plan, string message)
    {
        if (plan.Errors.Contains(message)) return;
        plan.Errors.Add(message);
        progress.Report(new($"Map {plan.Name}: {message}", IsFailure: true));
    }
    private static int I32(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
    private static void Range(long length, int offset, long size)
    {
        if (offset < 0 || size < 0 || offset > length || size > length - offset) throw new InvalidDataException("Invalid resource table range.");
    }
    private static string CString(byte[] data, int offset, int length) => Encoding.Latin1.GetString(data, offset, length).Split('\0')[0];
    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or
        InvalidDataException or NotSupportedException or OverflowException or RegexMatchTimeoutException;
}
