using static Csopak.Wpf.Services.IndexedPalette;
using System.Buffers.Binary;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace Csopak.Wpf.Services;

public sealed record SpriteConversionProgress(string Path, int FileIndex, int FileCount, int Pass, int Done, int Total);
public sealed record SpriteConversionSummary(int Found, int Converted, int Failed,
    IReadOnlyList<(string Path, string Error)> Errors);

/// <summary>
/// Преобразует DDS-кадры v3 в индексированный v2 с общей палитрой всей анимации.
/// Палитра строится взвешенным median-cut-разделением цветового пространства.
/// </summary>
public static class CsoSpriteV3Converter
{
    private const int SpriteHeaderSize = 40;
    private const int DdsHeaderSize = 128;
    private const int Dx10HeaderSize = 20;
    private const int PaletteEntries = 256;
    private const int MaxDimension = 8192;
    private const int MaxFrameCount = 100_000;
    private const int MaxFramePixels = 32 * 1024 * 1024;
    private const long WorkingMemoryBudget = 512L * 1024 * 1024;

    private enum DxtFormat { Dxt1, Dxt3, Dxt5 }
    private sealed record Frame(long DataOffset, int CompressedSize, int Width, int Height, DxtFormat Format);
    private sealed record Layout(byte[] Header, IReadOnlyList<Frame> Frames);
    private sealed record OutputFrame(int Width, int Height, int PixelCount, long Offset);
    public static IReadOnlyList<string> FindSupportedV3(IEnumerable<string> paths)
    {
        var candidates = new List<string>();
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Path.GetExtension(path).Equals(".spr", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 1, FileOptions.RandomAccess);
                if (TryReadLayout(input, out _)) candidates.Add(path);
            }
            catch (Exception ex) when (IsExpectedFileError(ex)) { }
        }
        return candidates;
    }

    public static SpriteConversionSummary ConvertExtractedCopies(IReadOnlyList<string> paths,
        IProgress<SpriteConversionProgress>? progress = null, CancellationToken cancellation = default)
    {
        int converted = 0, failed = 0;
        var errors = new List<(string Path, string Error)>();
        for (int i = 0; i < paths.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = paths[i];
            bool fileConverted = false;
            try
            {
                ConvertOne(path, i + 1, paths.Count, progress, cancellation);
                converted++;
                fileConverted = true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (IsExpectedFileError(ex))
            {
                failed++;
                errors.Add((path, ex.Message));
            }
            progress?.Report(new SpriteConversionProgress(path, i + 1, paths.Count,
                fileConverted ? 3 : 4, i + 1, paths.Count));
        }
        return new SpriteConversionSummary(paths.Count, converted, failed, errors);
    }

    private static void ConvertOne(string path, int fileIndex, int fileCount, IProgress<SpriteConversionProgress>? progress,
        CancellationToken cancellation)
    {
        path = Path.GetFullPath(path);
        string tempPath = path + ".csopak-spr-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                       bufferSize: 1, FileOptions.RandomAccess))
            {
                if (!TryReadLayout(source, out Layout? layout) || layout is null)
                    throw new InvalidDataException("The file is not a supported DDS-backed IDSP v3 sprite.");

                int maxFramePixels = layout.Frames.Max(frame => checked(frame.Width * frame.Height));
                int maxDegree = GetMaxDegree(maxFramePixels);
                var paletteHistogram = new Histogram();
                int analyzed = 0;
                object mergeLock = new();
                var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = maxDegree };

                Parallel.For(0, layout.Frames.Count, options, frameIndex =>
                {
                    Frame frame = layout.Frames[frameIndex];
                    byte[] rgba = DecodeFrame(source.SafeFileHandle, frame,
                        checked(frame.Width * frame.Height), cancellation);
                    var local = new Histogram();
                    int paddedWidth = frame.Width + (frame.Width & 1);
                    int paddedHeight = frame.Height + (frame.Height & 1);
                    for (int y = 0; y < paddedHeight; y++)
                    {
                        int sourceY = Math.Min(y, frame.Height - 1);
                        for (int x = 0; x < paddedWidth; x++)
                        {
                            int sourceX = Math.Min(x, frame.Width - 1);
                            int offset = (sourceY * frame.Width + sourceX) * 4;
                            var rgb = Composite(rgba, offset, false);
                            local.Add(rgb.R, rgb.G, rgb.B);
                            if (((y * paddedWidth + x) & 0x3FFF) == 0) cancellation.ThrowIfCancellationRequested();
                        }
                    }
                    lock (mergeLock)
                    {
                        foreach (int bin in local.ActiveBins)
                        {
                            paletteHistogram.Count[bin] += local.Count[bin];
                            paletteHistogram.Red[bin] += local.Red[bin];
                            paletteHistogram.Green[bin] += local.Green[bin];
                            paletteHistogram.Blue[bin] += local.Blue[bin];
                        }
                    }
                    int done = Interlocked.Increment(ref analyzed);
                    progress?.Report(new SpriteConversionProgress(path, fileIndex, fileCount, 1, done, layout.Frames.Count));
                });

                var palette = BuildPalette(paletteHistogram, 254);
                var search = new PaletteSearch(palette);
                WriteConvertedFile(path, tempPath, source.SafeFileHandle, layout,
                    palette, search, progress, cancellation, maxDegree, fileIndex, fileCount);
            }

            cancellation.ThrowIfCancellationRequested();
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static int GetMaxDegree(int pixelCount)
    {
        long pixelBytes = checked((long)pixelCount * 5); // RGBA decode plus indexed output.
        long perWorker = pixelBytes + 8L * 1024 * 1024; // local 5-bit RGB histogram and DXT blocks.
        int memoryLimited = (int)Math.Max(1, WorkingMemoryBudget / Math.Max(1, perWorker));
        return Math.Max(1, Math.Min(Environment.ProcessorCount, memoryLimited));
    }

    private static (byte R, byte G, byte B) Composite(byte[] rgba, int offset, bool blueKey)
    {
        double alpha = rgba[offset + 3] / 255.0;
        int r = (int)(rgba[offset] * alpha);
        int g = (int)(rgba[offset + 1] * alpha);
        int b = (int)(rgba[offset + 2] * alpha);
        if (r < 15 && g < 15 && b < 15) r = g = b = 0;
        // Для индексных режимов воспроизводим сведение RGB к синему ключу по исходной alpha.
        if (blueKey)
            return ((byte)(r * alpha), (byte)(g * alpha), (byte)(b * alpha + 255 * (1 - alpha)));
        return ((byte)r, (byte)g, (byte)b);
    }

    private static void WriteConvertedFile(string sourcePath, string tempPath, SafeFileHandle source,
        Layout layout, (byte R, byte G, byte B)[] palette, PaletteSearch search,
        IProgress<SpriteConversionProgress>? progress, CancellationToken cancellation,
        int maxDegree, int fileIndex, int fileCount)
    {
        long dataOffset = checked(SpriteHeaderSize + 2L + PaletteEntries * 3L);
        var outputFrames = new OutputFrame[layout.Frames.Count];
        long totalLength = dataOffset;
        int maxWidth = 0, maxHeight = 0;
        for (int i = 0; i < layout.Frames.Count; i++)
        {
            Frame frame = layout.Frames[i];
            int width = frame.Width + (frame.Width & 1);
            int height = frame.Height + (frame.Height & 1);
            int pixelCount = checked(width * height);
            outputFrames[i] = new OutputFrame(width, height, pixelCount, totalLength);
            totalLength = checked(totalLength + 20L + pixelCount);
            maxWidth = Math.Max(maxWidth, width);
            maxHeight = Math.Max(maxHeight, height);
        }
        using var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
            bufferSize: 1, FileOptions.RandomAccess);
        output.SetLength(totalLength);

        byte[] header = (byte[])layout.Header.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), maxWidth);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), maxHeight);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), layout.Frames.Count);
        bool blueKey = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12)) is 2 or 3;
        WriteAt(output.SafeFileHandle, header, 0);
        Span<byte> paletteSize = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(paletteSize, PaletteEntries);
        WriteAt(output.SafeFileHandle, paletteSize, SpriteHeaderSize);
        byte[] paletteData = new byte[PaletteEntries * 3];
        for (int i = 0; i < palette.Length; i++)
        {
            paletteData[i * 3] = palette[i].R;
            paletteData[i * 3 + 1] = palette[i].G;
            paletteData[i * 3 + 2] = palette[i].B;
        }

        WriteAt(output.SafeFileHandle, paletteData, SpriteHeaderSize + 2);

        int completed = 0;
        var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = maxDegree };
        Parallel.For(0, layout.Frames.Count, options, frameIndex =>
        {
            Frame frame = layout.Frames[frameIndex];
            OutputFrame outputFrame = outputFrames[frameIndex];
            byte[] rgba = DecodeFrame(source, frame, checked(frame.Width * frame.Height), cancellation);
            var indexed = new byte[outputFrame.PixelCount];
            for (int y = 0; y < outputFrame.Height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int x = 0; x < outputFrame.Width; x++)
                {
                    int offset = (Math.Min(y, frame.Height - 1) * frame.Width + Math.Min(x, frame.Width - 1)) * 4;
                    var rgb = Composite(rgba, offset, blueKey);
                    indexed[y * outputFrame.Width + x] = rgb == ((byte)0, (byte)0, (byte)0) ? (byte)0 :
                        blueKey && rgba[offset + 3] == 0 ? (byte)255 : search.Nearest(rgb.R, rgb.G, rgb.B);
                }
            }

            long frameOffset = outputFrame.Offset;
            byte[] frameHeader = new byte[20];
            BinaryPrimitives.WriteInt32LittleEndian(frameHeader, 0); // SPR_SINGLE
            BinaryPrimitives.WriteInt32LittleEndian(frameHeader.AsSpan(4), -outputFrame.Width / 2);
            BinaryPrimitives.WriteInt32LittleEndian(frameHeader.AsSpan(8), outputFrame.Height / 2);
            BinaryPrimitives.WriteInt32LittleEndian(frameHeader.AsSpan(12), outputFrame.Width);
            BinaryPrimitives.WriteInt32LittleEndian(frameHeader.AsSpan(16), outputFrame.Height);
            WriteAt(output.SafeFileHandle, frameHeader, frameOffset);
            WriteAt(output.SafeFileHandle, indexed, frameOffset + 20);
            int done = Interlocked.Increment(ref completed);
            progress?.Report(new SpriteConversionProgress(sourcePath, fileIndex, fileCount, 2, done, layout.Frames.Count));
        });
        output.Flush(flushToDisk: true);
    }

    private static byte[] DecodeFrame(SafeFileHandle handle, Frame frame, int pixelCount, CancellationToken cancellation)
    {
        var compressed = new byte[frame.CompressedSize];
        ReadAt(handle, compressed, frame.DataOffset);
        var rgba = new byte[checked(pixelCount * 4)];
        int blockBytes = frame.Format == DxtFormat.Dxt1 ? 8 : 16;
        int blocksWide = (frame.Width + 3) / 4;
        int blocksHigh = (frame.Height + 3) / 4;
        int dataOffset = 0;
        for (int blockY = 0; blockY < blocksHigh; blockY++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int blockX = 0; blockX < blocksWide; blockX++)
            {
                DecodeBlock(compressed, dataOffset, rgba, frame.Width, frame.Height,
                    blockX * 4, blockY * 4, frame.Format);
                dataOffset += blockBytes;
            }
        }
        return rgba;
    }

    private static void DecodeBlock(byte[] data, int offset, byte[] rgba, int width, int height,
        int blockX, int blockY, DxtFormat format)
    {
        int colorOffset = offset;
        Span<byte> alphaTable = stackalloc byte[8];
        ulong alphaIndices = 0;
        if (format == DxtFormat.Dxt5)
        {
            byte a0 = data[offset], a1 = data[offset + 1];
            for (int i = 0; i < 6; i++) alphaIndices |= (ulong)data[offset + 2 + i] << (i * 8);
            alphaTable[0] = a0; alphaTable[1] = a1;
            if (a0 > a1)
                for (int i = 1; i <= 6; i++) alphaTable[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
            else
            {
                for (int i = 1; i <= 4; i++) alphaTable[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5);
                alphaTable[6] = 0; alphaTable[7] = 255;
            }
            colorOffset += 8;
        }
        else if (format == DxtFormat.Dxt3) colorOffset += 8;

        ushort c0 = (ushort)(data[colorOffset] | data[colorOffset + 1] << 8);
        ushort c1 = (ushort)(data[colorOffset + 2] | data[colorOffset + 3] << 8);
        uint colorIndices = (uint)(data[colorOffset + 4] | data[colorOffset + 5] << 8 |
                                   data[colorOffset + 6] << 16 | data[colorOffset + 7] << 24);
        var colors = new (byte R, byte G, byte B)[4];
        colors[0] = Unpack565(c0); colors[1] = Unpack565(c1);
        bool dxt1Alpha = format == DxtFormat.Dxt1 && c0 <= c1;
        colors[2] = dxt1Alpha ? Mix(colors[0], colors[1], 1, 1, 2) : Mix(colors[0], colors[1], 2, 1, 3);
        colors[3] = dxt1Alpha ? ((byte)0, (byte)0, (byte)0) : Mix(colors[0], colors[1], 1, 2, 3);

        for (int y = 0; y < 4; y++)
        {
            int py = blockY + y;
            if (py >= height) continue;
            for (int x = 0; x < 4; x++)
            {
                int px = blockX + x;
                if (px >= width) continue;
                int texel = y * 4 + x;
                int colorIndex = (int)(colorIndices >> (2 * texel) & 3);
                byte alpha = format switch
                {
                    DxtFormat.Dxt5 => alphaTable[(int)(alphaIndices >> (3 * texel) & 7)],
                    DxtFormat.Dxt3 => (byte)(((data[offset + texel / 2] >> (4 * (texel % 2))) & 15) * 17),
                    _ => dxt1Alpha && colorIndex == 3 ? (byte)0 : (byte)255
                };
                int target = (py * width + px) * 4;
                rgba[target] = colors[colorIndex].R;
                rgba[target + 1] = colors[colorIndex].G;
                rgba[target + 2] = colors[colorIndex].B;
                rgba[target + 3] = alpha;
            }
        }
    }

    private static (byte R, byte G, byte B) Unpack565(ushort value)
    {
        int r = value >> 11 & 31, g = value >> 5 & 63, b = value & 31;
        return ((byte)((r << 3) | (r >> 2)), (byte)((g << 2) | (g >> 4)), (byte)((b << 3) | (b >> 2)));
    }

    private static (byte R, byte G, byte B) Mix((byte R, byte G, byte B) a,
        (byte R, byte G, byte B) b, int weightA, int weightB, int total) =>
        ((byte)((a.R * weightA + b.R * weightB) / total),
         (byte)((a.G * weightA + b.G * weightB) / total),
         (byte)((a.B * weightA + b.B * weightB) / total));

    private static bool TryReadLayout(FileStream stream, out Layout? layout)
    {
        layout = null;
        if (stream.Length < SpriteHeaderSize) return false;
        byte[] header = new byte[SpriteHeaderSize];
        ReadAt(stream.SafeFileHandle, header, 0);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x50534449 ||
            BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4)) != 3) return false;
        int declaredFrames = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(28));
        if (declaredFrames < 0 || declaredFrames > MaxFrameCount) return false;

        var frames = new List<Frame>(Math.Min(declaredFrames, 4096));
        long position = SpriteHeaderSize;
        while (position < stream.Length && frames.Count < MaxFrameCount)
        {
            long ddsOffset = FindNextDds(stream.SafeFileHandle, position, stream.Length);
            if (ddsOffset < 0) break;
            if (ddsOffset > stream.Length - DdsHeaderSize) return false;

            byte[] dds = new byte[DdsHeaderSize];
            ReadAt(stream.SafeFileHandle, dds, ddsOffset);
            if (BinaryPrimitives.ReadUInt32LittleEndian(dds) != 0x20534444 ||
                BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(4)) != 124 ||
                BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(76)) != 32) return false;

            int width = BinaryPrimitives.ReadInt32LittleEndian(dds.AsSpan(16));
            int height = BinaryPrimitives.ReadInt32LittleEndian(dds.AsSpan(12));
            if (width is < 1 or > MaxDimension || height is < 1 or > MaxDimension ||
                (long)width * height > MaxFramePixels) return false;

            string fourCc = System.Text.Encoding.ASCII.GetString(dds, 84, 4);
            int dataHeaderSize = DdsHeaderSize;
            DxtFormat format = fourCc switch
            {
                "DXT1" => DxtFormat.Dxt1,
                "DXT3" => DxtFormat.Dxt3,
                "DXT5" => DxtFormat.Dxt5,
                "DX10" => ReadDx10Format(stream.SafeFileHandle, ddsOffset, stream.Length, ref dataHeaderSize),
                _ => (DxtFormat)(-1)
            };
            if ((int)format < 0) return false;

            int mipCount = Math.Max(1, BinaryPrimitives.ReadInt32LittleEndian(dds.AsSpan(28)));
            if (mipCount > 32) return false;
            int blockSize = format == DxtFormat.Dxt1 ? 8 : 16;
            long topSize = BlockDataSize(width, height, blockSize);
            long totalSize = 0;
            int mipWidth = width, mipHeight = height;
            for (int mip = 0; mip < mipCount; mip++)
            {
                long mipSize = BlockDataSize(mipWidth, mipHeight, blockSize);
                totalSize = checked(totalSize + mipSize);
                mipWidth = Math.Max(1, mipWidth / 2);
                mipHeight = Math.Max(1, mipHeight / 2);
            }
            long dataOffset = checked(ddsOffset + dataHeaderSize);
            long nextPosition = checked(dataOffset + totalSize);
            if (nextPosition > stream.Length || topSize > int.MaxValue) return false;
            frames.Add(new Frame(dataOffset, checked((int)topSize), width, height, format));
            position = nextPosition;
        }
        if (frames.Count == 0 || (frames.Count >= MaxFrameCount && position < stream.Length)) return false;
        layout = new Layout(header, frames);
        return true;
    }

    private static DxtFormat ReadDx10Format(SafeFileHandle handle, long ddsOffset, long fileLength,
        ref int dataHeaderSize)
    {
        if (ddsOffset > fileLength - DdsHeaderSize - Dx10HeaderSize) return (DxtFormat)(-1);
        byte[] dx10 = new byte[Dx10HeaderSize];
        ReadAt(handle, dx10, ddsOffset + DdsHeaderSize);
        dataHeaderSize += Dx10HeaderSize;
        return BinaryPrimitives.ReadUInt32LittleEndian(dx10) switch
        {
            71 or 72 => DxtFormat.Dxt1,
            74 or 75 => DxtFormat.Dxt3,
            77 or 78 => DxtFormat.Dxt5,
            _ => (DxtFormat)(-1)
        };
    }

    private static long FindNextDds(SafeFileHandle handle, long start, long fileLength)
    {
        const int chunkSize = 1024 * 1024;
        byte[] buffer = new byte[chunkSize + 3];
        long position = start;
        int carry = 0;
        while (position < fileLength)
        {
            int requested = (int)Math.Min(chunkSize, fileLength - position);
            int read = RandomAccess.Read(handle, buffer.AsSpan(carry, requested), position);
            if (read == 0) break;
            int available = carry + read;
            for (int i = 0; i <= available - 4; i++)
            {
                if (buffer[i] == (byte)'D' && buffer[i + 1] == (byte)'D' &&
                    buffer[i + 2] == (byte)'S' && buffer[i + 3] == (byte)' ')
                    return position - carry + i;
            }
            carry = Math.Min(3, available);
            Buffer.BlockCopy(buffer, available - carry, buffer, 0, carry);
            position += read;
        }
        return -1;
    }

    private static long BlockDataSize(int width, int height, int blockSize) =>
        checked((long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * blockSize);

    private static void ReadAt(SafeFileHandle handle, byte[] buffer, long offset) => ReadAt(handle, buffer.AsSpan(), offset);

    private static void ReadAt(SafeFileHandle handle, Span<byte> buffer, long offset)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int count = RandomAccess.Read(handle, buffer[read..], offset + read);
            if (count == 0) throw new EndOfStreamException("Unexpected end of sprite data.");
            read += count;
        }
    }

    private static void WriteAt(SafeFileHandle handle, byte[] buffer, long offset) =>
        RandomAccess.Write(handle, buffer, offset);
    private static void WriteAt(SafeFileHandle handle, ReadOnlySpan<byte> buffer, long offset) =>
        RandomAccess.Write(handle, buffer, offset);

    private static bool IsExpectedFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException or
            ArgumentException or NotSupportedException or System.Security.SecurityException;
}
