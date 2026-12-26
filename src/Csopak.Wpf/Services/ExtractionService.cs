using System.IO;
using System.Collections.Concurrent;
using Csopak.Wpf.Pak;
using Csopak.Wpf.Models;
using Csopak.Wpf.Nar;

namespace Csopak.Wpf.Services;

public sealed record ExtractionTarget(string Path, long ExpectedSize, DateTime ExpectedModifiedUtc,
    int ResourceCount, ArchiveKind Kind = ArchiveKind.Pak, IReadOnlySet<int>? SelectedIndices = null)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public int PlannedCount => SelectedIndices?.Count ?? ResourceCount;
}

public sealed record ExtractionProgress(int ArchivesDone, int ArchiveCount, int FilesDone, int FilesTotal,
    int Extracted, int Skipped, int Failed, string ArchiveName, string ResourcePath,
    string? Action = null, long Sequence = 0);

public sealed record ExtractionResult(int Extracted, int Skipped, int Failed, bool Stopped,
    IReadOnlyList<string> ExtractedPaths);

public static class ExtractionService
{
    private const int MaxParallelWorkers = 8;
    private const long ExtractionMemoryBudget = 512L * 1024 * 1024;
    private sealed record WorkItem(int Index, string Path, long Size);
    private sealed class ExtractionCounters
    {
        public int Done, Extracted, Skipped, Failed, ArchivesDone;
        public long Sequence;
    }

    public static ExtractionResult Run(IReadOnlyList<ExtractionTarget> targets, string destination,
        IProgress<ExtractionProgress> progress, CancellationToken cancellation)
    {
        string root = System.IO.Path.GetFullPath(destination).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        int total = targets.Sum(t => t.PlannedCount);
        var counters = new ExtractionCounters();
        var extractedPaths = new ConcurrentBag<string>();
        void Report(ExtractionTarget target, string path, string? action = null) => progress.Report(new ExtractionProgress(
            Volatile.Read(ref counters.ArchivesDone), targets.Count, Volatile.Read(ref counters.Done), total,
            Volatile.Read(ref counters.Extracted), Volatile.Read(ref counters.Skipped), Volatile.Read(ref counters.Failed),
            target.Name, path, action, Interlocked.Increment(ref counters.Sequence)));

        foreach (var target in targets)
        {
            if (cancellation.IsCancellationRequested) break;
            int completedAtArchiveStart = counters.Done;
            string currentPath = "";
            try
            {
                var info = new FileInfo(target.Path);
                if (info.Length != target.ExpectedSize || info.LastWriteTimeUtc != target.ExpectedModifiedUtc)
                    throw new InvalidDataException("Archive changed after indexing; refresh it before extraction.");

                if (target.Kind == ArchiveKind.Nar)
                {
                    using var nar = new NarArchive(target.Path);
                    var work = nar.Entries.Select((entry, index) => new WorkItem(index, entry.Path, entry.Size))
                        .Where(item => target.SelectedIndices is null || target.SelectedIndices.Contains(item.Index)).ToList();
                    ProcessArchiveItems(work, target, root, progress, cancellation, nar, null,
                        targets.Count, total, counters, extractedPaths);
                }
                else
                {
                    var pak = new PakFile(File.ReadAllBytes(target.Path), target.Name);
                    pak.Parse();
                    var work = pak.Entries.Select(entry => new WorkItem(entry.Index, entry.Path, entry.RealSize))
                        .Where(item => target.SelectedIndices is null || target.SelectedIndices.Contains(item.Index)).ToList();
                    ProcessArchiveItems(work, target, root, progress, cancellation, null, pak,
                        targets.Count, total, counters, extractedPaths);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                or InvalidDataException or OverflowException)
            {
                int remaining = Math.Max(0, target.PlannedCount - (counters.Done - completedAtArchiveStart));
                Interlocked.Add(ref counters.Failed, remaining);
                Interlocked.Add(ref counters.Done, remaining);
                Report(target, currentPath, $"Archive failed: {ex.Message}");
            }
            counters.ArchivesDone++;
            progress.Report(new ExtractionProgress(counters.ArchivesDone, targets.Count, Volatile.Read(ref counters.Done), total,
                Volatile.Read(ref counters.Extracted), Volatile.Read(ref counters.Skipped), Volatile.Read(ref counters.Failed), target.Name,
                currentPath, Sequence: Interlocked.Increment(ref counters.Sequence)));
        }
        return new ExtractionResult(counters.Extracted, counters.Skipped, counters.Failed, cancellation.IsCancellationRequested,
            extractedPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static void ProcessArchiveItems(IReadOnlyList<WorkItem> work, ExtractionTarget target, string root,
        IProgress<ExtractionProgress> progress, CancellationToken cancellation, NarArchive? nar, PakFile? pak,
        int archiveCount, int fileCount, ExtractionCounters counters, ConcurrentBag<string> extractedPaths)
    {
        int maxDegree = GetMaxDegree(work, target.Kind);
        var options = new ParallelOptions { MaxDegreeOfParallelism = maxDegree };
        Parallel.ForEach(work, options, item =>
        {
            if (cancellation.IsCancellationRequested) return;
            progress.Report(new ExtractionProgress(Volatile.Read(ref counters.ArchivesDone), archiveCount, Volatile.Read(ref counters.Done), fileCount,
                Volatile.Read(ref counters.Extracted), Volatile.Read(ref counters.Skipped), Volatile.Read(ref counters.Failed), target.Name,
                item.Path, "Started", Interlocked.Increment(ref counters.Sequence)));

            string action;
            string? output = null;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                output = SafeOutputPath(root, item.Path);
                if (File.Exists(output))
                {
                    Interlocked.Increment(ref counters.Skipped);
                    action = "Skipped (already exists)";
                }
                else
                {
                    if (nar is not null)
                    {
                        using var temp = CreateNewTemporary(root, output, out string temporary);
                        try
                        {
                            nar.ExtractTo(item.Index, temp, cancellation);
                            cancellation.ThrowIfCancellationRequested();
                            temp.Dispose();
                            File.Move(temporary, output);
                        }
                        finally { if (File.Exists(temporary)) File.Delete(temporary); }
                    }
                    else
                    {
                        byte[] data = pak!.Unpack(pak.Entries[item.Index]);
                        WriteNewFile(root, output, data, cancellation);
                    }
                    Interlocked.Increment(ref counters.Extracted);
                    extractedPaths.Add(output);
                    action = "Extracted";
                }
            }
            catch (OperationCanceledException)
            {
                progress.Report(new ExtractionProgress(Volatile.Read(ref counters.ArchivesDone), archiveCount,
                    Volatile.Read(ref counters.Done), fileCount, Volatile.Read(ref counters.Extracted),
                    Volatile.Read(ref counters.Skipped), Volatile.Read(ref counters.Failed), target.Name,
                    item.Path, "Stopped (cancellation requested)", Interlocked.Increment(ref counters.Sequence)));
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or NotSupportedException or OverflowException or System.Security.SecurityException)
            {
                if (output is not null && ex is IOException && File.Exists(output))
                {
                    Interlocked.Increment(ref counters.Skipped);
                    action = "Skipped (already exists)";
                }
                else
                {
                    Interlocked.Increment(ref counters.Failed);
                    action = $"Failed: {ex.Message}";
                }
            }

            int currentDone = Interlocked.Increment(ref counters.Done);
            progress.Report(new ExtractionProgress(Volatile.Read(ref counters.ArchivesDone), archiveCount, currentDone, fileCount,
                Volatile.Read(ref counters.Extracted), Volatile.Read(ref counters.Skipped), Volatile.Read(ref counters.Failed), target.Name,
                item.Path, action, Interlocked.Increment(ref counters.Sequence)));
        });
    }

    private static int GetMaxDegree(IReadOnlyList<WorkItem> work, ArchiveKind kind)
    {
        int processorLimit = Math.Min(Environment.ProcessorCount, MaxParallelWorkers);
        if (work.Count < 2) return 1;
        long total = work.Aggregate(0L, (sum, item) => sum > long.MaxValue - item.Size ? long.MaxValue : sum + item.Size);
        int desiredWorkers = work.Count >= 4 || total >= 64L * 1024 * 1024
            ? Math.Min(processorLimit, work.Count) : 1;
        if (kind == ArchiveKind.Nar) return Math.Max(1, desiredWorkers);
        long largest = work.Max(item => item.Size);
        long estimatedPerWorker = Math.Max(16L * 1024 * 1024,
            Math.Min(long.MaxValue / 2, largest) * 2 + 8L * 1024 * 1024);
        int memoryLimit = (int)Math.Clamp(ExtractionMemoryBudget / estimatedPerWorker, 1, MaxParallelWorkers);
        return Math.Max(1, Math.Min(desiredWorkers, memoryLimit));
    }

    public static string SafeOutputPath(string root, string archivePath)
    {
        // Nexon NAR paths conventionally start with a slash (e.g. /cstrike/file.wad);
        // treat that as archive-root-relative, not as a filesystem-rooted path.
        string[] parts = archivePath.Replace('\\', '/').TrimStart('/').Split('/');
        if (parts.Length == 0 || parts.Any(part => part.Length == 0 || part is "." or ".." ||
            part.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':')))
            throw new InvalidDataException("Unsafe resource path.");
        string output = System.IO.Path.GetFullPath(System.IO.Path.Combine([root, .. parts]));
        if (!output.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Resource path escapes the destination folder.");
        return output;
    }

    private static void WriteNewFile(string root, string output, byte[] data, CancellationToken cancellation)
    {
        string relative = System.IO.Path.GetRelativePath(root, System.IO.Path.GetDirectoryName(output)!);
        string current = root;
        if (relative != ".")
        {
            foreach (string part in relative.Split(System.IO.Path.DirectorySeparatorChar))
            {
                current = System.IO.Path.Combine(current, part);
                if (!Directory.Exists(current)) Directory.CreateDirectory(current);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Destination contains a symbolic link or junction.");
            }
        }
        cancellation.ThrowIfCancellationRequested();
        string temporary = output + ".csopak-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, data);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, output);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static FileStream CreateNewTemporary(string root, string output, out string temporary)
    {
        EnsureSafeParentDirectory(root, output);
        temporary = output + ".csopak-" + Guid.NewGuid().ToString("N") + ".tmp";
        return new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    private static void EnsureSafeParentDirectory(string root, string output)
    {
        string relative = System.IO.Path.GetRelativePath(root, System.IO.Path.GetDirectoryName(output)!);
        string current = root;
        if (relative == ".") return;
        foreach (string part in relative.Split(System.IO.Path.DirectorySeparatorChar))
        {
            current = System.IO.Path.Combine(current, part);
            if (!Directory.Exists(current)) Directory.CreateDirectory(current);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Destination contains a symbolic link or junction.");
        }
    }
}
