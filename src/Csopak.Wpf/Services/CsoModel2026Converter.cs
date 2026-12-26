using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;

namespace Csopak.Wpf.Services;

public sealed record Model2026ConversionProgress(string Path, int FileIndex, int FileCount, string Stage, bool Finished = false)
{
    public int Completed => Finished ? FileIndex : FileIndex - 1;
}
public sealed record Model2026ConversionSummary(int Found, int Converted, int Failed,
    IReadOnlyList<(string Path, string Error)> Errors);

/// <summary>Detects CSO IDST v2026 models and delegates conversion to the supplied converter.</summary>
public static class CsoModel2026Converter
{
    private const int HeaderSize = 244;
    private const int TextureStride = 96;
    private const int MaxTextures = 100_000;
    private const int Version2026 = 2026;
    private const int TextureIndexOffset = 184;
    private const int TextureCountOffset = 180;

    public static IReadOnlyList<string> FindSupported(IEnumerable<string> paths) => paths
        .Where(path => Path.GetExtension(path).Equals(".mdl", StringComparison.OrdinalIgnoreCase))
        .Where(IsSupported)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static bool IsSupported(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < HeaderSize) return false;
            Span<byte> header = stackalloc byte[HeaderSize];
            stream.ReadExactly(header);
            if (!header[..4].SequenceEqual("IDST"u8) ||
                BinaryPrimitives.ReadInt32LittleEndian(header[4..]) != Version2026) return false;
            int count = BinaryPrimitives.ReadInt32LittleEndian(header[TextureCountOffset..]);
            int index = BinaryPrimitives.ReadInt32LittleEndian(header[TextureIndexOffset..]);
            if (count is < 1 or > MaxTextures || index < HeaderSize) return false;
            long tableBytes = checked((long)count * TextureStride);
            if ((long)index + tableBytes > stream.Length) return false;

            // v2026 texture records carry the format code and mip count at +68/+80.
            // A DDS name is an additional marker; format 8 is the BC7/DDS payload used by CSO.
            Span<byte> record = stackalloc byte[TextureStride];
            bool hasDdsMarker = false;
            for (int i = 0; i < count; i++)
            {
                stream.Position = index + (long)i * TextureStride;
                stream.ReadExactly(record);
                int format = BinaryPrimitives.ReadInt32LittleEndian(record[68..]);
                int width = BinaryPrimitives.ReadInt32LittleEndian(record[72..]);
                int height = BinaryPrimitives.ReadInt32LittleEndian(record[76..]);
                int mips = BinaryPrimitives.ReadInt32LittleEndian(record[80..]);
                int offset = BinaryPrimitives.ReadInt32LittleEndian(record[84..]);
                string name = System.Text.Encoding.Latin1.GetString(record[..64]).TrimEnd('\0');
                if (width < 1 || height < 1 || mips < 1 || offset < 0) return false;
                if (offset > stream.Length - 1) return false;
                if (format == 8 || name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) hasDdsMarker = true;
            }
            return hasDdsMarker;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
        {
            return false;
        }
    }

    public static Model2026ConversionSummary ConvertExtractedCopies(
        IReadOnlyList<string> paths, IProgress<Model2026ConversionProgress>? progress = null,
        CancellationToken cancellation = default)
    {
        int converted = 0, failed = 0;
        var errors = new List<(string Path, string Error)>();
        for (int i = 0; i < paths.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = paths[i];
            progress?.Report(new(path, i + 1, paths.Count, "Starting converter"));
            try
            {
                RunExternalConverter(path, progress, i + 1, paths.Count, cancellation);
                converted++;
                progress?.Report(new(path, i + 1, paths.Count, "Converted to GoldSrc version 10", true));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                failed++;
                errors.Add((path, ex.Message));
                progress?.Report(new(path, i + 1, paths.Count, $"Failed: {ex.Message}", true));
            }
        }
        return new Model2026ConversionSummary(paths.Count, converted, failed, errors);
    }

    private static void RunExternalConverter(string path, IProgress<Model2026ConversionProgress>? progress,
        int fileIndex, int fileCount, CancellationToken cancellation)
    {
        string script = LocateScript();
        string output = path + ".csopak-v10-" + Guid.NewGuid().ToString("N") + ".mdl";
        string? python = FindPython();
        if (python is null) throw new InvalidOperationException(
            "Python 3 with numpy and Pillow is required to convert IDST v2026 models.");
        var psi = new ProcessStartInfo(python)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(script); psi.ArgumentList.Add(path); psi.ArgumentList.Add("-o"); psi.ArgumentList.Add(output);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the v2026 model converter.");
        using var registration = cancellation.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
        progress?.Report(new(path, fileIndex, fileCount, "Converting geometry and embedded DDS textures"));
        process.WaitForExit();
        cancellation.ThrowIfCancellationRequested();
        string error = process.StandardError.ReadToEnd().Trim();
        _ = process.StandardOutput.ReadToEnd();
        try
        {
            if (process.ExitCode != 0 || !File.Exists(output))
                throw new InvalidDataException(string.IsNullOrWhiteSpace(error) ? "The converter failed." : error);
            File.Move(output, path, overwrite: true);
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    private static string? FindPython()
    {
        foreach (string name in new[] { "python", "python3", "py" })
        {
            try
            {
                var psi = new ProcessStartInfo(name, "--version") { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true };
                using var process = Process.Start(psi);
                if (process is null) continue;
                process.WaitForExit(3000);
                if (process.ExitCode == 0) return name;
            }
            catch { }
        }
        return null;
    }

    private static string LocateScript()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "tools", "mdl2026_to_v10.py");
        if (File.Exists(beside)) return beside;
        string root = Path.Combine(AppContext.BaseDirectory, "mdl2026_to_v10.py");
        if (File.Exists(root)) return root;
        using Stream? resource = typeof(CsoModel2026Converter).Assembly
            .GetManifestResourceStream("Csopak.Wpf.mdl2026_to_v10.py");
        if (resource is null) throw new InvalidOperationException("The v2026 model converter script is missing.");
        string temp = Path.Combine(Path.GetTempPath(), "csopak-mdl2026-" + Guid.NewGuid().ToString("N") + ".py");
        using (var output = File.Create(temp)) resource.CopyTo(output);
        return temp;
    }
}
