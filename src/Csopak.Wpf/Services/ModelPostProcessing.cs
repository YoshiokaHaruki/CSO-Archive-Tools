using System.IO;
using Csopak.Wpf.Models;

namespace Csopak.Wpf.Services;

public sealed record TextureArchive(string Path, long Size, DateTime ModifiedUtc, ArchiveKind Kind, IReadOnlyList<ResourceInfo> Resources);
public sealed record ModelProcessingItem(string Path, string ResourcePath, IReadOnlyList<ModelTextureMapping> Mappings,
    bool AssignAdditive, bool SplitModels = false)
{
    public bool RestoreTextures => Mappings.Count > 0;
    public string Display => $"{ResourcePath} [{string.Join(", ", Actions)}]";
    private IEnumerable<string> Actions => new[] { RestoreTextures ? "Restore textures" : null, AssignAdditive ? "Additive flag" : null,
        SplitModels ? "Split models" : null }
        .OfType<string>();
}
public sealed record ModelProcessingProgress(string Message, int Done = 0, int Total = 0, bool IsFailure = false);
public sealed record WorkProgress(string Stage, string Path, int Done, int Total);
public sealed record ModelProcessingSummary(int Changed, int Skipped, int Failed, int RestoredTextures, int FlagsAssigned, int SplitModels = 0);

public sealed class ModelPostProcessing
{
    private readonly string destination;
    private readonly Dictionary<string, List<(TextureArchive Archive, ResourceInfo Resource)>> resources = new(StringComparer.OrdinalIgnoreCase);
    public string? TemporaryDirectory { get; private set; }

    public ModelPostProcessing(string destination, IReadOnlyList<TextureArchive> archives)
    {
        this.destination = System.IO.Path.GetFullPath(destination).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        foreach (var archive in archives)
            foreach (var resource in archive.Resources)
            {
                string path;
                try { path = ModelTextureCatalog.NormalizePath(resource.Path); }
                catch (InvalidDataException) { continue; }
                if (!resources.TryGetValue(path, out var matches)) resources[path] = matches = [];
                matches.Add((archive, resource));
            }
    }

    public static IReadOnlyList<ModelProcessingItem> Plan(IEnumerable<string> paths, string destination,
        ModelTextureCatalog? catalog, bool additive, IProgress<ModelProcessingProgress> progress, CancellationToken cancellation,
        bool split = false, IProgress<WorkProgress>? updates = null)
    {
        var result = new List<ModelProcessingItem>();
        var models = paths.Where(p => Path.GetExtension(p).Equals(".mdl", StringComparison.OrdinalIgnoreCase)).ToArray();
        int index = 0;
        foreach (string path in models)
        {
            cancellation.ThrowIfCancellationRequested();
            string relative = ModelTextureCatalog.NormalizePath(System.IO.Path.GetRelativePath(destination, path));
            updates?.Report(new("Planning model post-processing", relative, index++, models.Length));
            try
            {
                if (CsoModelDecryptor.IsEncryptedModel(path) || CsoModel2026Converter.IsSupported(path)) continue;
                bool needsSplit = split && GoldSrcModelSplitter.NeedsSplit(path);
                var textures = catalog is not null || additive ? GoldSrcTextureProcessor.Inspect(path) : Array.Empty<ModelTextureInfo>();
                var mappings = new List<ModelTextureMapping>();
                if (catalog is not null)
                {
                    catalog.TryGetModel(relative, out var catalogMappings);
                    foreach (var texture in textures.Where(t => t.IsPlaceholder))
                    {
                        var mapping = catalogMappings?.SingleOrDefault(m => m.Placeholder.Equals(texture.Name, StringComparison.OrdinalIgnoreCase));
                        // A new model may reuse a known hand texture. Respect explicit null entries.
                        if (mapping is null && texture.Name.StartsWith('#') && catalog.UniqueSource(texture.Name) is { } source)
                        {
                            mapping = new(texture.Name, source);
                            progress.Report(new($"Matched placeholder by name: {relative} / {texture.Name} <- {source}"));
                        }
                        if (mapping?.ResourcePath is not null) mappings.Add(mapping);
                        else progress.Report(new($"Skipped placeholder: {relative} / {texture.Name} — {(mapping is null ? "no JSON mapping" : "JSON source is null")}."));
                    }
                }
                bool flags = additive && textures.Any(t => t.NeedsAdditive);
                if (mappings.Count > 0 || flags || needsSplit) result.Add(new(path, relative, mappings, flags, needsSplit));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException or ArgumentException)
            {
                progress.Report(new($"{(split ? "Model planning failed" : "Skipped model")}: {relative} — {ex.Message}", IsFailure: split));
            }
        }
        return result;
    }

    private string? ResolveTexture(ModelProcessingItem item, ModelTextureMapping mapping,
        ILookup<string, string> byName, IProgress<ModelProcessingProgress> progress)
    {
        string source = mapping.ResourcePath!;
        bool allowDds = item.ResourcePath.StartsWith("lstrike/", StringComparison.OrdinalIgnoreCase);
        if (!allowDds && DdsTextureConverter.IsDds(source))
            source = Path.ChangeExtension(source, ".bmp");
        string name = mapping.Placeholder;
        if (ModelTextureCatalog.MatchesFileName(source, name)) name = Path.GetFileName(source);
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !(name.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) || DdsTextureConverter.IsDds(name)))
            return source;

        // Archive priority may have selected a different BMP variant in older catalogs.
        // First check the same directory for the full name including its dimensions.
        string directory = source[..(source.LastIndexOf('/') + 1)];
        string other = Path.ChangeExtension(name, DdsTextureConverter.IsDds(name) ? ".bmp" : ".dds");
        bool ambiguous = false;
        foreach (string file in new[] { name, other })
        {
            if (!allowDds && DdsTextureConverter.IsDds(file)) continue;
            string preferred = directory + file;
            string beside = Path.Combine(Path.GetDirectoryName(item.Path)!, "texture", file);
            if (File.Exists(beside) || File.Exists(ExtractionService.SafeOutputPath(destination, preferred)) ||
                resources.ContainsKey(preferred))
                return preferred;
            var candidates = byName[file].Take(2).ToArray();
            if (candidates.Length == 1) return candidates[0];
            if (candidates.Length > 1) { ambiguous = true; break; }
        }
        progress.Report(new($"Texture unavailable: {item.ResourcePath} / {name} — " +
            (ambiguous ? "ambiguous filename" : "exact filename not found") + $" (JSON: {source})."));
        return null;
    }

    public ModelProcessingSummary Run(IReadOnlyList<ModelProcessingItem> plan, bool restore,
        IProgress<ModelProcessingProgress> progress, CancellationToken cancellation, IProgress<WorkProgress>? updates = null)
    {
        var local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var selected = new Dictionary<TextureArchive, HashSet<int>>();
        var sources = new Dictionary<(string Model, string Placeholder), string>();
        if (restore)
        {
            int resolved = 0, required = plan.Sum(item => item.Mappings.Count);
            var byName = resources.Keys.Where(path => path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) ||
                    DdsTextureConverter.IsDds(path))
                .ToLookup(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
            foreach (var item in plan)
            foreach (var mapping in item.Mappings)
            {
                cancellation.ThrowIfCancellationRequested();
                updates?.Report(new("Finding model textures", mapping.Placeholder, resolved++, required));
                if (mapping.ResourcePath is null) continue;
                string? path = ResolveTexture(item, mapping, byName, progress);
                if (path is null) continue;
                if (!path.Equals(mapping.ResourcePath, StringComparison.OrdinalIgnoreCase))
                    progress.Report(new($"Texture fallback: {item.ResourcePath} / {mapping.Placeholder}: {mapping.ResourcePath} -> {path}"));

                var key = (item.Path, mapping.Placeholder);
                string beside = Path.Combine(Path.GetDirectoryName(item.Path)!, "texture", Path.GetFileName(path));
                string existing = File.Exists(beside) ? beside : ExtractionService.SafeOutputPath(destination, path);
                if (File.Exists(existing))
                {
                    EnsureNoLinks(existing);
                    sources[key] = ModelTextureCatalog.NormalizePath(Path.GetRelativePath(destination, existing));
                    if (local.TryAdd(sources[key], existing)) progress.Report(new($"Using extracted texture: {sources[key]}"));
                    continue;
                }
                if (!resources.TryGetValue(path, out var matches) || matches.Count != 1)
                {
                    progress.Report(new($"Texture unavailable: {path} — {(matches is null ? "resource not found in indexed archives" : "ambiguous resource path")}."));
                    continue;
                }
                var match = matches[0];
                sources[key] = path;
                if (!selected.TryGetValue(match.Archive, out var indices)) selected[match.Archive] = indices = [];
                indices.Add(match.Resource.Index);
            }
        }
        if (selected.Count > 0)
        {
            TemporaryDirectory = System.IO.Path.Combine(destination, ".csopak-textures-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(TemporaryDirectory);
            var targets = selected.Select(pair => new ExtractionTarget(pair.Key.Path, pair.Key.Size, pair.Key.ModifiedUtc,
                pair.Key.Resources.Count, pair.Key.Kind, pair.Value)).ToArray();
            var extractionProgress = new ForwardProgress<ExtractionProgress>(p =>
            {
                updates?.Report(new("Extracting model textures", p.ResourcePath, p.FilesDone, p.FilesTotal));
                if (p.Action is not null && p.Action != "Started")
                    progress.Report(new($"Texture {p.Action}: {p.ResourcePath} ({p.ArchiveName})",
                        IsFailure: p.Action.StartsWith("Failed", StringComparison.Ordinal) || p.Action.StartsWith("Archive failed", StringComparison.Ordinal)));
            });
            var extracted = ExtractionService.Run(targets, TemporaryDirectory, extractionProgress, cancellation);
            foreach (string path in extracted.ExtractedPaths)
                local[ModelTextureCatalog.NormalizePath(System.IO.Path.GetRelativePath(TemporaryDirectory, path))] = path;
        }
        int changed = 0, skipped = 0, failed = 0, replaced = 0, flags = 0, splitModels = 0, done = 0;
        foreach (var item in plan)
        {
            cancellation.ThrowIfCancellationRequested();
            updates?.Report(new("Processing models", item.ResourcePath, done, plan.Count));
            try
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bool unavailable = false;
                if (restore)
                    foreach (var mapping in item.Mappings)
                    {
                        if (sources.TryGetValue((item.Path, mapping.Placeholder), out var source) &&
                            local.TryGetValue(source, out var path))
                        {
                            map[mapping.Placeholder] = path;
                            progress.Report(new($"Model texture: {item.ResourcePath} / {mapping.Placeholder} <- {source}"));
                        }
                        else
                        {
                            progress.Report(new($"Skipped texture: {item.ResourcePath} / {mapping.Placeholder} — {(mapping.ResourcePath is null ? "JSON source is null" : "required resource is unavailable")}."));
                            if (mapping.ResourcePath is not null) unavailable = true;
                        }
                    }
                if (unavailable)
                {
                    skipped++;
                    progress.Report(new($"Skipped model: {item.ResourcePath} — required textures are missing; original preserved.", ++done, plan.Count));
                    continue;
                }
                if (map.Count == 0 && !item.AssignAdditive && !item.SplitModels)
                {
                    skipped++;
                    progress.Report(new($"Skipped model: {item.ResourcePath} — no applicable operations.", ++done, plan.Count));
                    continue;
                }
                progress.Report(new($"Processing model: {item.ResourcePath}"));
                EnsureNoLinks(item.Path);
                string working = item.Path + ".processing-" + Guid.NewGuid().ToString("N") + ".tmp";
                ModelTextureProcessResult result;
                ModelSplitResult splitResult = new(false, 0, 0);
                try
                {
                    // Run all stages on a working copy and replace the extracted original only once.
                    File.Copy(item.Path, working, overwrite: false);
                    if (item.SplitModels)
                    {
                        progress.Report(new($"Splitting model: {item.ResourcePath}"));
                        splitResult = GoldSrcModelSplitter.SplitFile(working, cancellation);
                    }
                    result = map.Count > 0 || item.AssignAdditive
                        ? GoldSrcTextureProcessor.Process(working, map, item.AssignAdditive, cancellation)
                        : new ModelTextureProcessResult(0, 0, 0, false);
                    cancellation.ThrowIfCancellationRequested();
                    if (result.Changed || splitResult.Changed) File.Move(working, item.Path, overwrite: true);
                }
                finally { if (File.Exists(working)) File.Delete(working); }
                replaced += result.Replaced;
                flags += result.FlagsAssigned;
                splitModels += splitResult.SplitModels;
                if (result.Changed || splitResult.Changed) changed++; else skipped++;
                if (splitResult.Changed) progress.Report(new($"Split models: {item.ResourcePath} — {splitResult.SplitModels} submodel(s), {splitResult.Parts} part(s); vertex and normal limits validated."));
                if (result.Replaced > 0) progress.Report(new($"Restored textures: {item.ResourcePath} — {result.Replaced}; size prefixes removed."));
                if (result.FlagsAssigned > 0) progress.Report(new($"Assigned additive flags: {item.ResourcePath} — {result.FlagsAssigned}."));
                progress.Report(new($"Model complete: {item.ResourcePath}" , ++done, plan.Count));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException or ArgumentException)
            {
                failed++;
                progress.Report(new($"Model failed: {item.ResourcePath} — {ex.Message}; original preserved.", ++done, plan.Count, IsFailure: true));
            }
        }
        return new(changed, skipped, failed, replaced, flags, splitModels);
    }

    public void DeleteTemporaryTextures()
    {
        if (TemporaryDirectory is null || !Directory.Exists(TemporaryDirectory)) return;
        string path = System.IO.Path.GetFullPath(TemporaryDirectory);
        if (!path.StartsWith(destination, StringComparison.OrdinalIgnoreCase) ||
            !System.IO.Path.GetFileName(path).StartsWith(".csopak-textures-", StringComparison.Ordinal))
            throw new IOException("Unsafe temporary texture directory.");
        EnsureNoLinks(path);
        foreach (string entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories)) EnsureNoLinks(entry);
        Directory.Delete(path, true);
    }

    private static void EnsureNoLinks(string path)
    {
        for (string? current = System.IO.Path.GetFullPath(path); current is not null; current = System.IO.Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Symbolic links and junctions are not supported for texture processing: {current}");
    }

    private sealed class ForwardProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
