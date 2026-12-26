using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace Csopak.Wpf.Services;

public enum ModelDecryptStatus { Decrypted, NotEncrypted, InvalidModel, Failed }
public sealed record ModelDecryptSummary(int Found, int Decrypted, int Skipped, int Failed);
public sealed record ModelDecryptProgress(int FileIndex, int FileCount, int Completed, string Path, string Stage, long Sequence);

/// <summary>Safely detects CSO-encrypted GoldSrc models and decrypts extracted copies only.</summary>
public static class CsoModelDecryptor
{
    private static readonly byte[] Key20 = Convert.FromHexString("32A621E0AB6BF42C93C6F196FB387568BA701386E0B371F4E39B07220CFE883A");
    private static readonly byte[] Key21 = Convert.FromHexString("227A196F7B867DE08CC6F196FB387568887A788678866770D991073A1474FE22");
    private const int MaxModelLength = int.MaxValue;

    public static IReadOnlyList<string> FindEncryptedModels(IEnumerable<string> extractedPaths) => extractedPaths
        .Where(path => Path.GetExtension(path).Equals(".mdl", StringComparison.OrdinalIgnoreCase))
        .Where(IsEncryptedModel)
        .ToArray();

    public static bool IsEncryptedModel(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[76];
            if (stream.Length < 244 || stream.Length > MaxModelLength || stream.Read(header) != header.Length) return false;
            return BinaryPrimitives.ReadInt32LittleEndian(header) == 0x54534449 &&
                   BinaryPrimitives.ReadInt32LittleEndian(header[4..]) is 20 or 21 &&
                   BinaryPrimitives.ReadInt32LittleEndian(header[72..]) >= stream.Length;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static ModelDecryptSummary DecryptFiles(IReadOnlyList<string> paths,
        IProgress<ModelDecryptProgress>? progress = null, CancellationToken cancellation = default)
    {
        string[] files = paths.ToArray();
        int decrypted = 0, skipped = 0, failed = 0, completed = 0;
        long sequence = 0;
        long[] lengths = files.Select(path =>
        {
            try { return new FileInfo(path).Length; }
            catch { return 0L; }
        }).ToArray();
        long totalBytes = lengths.Aggregate(0L, (sum, length) => sum > long.MaxValue - length ? long.MaxValue : sum + length);
        long largest = lengths.DefaultIfEmpty().Max();
        int processors = Math.Min(Environment.ProcessorCount, 8);
        int desiredWorkers = files.Length >= 4 || totalBytes >= 64L * 1024 * 1024
            ? Math.Min(processors, files.Length) : 1;
        long perWorker = Math.Max(16L * 1024 * 1024, Math.Min(long.MaxValue / 2, largest) * 2 + 8L * 1024 * 1024);
        int memoryWorkers = (int)Math.Clamp((512L * 1024 * 1024) / perWorker, 1, 8);
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(desiredWorkers, memoryWorkers)) };

        void Report(int index, string stage) => progress?.Report(new ModelDecryptProgress(index + 1, files.Length,
            Volatile.Read(ref completed), files[index], stage, Interlocked.Increment(ref sequence)));

        Parallel.For(0, files.Length, options, i =>
        {
            if (cancellation.IsCancellationRequested) return;
            string path = files[i];
            string outcome = "Skipped";
            try
            {
                cancellation.ThrowIfCancellationRequested();
                Report(i, "Copying extracted model to a temporary file");
                string temp = path + ".csopak-" + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(path, temp, overwrite: false);
                    int version = ReadVersion(temp);
                    var status = DecryptFile(temp, cancellation, stage => Report(i, stage));
                    cancellation.ThrowIfCancellationRequested();
                    switch (status)
                    {
                        case ModelDecryptStatus.Decrypted:
                            File.Move(temp, path, overwrite: true);
                            Interlocked.Increment(ref decrypted);
                            outcome = $"Decrypted GoldSrc v{version} model to v10";
                            break;
                        case ModelDecryptStatus.NotEncrypted:
                            Interlocked.Increment(ref skipped);
                            outcome = "Skipped (model is not encrypted)";
                            break;
                        default:
                            Interlocked.Increment(ref failed);
                            outcome = "Failed (invalid model structure)";
                            break;
                    }
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (OperationCanceledException)
            {
                progress?.Report(new ModelDecryptProgress(i + 1, files.Length, Volatile.Read(ref completed), path,
                    "Stopped (cancellation requested)", Interlocked.Increment(ref sequence)));
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
            {
                Interlocked.Increment(ref failed);
                outcome = $"Failed: {ex.Message}";
            }
            int done = Interlocked.Increment(ref completed);
            progress?.Report(new ModelDecryptProgress(i + 1, files.Length, done, path, outcome,
                Interlocked.Increment(ref sequence)));
        });
        return new ModelDecryptSummary(files.Length, decrypted, skipped, failed);
    }

    private static int ReadVersion(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> version = stackalloc byte[4];
        stream.Position = 4;
        stream.ReadExactly(version);
        return BinaryPrimitives.ReadInt32LittleEndian(version);
    }

    private static ModelDecryptStatus DecryptFile(string path, CancellationToken cancellation, Action<string>? progress = null)
    {
        cancellation.ThrowIfCancellationRequested();
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 244 || BinaryPrimitives.ReadInt32LittleEndian(bytes) != 0x54534449)
            return ModelDecryptStatus.InvalidModel;
        int version = ReadInt(bytes, 4);
        if (version is not (20 or 21)) return ModelDecryptStatus.NotEncrypted;
        if (ReadInt(bytes, 72) < bytes.Length) return ModelDecryptStatus.InvalidModel;
        byte[] key = version == 20 ? Key20 : Key21;
        progress?.Invoke("Validating model tables");
        TransformModelBlocks(bytes, key, cancellation, progress);
        ValidateGeometry(bytes, cancellation);
        cancellation.ThrowIfCancellationRequested();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 10);
        int restored = GoldSrcTextureProcessor.RestoreKnownPalettes(bytes, cancellation);
        if (restored > 0) progress?.Invoke($"Restored RGB palettes: {restored}");
        progress?.Invoke("Writing decrypted version 10 model");
        string temp = path + ".write-" + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, bytes); cancellation.ThrowIfCancellationRequested(); File.Move(temp, path, overwrite: true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return ModelDecryptStatus.Decrypted;
    }

    // Models are independent jobs. Bound workers by file count, aggregate workload, and
    // an estimated memory ceiling because each worker materializes a model byte array.

    private static void TransformModelBlocks(byte[] data, byte[] key, CancellationToken cancellation, Action<string>? progress)
    {
        using var ice = new IceCipher(key);
        int textureCount = ReadInt(data, 180), textureIndex = ReadInt(data, 184);
        ValidateTable(textureCount, textureIndex, 80, data.Length);
        for (int i = 0; i < textureCount; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            progress?.Invoke($"Decrypting texture data ({i + 1}/{textureCount})");
            int entry = checked(textureIndex + i * 80);
            int width = ReadInt(data, entry + 68), height = ReadInt(data, entry + 72), offset = ReadInt(data, entry + 76);
            if (width < 0 || height < 0 || offset < 0) continue;
            long length = checked((long)width * height + 768);
            ValidateRange(offset, length, data.Length);
            TransformChunks(ice, data, offset, checked((int)length), cancellation);
            if (GoldSrcTextureProcessor.RepairScarPalette(data.AsSpan(offset, (int)length), width, height))
                progress?.Invoke("Restored CSO_Scar.bmp palette");
        }

        int bodyCount = ReadInt(data, 204), bodyIndex = ReadInt(data, 208);
        ValidateTable(bodyCount, bodyIndex, 76, data.Length);
        for (int i = 0; i < bodyCount; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            int body = checked(bodyIndex + i * 76);
            int models = ReadInt(data, body + 64), modelIndex = ReadInt(data, body + 72);
            ValidateTable(models, modelIndex, 112, data.Length);
            for (int j = 0; j < models; j++)
            {
                cancellation.ThrowIfCancellationRequested();
                progress?.Invoke($"Decrypting geometry data ({j + 1}/{models})");
                int model = checked(modelIndex + j * 112);
                int vertices = ReadInt(data, model + 80), vertexIndex = ReadInt(data, model + 88);
                if (vertices < 0 || vertexIndex < 0) continue;
                long length = checked((long)vertices * 12);
                ValidateRange(vertexIndex, length, data.Length);
                TransformVertexBlocks(ice, data, vertexIndex, (int)length, cancellation);
            }
        }
    }

    private static void TransformVertexBlocks(IceCipher cipher, byte[] data, int offset, int length, CancellationToken cancellation)
    {
        // Normals and meshes may immediately follow the vertices. Never pad
        // the final block with bytes from adjacent tables.
        int end = offset + (length & ~7);
        for (int pos = offset; pos < end;)
        {
            cancellation.ThrowIfCancellationRequested();
            int count = Math.Min(1024, end - pos);
            cipher.Transform(data, pos, count);
            pos += count;
            if (CoordinatesPlausible(data, offset, length)) return;
        }
    }

    private static bool CoordinatesPlausible(byte[] data, int offset, int length)
    {
        for (int pos = offset; pos < offset + length; pos += 12)
            if (CoordinateScore(data.AsSpan(pos, 12)) != 3) return false;
        return true;
    }

    private static int FindEncryptedPrefixEnd(IceCipher cipher, byte[] data, int offset, int end, CancellationToken cancellation)
    {
        // Probe each vertex with a fresh copy. A plaintext run is accepted only
        // when both the original and the ICE candidate are plausible; this avoids
        // stopping on random finite floats inside encrypted bytes.
        int plainRun = 0;
        for (int vertex = offset; vertex + 12 <= end; vertex += 12)
        {
            cancellation.ThrowIfCancellationRequested();
            byte[] candidate = data.AsSpan(vertex, 12).ToArray();
            byte[] decoded = candidate.ToArray();
            cipher.Transform(decoded, 0, 8);
            int originalScore = CoordinateScore(candidate);
            int decodedScore = CoordinateScore(decoded);
            if (originalScore == 3 && decodedScore < 2)
            {
                if (++plainRun >= 8) return vertex - plainRun * 12;
            }
            else plainRun = 0;
        }
        return end;
    }

    private static int CoordinateScore(ReadOnlySpan<byte> bytes)
    {
        int score = 0;
        for (int i = 0; i + 4 <= bytes.Length; i += 4)
        {
            float value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes[i..]));
            if (float.IsFinite(value) && Math.Abs(value) <= 1000f) score++;
        }
        return score;
    }

    private static void TransformChunks(IceCipher cipher, byte[] data, int offset, int length, CancellationToken cancellation)
    {
        int remaining = length;
        while (remaining > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            int count = Math.Min(1024, remaining);
            count &= ~7;
            if (count == 0) return;
            cipher.Transform(data, offset, count);
            offset += count;
            remaining -= count;
        }
    }

    private static int ReadInt(byte[] bytes, int offset)
    {
        if (offset < 0 || offset > bytes.Length - 4) throw new InvalidDataException("Truncated model structure.");
        return BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, 4));
    }

    private static void ValidateGeometry(byte[] data, CancellationToken cancellation)
    {
        int bodyCount = ReadInt(data, 204), bodyIndex = ReadInt(data, 208);
        ValidateTable(bodyCount, bodyIndex, 76, data.Length);
        for (int i = 0; i < bodyCount; i++)
        {
            int body = bodyIndex + i * 76;
            int models = ReadInt(data, body + 64), modelIndex = ReadInt(data, body + 72);
            ValidateTable(models, modelIndex, 112, data.Length);
            for (int j = 0; j < models; j++)
            {
                int model = modelIndex + j * 112;
                int count = ReadInt(data, model + 80), offset = ReadInt(data, model + 88);
                if (count < 0) throw new InvalidDataException("Invalid model vertex count.");
                ValidateRange(offset, (long)count * 12, data.Length);
                for (int p = offset; p < offset + count * 12; p += 12)
                    if (CoordinateScore(data.AsSpan(p, 12)) != 3)
                        throw new InvalidDataException("Decrypted model contains invalid vertex coordinates.");

                int normals = ReadInt(data, model + 92), normalOffset = ReadInt(data, model + 100);
                ValidateTable(normals, normalOffset, 12, data.Length);
                HashSet<int>? surfaceNormals = null;
                for (int n = 0; n < normals; n++)
                {
                    int p = normalOffset + n * 12;
                    double x = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p));
                    double y = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p + 4));
                    double z = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p + 8));
                    double lengthSquared = x * x + y * y + z * z;
                    if (lengthSquared == 0)
                    {
                        surfaceNormals ??= GoldSrcModelSplitter.UsedSurfaceNormals(data, model, cancellation);
                        if (!surfaceNormals.Contains(n)) continue;
                    }
                    if (!(lengthSquared >= 0.99 * 0.99 && lengthSquared <= 1.01 * 1.01))
                        throw new InvalidDataException($"Invalid normal {n} in body {i}, model {j} at offset {p}.");
                }
            }
        }
    }
    private static void ValidateTable(int count, int offset, int stride, int length)
    {
        if (count < 0 || count > 1_000_000) throw new InvalidDataException("Invalid model table count.");
        if (count == 0) return;
        ValidateRange(offset, checked((long)count * stride), length);
    }
    private static void ValidateRange(int offset, long count, int length)
    {
        if (offset < 0 || count < 0 || (long)offset + count > length)
            throw new InvalidDataException("Model data points outside the file.");
    }
}

// ICE (level 4) block transform used by NARTools for CSO model versions 20/21.
// Implementation details follow Da_FileServer's GPL-3.0-or-later NARTools Ice.cs.
internal sealed class IceCipher : IDisposable
{
    private static readonly int[,] SMod = { {333,313,505,369}, {379,375,319,391}, {361,445,451,397}, {397,425,395,505} };
    private static readonly int[,] SXor = { {0x83,0x85,0x9b,0xcd}, {0xcc,0xa7,0xad,0x41}, {0x4b,0x2e,0xd4,0x33}, {0xea,0xcb,0x2e,0x04} };
    private static readonly uint[] PBox = { 0x00000001,0x00000080,0x00000400,0x00002000,0x00080000,0x00200000,0x01000000,0x40000000,0x00000008,0x00000020,0x00000100,0x00004000,0x00010000,0x00800000,0x04000000,0x20000000,0x00000004,0x00000010,0x00000200,0x00008000,0x00020000,0x00400000,0x08000000,0x10000000,0x00000002,0x00000040,0x00000800,0x00001000,0x00040000,0x00100000,0x02000000,0x80000000 };
    private static readonly int[] Rotation = {0,1,2,3,2,1,3,0,1,3,2,0,3,1,0,2};
    private static readonly uint[,] SBox = BuildSBox();
    private readonly uint[,] schedule = new uint[64, 3];

    public IceCipher(byte[] key)
    {
        if (key.Length != 32) throw new ArgumentException("ICE level 4 needs a 32-byte key.", nameof(key));
        var builder = new ushort[4];
        for (int block = 0; block < 4; block++)
        {
            for (int j = 0; j < 4; j++) builder[3 - j] = (ushort)((key[block * 8 + j * 2] << 8) | key[block * 8 + j * 2 + 1]);
            BuildSchedule(builder, block * 8, 0);
            BuildSchedule(builder, 56 - block * 8, 8);
        }
    }

    public void Transform(byte[] data, int offset, int count)
    {
        for (int pos = offset; pos < offset + count; pos += 8)
        {
            uint l = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
            uint r = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 4, 4));
            for (int i = 63; i > 0; i -= 2) { l ^= Round(r, i); r ^= Round(l, i - 1); }
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(pos, 4), r);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(pos + 4, 4), l);
        }
    }

    private void BuildSchedule(ushort[] builder, int start, int rotationOffset)
    {
        for (int i = 0; i < 8; i++)
        {
            int rot = Rotation[rotationOffset + i], row = start + i;
            for (int j = 0; j < 15; j++)
                for (int k = 0; k < 4; k++)
                {
                    int slot = (rot + k) & 3;
                    ushort bit = (ushort)(builder[slot] & 1);
                    schedule[row, j % 3] = (schedule[row, j % 3] << 1) | bit;
                    builder[slot] = (ushort)((builder[slot] >> 1) | ((bit ^ 1) << 15));
                }
        }
    }

    private uint Round(uint value, int row)
    {
        uint tl = ((value >> 16) & 0x3ff) | (((value >> 14) | (value << 18)) & 0xffc00);
        uint tr = (value & 0x3ff) | ((value << 2) & 0xffc00);
        uint al = schedule[row, 2] & (tl ^ tr), ar = al ^ tr;
        al ^= tl ^ schedule[row, 0]; ar ^= schedule[row, 1];
        return SBox[0, al >> 10] | SBox[1, al & 0x3ff] | SBox[2, ar >> 10] | SBox[3, ar & 0x3ff];
    }

    private static uint[,] BuildSBox()
    {
        var box = new uint[4, 1024];
        for (int i = 0; i < 1024; i++)
        {
            int col = (i >> 1) & 255, row = (i & 1) | ((i & 0x200) >> 8);
            box[0, i] = Permute(Exp7((uint)(col ^ SXor[0, row]), (uint)SMod[0, row]) << 24);
            box[1, i] = Permute(Exp7((uint)(col ^ SXor[1, row]), (uint)SMod[1, row]) << 16);
            box[2, i] = Permute(Exp7((uint)(col ^ SXor[2, row]), (uint)SMod[2, row]) << 8);
            box[3, i] = Permute(Exp7((uint)(col ^ SXor[3, row]), (uint)SMod[3, row]));
        }
        return box;
    }
    private static uint Multiply(uint a, uint b, uint m)
    {
        uint result = 0;
        while (b != 0) { if ((b & 1) != 0) result ^= a; a <<= 1; b >>= 1; if (a >= 256) a ^= m; }
        return result;
    }
    private static uint Exp7(uint b, uint m)
    {
        if (b == 0) return 0;
        uint x = Multiply(b, b, m); x = Multiply(b, x, m); x = Multiply(x, x, m); return Multiply(b, x, m);
    }
    private static uint Permute(uint value)
    {
        uint result = 0; int bit = 0;
        while (value != 0) { if ((value & 1) != 0) result |= PBox[bit]; bit++; value >>= 1; }
        return result;
    }
    public void Dispose() => Array.Clear(schedule);
}
