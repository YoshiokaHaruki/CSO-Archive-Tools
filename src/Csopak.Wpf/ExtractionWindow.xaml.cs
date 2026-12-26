using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Csopak.Wpf.Services;

namespace Csopak.Wpf;

public partial class ExtractionWindow : Window
{
    private readonly IReadOnlyList<ExtractionTarget> targets;
    private readonly string destination;
    private readonly string settingsDirectory;
    private readonly IReadOnlyList<TextureArchive> textureArchives;
    private readonly ModelProcessingSettings processingOptions;
    private readonly MapProcessingSettings mapOptions;
    private readonly SkyboxResizeSettings skyboxOptions;
    private readonly CancellationTokenSource cancellation = new();
    private bool completed;
    private long lastExtractionSequence;
    private long lastModelSequence;
    private int lastModel2026FileIndex;
    private int lastSpriteFileIndex;
    private int lastSpritePass;
    private int lastSpriteDone;
    private string? lastLoggedSpriteStage;
    private readonly StringBuilder operationLog = new();
    private readonly StringBuilder conversionList = new();
    private readonly StringBuilder failures = new();
    private int failureCount;
    private int stageId;

    public ExtractionWindow(IReadOnlyList<ExtractionTarget> targets, string destination,
        IReadOnlyList<TextureArchive>? textureArchives = null, string? settingsDirectory = null)
    {
        this.targets = targets;
        this.destination = destination;
        this.settingsDirectory = settingsDirectory ?? AppContext.BaseDirectory;
        this.textureArchives = textureArchives ?? [];
        processingOptions = AppSettings.LoadModelProcessing(this.settingsDirectory);
        mapOptions = AppSettings.LoadMapProcessing(this.settingsDirectory);
        skyboxOptions = AppSettings.LoadSkyboxResize(this.settingsDirectory);
        InitializeComponent();
        SourceInitialized += (_, _) => WindowTitleBarTheme.Apply(this, ThemeService.CurrentDark);
        Loaded += StartExtraction;
        Closing += OnClosing;
    }

    private void BeginStage(string title, int total = 0)
    {
        stageId++;
        OverallProgress.Value = 0;
        OverallProgress.IsIndeterminate = total == 0;
        ArchiveStatus.Text = title;
        ResourceStatus.Text = "";
        ResourceStatus.ToolTip = null;
        CountStatus.Text = "";
        if (total > 0) ShowProgress(title, 0, total);
    }

    private void ShowProgress(string title, int done, int total, int? current = null, double fraction = 0)
    {
        if (total <= 0 || cancellation.IsCancellationRequested || completed) return;
        OverallProgress.IsIndeterminate = false;
        OverallProgress.Value = Math.Clamp(100.0 * (done + fraction) / total, 0, 100);
        ArchiveStatus.Text = $"{title} • {current ?? done}/{total}";
        CountStatus.Text = $"Completed: {done}  •  Remaining: {total - done}";
    }

    private void EndStage(string title)
    {
        stageId++;
        OverallProgress.IsIndeterminate = false;
        cancellation.Token.ThrowIfCancellationRequested();
        OverallProgress.Value = 100;
        ArchiveStatus.Text = title;
        CountStatus.Text = "";
        ResourceStatus.Text = destination;
        ResourceStatus.ToolTip = null;
    }

    private IProgress<T> StageProgress<T>(Action<T> update)
    {
        // Отложенное сообщение предыдущего прохода не должно перезаписать новый этап.
        int id = stageId;
        return new Progress<T>(value =>
        {
            if (id == stageId && !completed) update(value);
        });
    }

    private IProgress<WorkProgress> WorkUpdates(string? context = null)
    {
        string? active = null;
        int lastDone = -1;
        return StageProgress<WorkProgress>(value =>
        {
            if (active != value.Stage)
            {
                active = value.Stage;
                lastDone = -1;
            }
            if (value.Total <= 0 || value.Done < lastDone || cancellation.IsCancellationRequested) return;
            lastDone = value.Done;
            ShowProgress(value.Stage, value.Done, value.Total, Math.Min(value.Done + 1, value.Total));
            if (context is not null) CountStatus.Text = $"{context}  •  {CountStatus.Text}";
            ResourceStatus.Text = value.Path;
        });
    }

    private async Task<T> ScanFilesAsync<T>(string title, string[] paths, Func<IEnumerable<string>, T> scan)
    {
        if (paths.Length == 0) return scan(paths);
        BeginStage(title, paths.Length);
        var updates = WorkUpdates();
        IEnumerable<string> Enumerate()
        {
            long lastUpdate = 0;
            for (int i = 0; i < paths.Length; i++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                long now = Environment.TickCount64;
                if (i == 0 || now - lastUpdate >= 50)
                {
                    updates.Report(new(title, System.IO.Path.GetRelativePath(destination, paths[i]), i, paths.Length));
                    lastUpdate = now;
                }
                yield return paths[i];
            }
        }
        T result = await Task.Run(() => scan(Enumerate()), cancellation.Token);
        EndStage($"{title} • {paths.Length}/{paths.Length} complete");
        return result;
    }

    private async Task ConvertTexturesAsync(string[] paths, bool dds)
    {
        if (paths.Length == 0) return;
        string operation = dds ? "DDS conversion" : "Skybox resize";
        string title = dds ? "Converting DDS textures" : "Resizing skybox textures";
        BeginStage(title, paths.Length);
        int failed = 0, skipped = 0;
        for (int i = 0; i < paths.Length; i++)
        {
            cancellation.Token.ThrowIfCancellationRequested();
            string path = paths[i];
            string relative = System.IO.Path.GetRelativePath(destination, path);
            ShowProgress(title, i, paths.Length, i + 1);
            ResourceStatus.Text = relative;
            try
            {
                if (dds)
                {
                    var outputs = await Task.Run(() => DdsTextureConverter.Convert(path, processingOptions.DdsOutputFormat,
                        processingOptions.KeepDdsOriginal, cancellation.Token), cancellation.Token);
                    AddLog($"DDS converted: {relative} → {string.Join(", ", outputs.Select(p => System.IO.Path.GetExtension(p)))}");
                }
                else
                {
                    bool changed = await Task.Run(() => SkyboxTgaResizer.Resize(path, skyboxOptions, cancellation.Token), cancellation.Token);
                    if (!changed) skipped++;
                    AddLog(changed ? $"Skybox resized: {relative} → {skyboxOptions.Width} x {skyboxOptions.Height}" : $"Skybox size already matches: {relative}");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException or NotSupportedException)
            {
                failed++;
                AddFailure($"{operation} failed: {relative} — {ex.Message}");
            }
        }
        EndStage($"{operation} complete{(failed > 0 ? " with errors" : "")} • {paths.Length}/{paths.Length}");
        CountStatus.Text = $"{(dds ? "Converted" : "Resized")}: {paths.Length - failed - skipped}  •  Skipped: {skipped}  •  Failed: {failed}";
        AddLog($"{ArchiveStatus.Text} — {CountStatus.Text}");
    }

    private async void StartExtraction(object sender, RoutedEventArgs e)
    {
        Loaded -= StartExtraction;
        var progress = StageProgress<ExtractionProgress>(UpdateProgress);
        try
        {
            var result = await Task.Run(() => ExtractionService.Run(targets, destination, progress, cancellation.Token));
            stageId++;
            cancellation.Token.ThrowIfCancellationRequested();
            MapResourceProcessing? mapProcessor = null;
            IReadOnlyList<MapResourcePlan> mapPlans = [];
            IReadOnlyList<string> selectedMaps = [];
            if (!result.Stopped && mapOptions.Enabled)
            {
                selectedMaps = textureArchives.Where(a => targets.Any(t => t.Path == a.Path))
                    .SelectMany(a => a.Resources.Where(r => r.Path.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase) &&
                        targets.Any(t => t.Path == a.Path && (t.SelectedIndices is null || t.SelectedIndices.Contains(r.Index)))))
                    .Select(r => ExtractionService.SafeOutputPath(System.IO.Path.GetFullPath(destination).TrimEnd('\\') + "\\", r.Path))
                    .Where(File.Exists).ToArray();
            }
            if (selectedMaps.Count > 0)
            {
                BeginStage("Indexing map resources…");
                var mapProgress = new Progress<ModelProcessingProgress>(p =>
                {
                    if (p.IsFailure) AddFailure(p.Message);
                    else AddLog(p.Message);
                });
                var indexing = WorkUpdates();
                mapProcessor = await Task.Run(() => new MapResourceProcessing(destination, textureArchives,
                    mapOptions, settingsDirectory, mapProgress, result.ExtractedPaths, indexing, cancellation.Token), cancellation.Token);
                mapPlans = await CollectMapsAsync(mapProcessor, selectedMaps);
                result = result with { ExtractedPaths = result.ExtractedPaths.Concat(mapPlans.SelectMany(p => p.Files.Values))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
            }
            ArchiveStatus.Text = result.Stopped ? "Extraction stopped" : "Extraction complete";
            ResourceStatus.Text = destination;
            CountStatus.Text = $"Extracted: {result.Extracted}  •  Skipped: {result.Skipped}  •  Failed: {result.Failed}";
            var processedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int discoveryPass = 0;
            while (!result.Stopped && result.ExtractedPaths.Any(p => !processedPaths.Contains(p)))
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (++discoveryPass > 16) throw new InvalidDataException("Map dependency discovery exceeded the pass limit.");
                string[] processingPaths = result.ExtractedPaths.Where(p => !processedPaths.Contains(p)).ToArray();
                if (processingOptions.DdsConversionEnabled)
                    await ConvertTexturesAsync(processingPaths.Where(DdsTextureConverter.IsDds).ToArray(), true);
                var modelPaths = processingPaths.Where(p => p.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)).ToArray();
                var models = await ScanFilesAsync("Checking models v20/v21", modelPaths, CsoModelDecryptor.FindEncryptedModels);
                if (models.Count > 0)
                {
                    AddConversionList(ConversionPresentation.EncryptedModels.Operation, models);
                    var prompt = new ConversionPromptWindow(ConversionPresentation.EncryptedModels, models) { Owner = this };
                    if (prompt.ShowDialog() == true)
                    {
                        BeginStage("Converting models v20/v21 → v10", models.Count);
                        lastModelSequence = 0;
                        int finishedModels = 0;
                        var modelProgress = StageProgress<ModelDecryptProgress>(value =>
                        {
                            string relativePath = System.IO.Path.GetRelativePath(destination, value.Path);
                            string message = $"Model {value.FileIndex}/{value.FileCount}: {value.Stage} — {relativePath}";
                            if (value.Stage.StartsWith("Failed", StringComparison.Ordinal)) AddFailure(message);
                            else AddLog(message);
                            if (value.Sequence <= lastModelSequence) return;
                            lastModelSequence = value.Sequence;
                            finishedModels = Math.Max(finishedModels, value.Completed);
                            ShowProgress("Converting models v20/v21 → v10", finishedModels, value.FileCount,
                                Math.Min(finishedModels + 1, value.FileCount));
                            ResourceStatus.Text = $"{value.Stage}: {relativePath}";
                            ResourceStatus.ToolTip = value.Path;
                        });
                        var summary = await Task.Run(() => CsoModelDecryptor.DecryptFiles(models, modelProgress, cancellation.Token));
                        EndStage($"Model conversion complete • {summary.Found}/{summary.Found}");
                        CountStatus.Text = $"Models found: {summary.Found}  •  Decrypted: {summary.Decrypted}  •  Skipped: {summary.Skipped}  •  Failed: {summary.Failed}";
                    }
                }

                var models2026 = await ScanFilesAsync("Checking models v2026", modelPaths, CsoModel2026Converter.FindSupported);
                if (models2026.Count > 0 && !cancellation.IsCancellationRequested)
                {
                    AddConversionList(ConversionPresentation.Models2026.Operation, models2026);
                    var prompt = new ConversionPromptWindow(ConversionPresentation.Models2026, models2026) { Owner = this };
                    if (prompt.ShowDialog() == true)
                    {
                        BeginStage("Converting models v2026 → v10", models2026.Count);
                        lastModel2026FileIndex = 0;
                        var model2026Progress = StageProgress<Model2026ConversionProgress>(value =>
                        {
                            if (value.FileIndex < lastModel2026FileIndex) return;
                            lastModel2026FileIndex = value.FileIndex;
                            string relativePath = System.IO.Path.GetRelativePath(destination, value.Path);
                            ShowProgress("Converting models v2026 → v10", value.Completed, value.FileCount, value.FileIndex);
                            ResourceStatus.Text = value.Stage;
                            ResourceStatus.ToolTip = value.Path;
                            AddLog($"Model v2026 {value.FileIndex}/{value.FileCount}: {value.Stage} — {relativePath}");
                        });
                        var summary = await Task.Run(() => CsoModel2026Converter.ConvertExtractedCopies(
                            models2026, model2026Progress, cancellation.Token));
                        EndStage($"Model v2026 conversion complete • {summary.Found}/{summary.Found}");
                        CountStatus.Text = $"New models found: {summary.Found}  •  Converted: {summary.Converted}  •  Failed: {summary.Failed}";
                        foreach (var error in summary.Errors)
                            AddFailure($"Model conversion failed: {System.IO.Path.GetRelativePath(destination, error.Path)} — {error.Error}");
                    }
                }

                cancellation.Token.ThrowIfCancellationRequested();
                var violations = await ScanFilesAsync("Checking model limits", modelPaths, GoldSrcModelLimits.FindViolations);
                LogModelLimitWarnings(violations, destination);
                await ProcessModelTexturesAsync(modelPaths);
                cancellation.Token.ThrowIfCancellationRequested();
                var spritePaths = processingPaths.Where(p => p.EndsWith(".spr", StringComparison.OrdinalIgnoreCase)).ToArray();
                var sprites = await ScanFilesAsync("Checking sprites", spritePaths, CsoSpriteV3Converter.FindSupportedV3);
                if (sprites.Count > 0 && !cancellation.IsCancellationRequested)
                {
                    AddConversionList(ConversionPresentation.Sprites.Operation, sprites);
                    var prompt = new ConversionPromptWindow(ConversionPresentation.Sprites, sprites) { Owner = this };
                    if (prompt.ShowDialog() == true)
                    {
                        BeginStage("Converting sprites v3 → v2", sprites.Count);
                        lastSpriteFileIndex = lastSpritePass = lastSpriteDone = 0;
                        lastLoggedSpriteStage = null;
                        AddLog($"Found {sprites.Count} supported v3 sprite(s). Conversion requested.");
                        var spriteProgress = StageProgress<SpriteConversionProgress>(value =>
                        {
                            if (!IsNewSpriteProgress(value)) return;
                            string relativePath = System.IO.Path.GetRelativePath(destination, value.Path);
                            string stage = value.Pass switch
                            {
                                1 => "Analyzing palette",
                                2 => "Converting frames",
                                3 => "Sprite converted",
                                _ => "Sprite conversion failed"
                            };
                            ResourceStatus.Text = value.Pass >= 3
                                ? relativePath
                                : $"Frame {value.Done}/{value.Total}: {relativePath}";
                            ResourceStatus.ToolTip = value.Path;
                            double stageFraction = value.Total == 0 ? 0 : (double)value.Done / value.Total;
                            double fileFraction = value.Pass switch
                            {
                                1 => 0.45 * stageFraction,
                                2 => 0.45 + 0.55 * stageFraction,
                                _ => 1.0
                            };
                            bool done = value.Pass >= 3;
                            ShowProgress($"Sprites v3 → v2 • {stage}", done ? value.FileIndex : value.FileIndex - 1,
                                value.FileCount, value.FileIndex, done ? 0 : Math.Min(fileFraction, 0.99));

                            if (value.Pass == 3)
                            {
                                AddLog($"Converted: {relativePath}");
                                lastLoggedSpriteStage = null;
                            }
                            else if (value.Pass == 4)
                            {
                                lastLoggedSpriteStage = null;
                            }
                            else if (lastLoggedSpriteStage != $"{value.FileIndex}:{value.Pass}")
                            {
                                string logStage = value.Pass == 1 ? "Palette analysis" : "Frame conversion";
                                AddLog($"{logStage} ({value.FileIndex}/{value.FileCount}): {relativePath}");
                                lastLoggedSpriteStage = $"{value.FileIndex}:{value.Pass}";
                            }
                        });
                        var summary = await Task.Run(() => CsoSpriteV3Converter.ConvertExtractedCopies(
                            sprites, spriteProgress, cancellation.Token));
                        EndStage($"Sprite conversion complete • {summary.Found}/{summary.Found}");
                        CountStatus.Text = $"Sprites found: {summary.Found}  •  Converted: {summary.Converted}  •  Failed: {summary.Failed}";
                        foreach (var error in summary.Errors)
                            AddFailure($"Sprite conversion failed: {System.IO.Path.GetRelativePath(destination, error.Path)} — {error.Error}");
                    }
                }
                if (skyboxOptions.Enabled)
                    await ConvertTexturesAsync(processingPaths.Where(SkyboxTgaResizer.IsSkybox).ToArray(), false);
                processedPaths.UnionWith(processingPaths);
                if (mapProcessor is not null && !cancellation.IsCancellationRequested)
                {
                    mapPlans = await CollectMapsAsync(mapProcessor, selectedMaps);
                    result = result with { ExtractedPaths = result.ExtractedPaths.Concat(mapPlans.SelectMany(p => p.Files.Values))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
                }
            }
            if (!cancellation.IsCancellationRequested && mapProcessor is not null)
            {
                for (int i = 0; i < mapPlans.Count; i++)
                {
                    var plan = mapPlans[i];
                    string context = $"Map {i + 1}/{mapPlans.Count} • {plan.Name}";
                    BeginStage("Checking map resources", mapPlans.Count);
                    ShowProgress("Checking map resources", i, mapPlans.Count, i + 1);
                    var check = WorkUpdates(context);
                    await Task.Run(() => mapProcessor.Validate(plan, cancellation.Token, check), cancellation.Token);
                    bool build = mapOptions.CreatePack;
                    if (build && plan.Errors.Count > 0)
                    {
                        build = mapOptions.OnErrors == MapPackErrorMode.Copy;
                        if (mapOptions.OnErrors == MapPackErrorMode.Ask)
                        {
                            var prompt = new ConversionPromptWindow(new ConversionPresentation(
                                "Incomplete map pack: " + plan.Name, "Found {0} resource issue(s).",
                                "Some resources are missing or incompatible with CS 1.6. Build the available files with an error report?",
                                "Build incomplete pack", "Map resource issues"), plan.Errors) { Owner = this };
                            build = prompt.ShowDialog() == true;
                        }
                    }
                    if (mapOptions.CreatePack && !build) AddLog($"Map pack skipped due to resource errors: {plan.Name}");
                    BeginStage(build ? "Building map pack" : "Preparing map resources", mapPlans.Count);
                    var pack = WorkUpdates(context);
                    try { await Task.Run(() => mapProcessor.Finish(plan, build, cancellation.Token, pack), cancellation.Token); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                    { AddFailure($"Map pack failed: {plan.Name} — {ex.Message}"); }
                }
                BeginStage("Cleaning up map resources…");
                var cleanup = WorkUpdates();
                await Task.Run(() => mapProcessor.CleanupPackedFiles(mapPlans, cancellation.Token, cleanup), cancellation.Token);
                EndStage($"Map processing complete • {mapPlans.Count}/{selectedMaps.Count}");
                CountStatus.Text = $"Maps: {mapPlans.Count}  •  Resources: {mapPlans.Sum(p => p.Files.Count)}  •  Issues: {mapPlans.Sum(p => p.Errors.Count)}";
            }
            if (!result.Stopped && !cancellation.IsCancellationRequested) OverallProgress.Value = 100;
            cancellation.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            ArchiveStatus.Text = "Extraction or conversion stopped";
            ResourceStatus.Text = destination;
            ResourceStatus.ToolTip = null;
        }
        catch (Exception ex)
        {
            ArchiveStatus.Text = "Extraction failed";
            ResourceStatus.Text = ex.Message;
            AddFailure($"Task failed: {ex.Message}");
        }
        finally
        {
            OverallProgress.IsIndeterminate = false;
            completed = true;
            StopButton.Content = "Close";
            StopButton.IsEnabled = true;
        }
    }

    private async Task<IReadOnlyList<MapResourcePlan>> CollectMapsAsync(MapResourceProcessing processor, IReadOnlyList<string> maps)
    {
        BeginStage("Finding map resources", maps.Count);
        var updates = WorkUpdates();
        var plans = await Task.Run(() => processor.Collect(maps, cancellation.Token, updates), cancellation.Token);
        EndStage($"Map resource discovery complete • {maps.Count}/{maps.Count}");
        return plans;
    }

    private void LogModelLimitWarnings(IReadOnlyList<GoldSrcModelLimitViolation> violations, string root)
    {
        foreach (var violation in violations)
        {
            string relative = System.IO.Path.GetRelativePath(root, violation.Path);
            AddLog($"Warning: {relative} / {violation.ModelName}: {violation.Vertices} vertices, {violation.Normals} normals; " +
                   $"GoldSrc limit is {GoldSrcModelLimits.MaxVerticesPerModel} per model, split into at least {violation.RequiredParts} parts.");
        }
    }

    private async Task ProcessModelTexturesAsync(string[] modelPaths)
    {
        if (!processingOptions.RestoreModelTextures && !processingOptions.AssignAdditiveFlags && !processingOptions.SplitOverLimitModels) return;
        if (modelPaths.Length == 0) return;
        ModelTextureCatalog? catalog = null;
        if (processingOptions.RestoreModelTextures)
        {
            try { catalog = await Task.Run(() => ModelTextureCatalog.Load(settingsDirectory), cancellation.Token); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                AddLog($"Texture catalog unavailable: {ex.Message}");
                var prompt = new ConversionPromptWindow(new ConversionPresentation("Texture catalog required",
                    "The JSON catalog is missing or invalid ({0} extracted models).",
                    "Download model-textures.json to enable texture restoration? No files will be downloaded without your consent.",
                    "Download JSON", "Texture catalog"), modelPaths) { Owner = this };
                if (prompt.ShowDialog() == true)
                {
                    try { catalog = await ModelTextureCatalog.DownloadAsync(settingsDirectory, cancellation.Token); }
                    catch (Exception downloadError) when (downloadError is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or JsonException or OperationCanceledException)
                    {
                        if (cancellation.IsCancellationRequested) throw new OperationCanceledException(cancellation.Token);
                        AddFailure($"Catalog download failed: {downloadError.Message}");
                        new JsonDownloadResultWindow("Could not download the JSON catalog.", downloadError.Message, true) { Owner = this }.ShowDialog();
                    }
                }
                if (catalog is null) AddLog("Texture restoration skipped: no valid JSON catalog. Additive processing remains enabled if selected.");
            }
        }
        var progress = new Progress<ModelProcessingProgress>(value =>
        {
            if (value.IsFailure) AddFailure(value.Message);
            else AddLog(value.Message);
        });
        BeginStage("Planning model post-processing", modelPaths.Length);
        var planning = WorkUpdates();
        var plan = await Task.Run(() => ModelPostProcessing.Plan(modelPaths, destination, catalog,
            processingOptions.AssignAdditiveFlags, progress, cancellation.Token, processingOptions.SplitOverLimitModels, planning), cancellation.Token);
        EndStage("Model planning complete");
        if (plan.Count == 0)
        {
            cancellation.Token.ThrowIfCancellationRequested();
            ArchiveStatus.Text = failureCount == 0
                ? "Extraction complete • No additional model operations needed"
                : "Extraction complete with errors • See Failed";
            ResourceStatus.Text = destination;
            ResourceStatus.ToolTip = null;
            AddLog("Model post-processing: no applicable operations.");
            return;
        }
        AddConversionList("Model post-processing", plan.Select(p => p.Display).ToArray());
        var restorable = plan.Where(p => p.RestoreTextures).ToArray();
        bool restore = restorable.Length > 0;
        if (restore && !processingOptions.AutomaticallyExportTextures)
        {
            var prompt = new ConversionPromptWindow(new ConversionPresentation("Restore model textures",
                "Restore textures for {0} model(s)?",
                "Required textures will be extracted from the archives as part of this task. Show list displays the models and planned operations.",
                "YES", "Model post-processing"), restorable.Select(p => p.Display).ToArray()) { Owner = this };
            restore = prompt.ShowDialog() == true;
            if (!restore) AddLog("Texture restoration declined. Required texture extraction skipped.");
        }
        BeginStage("Preparing model resources…");
        var processor = await Task.Run(() => new ModelPostProcessing(destination, textureArchives), cancellation.Token);
        try
        {
            BeginStage("Processing models", plan.Count);
            var updates = WorkUpdates();
            var summary = await Task.Run(() => processor.Run(plan, restore, progress, cancellation.Token, updates), cancellation.Token);
            AddLog($"Model post-processing complete: changed {summary.Changed}, skipped {summary.Skipped}, failed {summary.Failed}; " +
                $"split submodels {summary.SplitModels}, restored textures {summary.RestoredTextures}, additive flags {summary.FlagsAssigned}.");
            EndStage($"Model post-processing complete • {plan.Count}/{plan.Count}");
            CountStatus.Text = $"Models changed: {summary.Changed} • Skipped: {summary.Skipped} • Failed: {summary.Failed}";
        }
        finally
        {
            if (processor.TemporaryDirectory is not null && Directory.Exists(processor.TemporaryDirectory))
            {
                bool delete = processingOptions.TemporaryTextureCleanup == TextureCleanupMode.Yes;
                if (processingOptions.TemporaryTextureCleanup == TextureCleanupMode.Ask)
                {
                    var prompt = new ConversionPromptWindow(new ConversionPresentation("Temporary textures",
                        "Remove temporary textures from {0} application-created folder?",
                        "Only the temporary textures created by this task will be deleted. User-extracted texture folders will be preserved.",
                        "YES", "Temporary texture cleanup"), new[] { processor.TemporaryDirectory }) { Owner = this };
                    delete = prompt.ShowDialog() == true;
                }
                if (delete)
                {
                    try
                    {
                        string status = ArchiveStatus.Text;
                        ArchiveStatus.Text = "Cleaning up temporary textures…";
                        OverallProgress.IsIndeterminate = true;
                        try { await Task.Run(processor.DeleteTemporaryTextures); }
                        finally
                        {
                            OverallProgress.IsIndeterminate = false;
                            ArchiveStatus.Text = status;
                        }
                        AddLog("Temporary textures deleted; user-extracted files preserved.");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { AddFailure($"Temporary texture cleanup failed: {ex.Message}"); }
                }
                else AddLog($"Temporary textures kept: {processor.TemporaryDirectory}");
            }
        }
    }

    private bool IsNewSpriteProgress(SpriteConversionProgress value)
    {
        if (value.FileIndex < lastSpriteFileIndex ||
            (value.FileIndex == lastSpriteFileIndex && value.Pass < lastSpritePass) ||
            (value.FileIndex == lastSpriteFileIndex && value.Pass == lastSpritePass && value.Done < lastSpriteDone))
            return false;

        lastSpriteFileIndex = value.FileIndex;
        lastSpritePass = value.Pass;
        lastSpriteDone = value.Done;
        return true;
    }

    private void AddFailure(string message)
    {
        AddLog(message);
        failures.Append('[').Append(DateTime.Now.ToString("HH:mm:ss")).Append("] ").AppendLine(message);
        FailedList.Text = failures.ToString();
        FailedList.ScrollToEnd();
        FailedToggleButton.Content = $"Failed ({++failureCount})";
        FailedToggleButton.Visibility = Visibility.Visible;
    }

    private void AddLog(string message)
    {
        operationLog.Append('[').Append(DateTime.Now.ToString("HH:mm:ss")).Append("] ").AppendLine(message);
        const int maxCharacters = 50_000;
        if (operationLog.Length > maxCharacters)
        {
            string current = operationLog.ToString();
            int removeThrough = current.IndexOf('\n', current.Length - maxCharacters);
            operationLog.Remove(0, removeThrough >= 0 ? removeThrough + 1 : current.Length - maxCharacters);
        }
        OperationLog.Text = operationLog.ToString();
        OperationLog.ScrollToEnd();
    }

    private void AddConversionList<T>(string operation, IReadOnlyList<T> paths)
    {
        conversionList.AppendLine(operation + ":");
        foreach (T item in paths)
        {
            string path = item switch
            {
                string value => value,
                _ => item?.ToString() ?? string.Empty
            };
            conversionList.Append("  • ").AppendLine(path);
        }
        conversionList.AppendLine();
        ConversionList.Text = conversionList.ToString();
        ListToggleButton.Visibility = Visibility.Visible;
    }

    private void ListToggle_Click(object sender, RoutedEventArgs e) => SetPanel(ListPanel, ListToggleButton);

    private void LogToggle_Click(object sender, RoutedEventArgs e) => SetPanel(LogPanel, LogToggleButton);

    private void FailedToggle_Click(object sender, RoutedEventArgs e) => SetPanel(FailedPanel, FailedToggleButton);

    private void SetPanel(FrameworkElement panel, Button tab)
    {
        bool show = panel.Visibility != Visibility.Visible;
        LogPanel.Visibility = Visibility.Collapsed;
        ListPanel.Visibility = Visibility.Collapsed;
        FailedPanel.Visibility = Visibility.Collapsed;
        LogToggleButton.Tag = null;
        ListToggleButton.Tag = null;
        FailedToggleButton.Tag = null;
        if (show)
        {
            panel.Visibility = Visibility.Visible;
            tab.Tag = "Active";
        }
        Height = show ? Math.Max(430, Height) : Math.Min(270, Height);
    }

    private void UpdateProgress(ExtractionProgress value)
    {
        if (completed) return;
        if (value.Action is not null)
        {
            string activity = value.Action switch
            {
                "Started" => $"Extracting {value.ArchiveName}: {value.ResourcePath}",
                "Extracted" => $"Extracted {value.ArchiveName}: {value.ResourcePath}",
                _ => $"{value.Action}: {value.ArchiveName}: {value.ResourcePath}"
            };
            if (value.Action.StartsWith("Failed", StringComparison.Ordinal) || value.Action.StartsWith("Archive failed", StringComparison.Ordinal))
                AddFailure(activity);
            else AddLog(activity);
        }
        if (value.Sequence <= lastExtractionSequence) return;
        lastExtractionSequence = value.Sequence;
        ArchiveStatus.Text = $"Archive {Math.Min(value.ArchivesDone + 1, value.ArchiveCount)}/{value.ArchiveCount}: {value.ArchiveName}";
        ResourceStatus.Text = value.ResourcePath;
        CountStatus.Text = $"{value.FilesDone}/{value.FilesTotal} resources  •  Extracted: {value.Extracted}  •  Skipped: {value.Skipped}  •  Failed: {value.Failed}";
        OverallProgress.Value = value.FilesTotal == 0 ? 0 : Math.Max(OverallProgress.Value,
            Math.Clamp(100.0 * value.FilesDone / value.FilesTotal, 0, 100));
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (completed) { Close(); return; }
        cancellation.Cancel();
        StopButton.IsEnabled = false;
        ArchiveStatus.Text = "Stopping after the current operation…";
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (completed) return;
        cancellation.Cancel();
        e.Cancel = true;
        StopButton.IsEnabled = false;
        ArchiveStatus.Text = "Stopping after the current operation…";
    }
}
