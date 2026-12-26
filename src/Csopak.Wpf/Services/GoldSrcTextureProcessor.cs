using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Csopak.Wpf.Services;

public sealed record ModelTextureInfo(int Entry, string Name, int Flags, int Width, int Height)
{
    public bool IsPlaceholder => Width == 4 && Height == 1;
    public bool NeedsAdditive => GoldSrcTextureProcessor.IsAdditiveName(Name) && (Flags & 32) == 0;
}

public sealed record ModelTextureProcessResult(int Replaced, int Missing, int FlagsAssigned, bool Changed);

public static class GoldSrcTextureProcessor
{
    private const int MaximumModelBytes = 256 * 1024 * 1024;
    private sealed record PaletteRepair(int Width, int Height, int Offset, byte[] Colors);
    private static readonly Lazy<Dictionary<(int, int), Dictionary<string, PaletteRepair>>> Repairs = new(LoadRepairs);

    private static Dictionary<(int, int), Dictionary<string, PaletteRepair>> LoadRepairs()
    {
        using var stream = typeof(GoldSrcTextureProcessor).Assembly.GetManifestResourceStream("Csopak.Wpf.PaletteRepairs.json")
            ?? throw new InvalidDataException("Missing RGB palette catalog.");
        var catalog = JsonSerializer.Deserialize<Dictionary<string, PaletteRepair>>(stream)
            ?? throw new InvalidDataException("Invalid RGB palette catalog.");
        return catalog.GroupBy(pair => (pair.Value.Width, pair.Value.Height))
            .ToDictionary(group => group.Key, group => group.ToDictionary(pair => pair.Key, pair => pair.Value));
    }

    // The converter already validated the texture table and ranges. Match the entire block,
    // including the original palette, to leave valid textures and custom skins untouched.
    internal static int RestoreKnownPalettes(byte[] data, CancellationToken cancellation)
    {
        int count = Read(data, 180), table = Read(data, 184), restored = 0;
        for (int i = 0; i < count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            int entry = checked(table + i * 80);
            int width = Read(data, entry + 68), height = Read(data, entry + 72);
            if (!Repairs.Value.TryGetValue((width, height), out var candidates)) continue;
            int offset = Read(data, entry + 76);
            if (offset < 0) continue;
            var texture = data.AsSpan(offset, checked(width * height + 768));
            string hash = Convert.ToHexString(SHA256.HashData(texture));
            if (!candidates.TryGetValue(hash, out var repair)) continue;
            repair.Colors.CopyTo(texture[^768..].Slice(repair.Offset, repair.Colors.Length));
            restored++;
        }
        return restored;
    }

    internal static bool RepairScarPalette(Span<byte> texture, int width, int height)
    {
        // Both SCAR models share the same pixels and damaged palette. Check the whole
        // block to avoid recoloring another variant or a custom skin.
        if (width != 252 || height != 253 || texture.Length != width * height + 768) return false;
        const string damaged = "0756A94659E0DB0D019699718ECBD2C5B1F16E95161F63B8206CF0EC0BC2F26A";
        if (Convert.ToHexString(SHA256.HashData(texture)) != damaged) return false;

        // Colors 252–254 match CSO_Scar.bmp in both v10 models from dstrike.nar.
        texture[^12..^9].Fill(10);
        texture[^9..^6].Fill(6);
        texture[^6..^3].Fill(2);
        return true;
    }

    public static bool IsAdditiveName(string name)
    {
        if (name.StartsWith('#'))
        {
            int index = 1;
            while (index < name.Length && char.IsAsciiDigit(name[index])) index++;
            name = name[index..];
        }
        return name.StartsWith("$0a", StringComparison.OrdinalIgnoreCase) || name.StartsWith("$0b", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<ModelTextureInfo> Inspect(string path) => ReadTextures(ReadModel(path));

    private static byte[] ReadModel(string path)
    {
        if (new FileInfo(path).Length > MaximumModelBytes) throw new InvalidDataException("Model exceeds the processing memory limit.");
        return File.ReadAllBytes(path);
    }

    private static List<ModelTextureInfo> ReadTextures(byte[] data)
    {
        Need(data, 0, 244);
        if (!data.AsSpan(0, 4).SequenceEqual("IDST"u8) || Read(data, 4) != 10 || Read(data, 72) != data.Length)
            throw new InvalidDataException("Texture processing requires a valid GoldSrc v10 model.");
        int count = Read(data, 180), table = Read(data, 184);
        if (count < 0 || count > 4096) throw new InvalidDataException("Invalid model texture count.");
        if (count > 0 && table < 244) throw new InvalidDataException("Invalid model texture table.");
        Need(data, table, checked(count * 80));
        var result = new List<ModelTextureInfo>(count);
        for (int i = 0; i < count; i++)
        {
            int entry = table + i * 80;
            int width = Read(data, entry + 68), height = Read(data, entry + 72);
            if (width <= 0 || height <= 0 || width > 8192 || height > 8192)
                throw new InvalidDataException("Invalid model texture dimensions.");
            int offset = Read(data, entry + 76);
            if (offset < table + count * 80) throw new InvalidDataException("Texture payload overlaps the model texture table.");
            Need(data, offset, checked(width * height + 768));
            var bytes = data.AsSpan(entry, 64);
            int end = bytes.IndexOf((byte)0);
            if (end < 0) throw new InvalidDataException("Unterminated model texture name.");
            result.Add(new(entry, Encoding.Latin1.GetString(bytes[..end]), Read(data, entry + 64), width, height));
        }
        int refs = Read(data, 192), families = Read(data, 196), skinTable = Read(data, 200);
        if (refs < 0 || families < 0) throw new InvalidDataException("Invalid model skin table.");
        int skinBytes = checked(refs * families * 2);
        Need(data, skinTable, skinBytes);
        for (int p = skinTable; p < skinTable + skinBytes; p += 2)
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p, 2)) >= count)
                throw new InvalidDataException("Invalid model skin reference.");
        // Models with an external T.mdl file have no embedded material table.
        if (count == 0 && table == 0 && refs == 0 && families == 0 && skinTable == 0)
            return result;
        ValidateGeometry(data, table, count * 80);
        return result;
    }

    private static void ValidateGeometry(byte[] data, int textureTable, int textureTableBytes)
    {
        void Section(int offset, int count, int stride)
        {
            if (count < 0 || count > 1_000_000) throw new InvalidDataException("Invalid model section count.");
            int size = checked(count * stride);
            Need(data, offset, size);
            if (size > 0 && offset < textureTable + textureTableBytes && textureTable < offset + size)
                throw new InvalidDataException("Model geometry overlaps the texture table.");
        }
        int bones = Read(data, 140), boneTable = Read(data, 144);
        Section(boneTable, bones, 112);
        Section(Read(data, 152), Read(data, 148), 24);
        Section(Read(data, 160), Read(data, 156), 32);
        Section(Read(data, 168), Read(data, 164), 176);
        int bodies = Read(data, 204), bodyTable = Read(data, 208);
        Section(bodyTable, bodies, 76);
        for (int b = 0; b < bodies; b++)
        {
            int body = bodyTable + b * 76, models = Read(data, body + 64), modelTable = Read(data, body + 72);
            Section(modelTable, models, 112);
            for (int m = 0; m < models; m++)
            {
                int model = modelTable + m * 112;
                int vertices = Read(data, model + 80), normals = Read(data, model + 92);
                Section(Read(data, model + 84), vertices, 1);
                Section(Read(data, model + 88), vertices, 12);
                Section(Read(data, model + 96), normals, 1);
                Section(Read(data, model + 100), normals, 12);
                int meshes = Read(data, model + 72), meshTable = Read(data, model + 76);
                Section(meshTable, meshes, 20);
                for (int s = 0; s < meshes; s++)
                {
                    int mesh = meshTable + s * 20, cursor = Read(data, mesh + 4);
                    int skin = Read(data, mesh + 8);
                    if (skin < 0 || skin >= Read(data, 192)) throw new InvalidDataException("Invalid mesh skin reference.");
                    long corners = 0;
                    while (true)
                    {
                        Section(cursor, 1, 2);
                        int count = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(cursor, 2));
                        cursor += 2;
                        if (count == 0) break;
                        count = Math.Abs(count);
                        if (count < 3 || (corners += count) > 3_000_000) throw new InvalidDataException("Invalid triangle command stream.");
                        Section(cursor, count, 8);
                        for (int c = 0; c < count; c++)
                        {
                            int vertex = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(cursor + c * 8, 2));
                            int normal = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(cursor + c * 8 + 2, 2));
                            if (vertex < 0 || vertex >= vertices || normal < 0 || normal >= normals)
                                throw new InvalidDataException("Triangle references an invalid vertex or normal.");
                        }
                        cursor += count * 8;
                    }
                }
            }
        }
    }

    public static ModelTextureProcessResult Process(string path, IReadOnlyDictionary<string, string> replacements,
        bool assignAdditive, CancellationToken cancellation)
    {
        byte[] source = ReadModel(path);
        var records = ReadTextures(source);
        var map = new Dictionary<string, string>(replacements, StringComparer.OrdinalIgnoreCase);
        using var output = new MemoryStream();
        // Keep the original file intact so geometry, UVs and unknown sections retain their offsets.
        output.Write(source);
        int replaced = 0, missing = 0, assigned = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records)
        {
            cancellation.ThrowIfCancellationRequested();
            string name = record.Name;
            if (record.IsPlaceholder)
            {
                if (map.TryGetValue(record.Name, out string? texturePath))
                {
                    var bmp = ReadTexture(texturePath, (record.Flags & 64) != 0, cancellation);
                    name = RemoveSizePrefix(name, bmp.Width, bmp.Height);
                    if (Encoding.Latin1.GetByteCount(name) >= 64 || name.Length == 0)
                        throw new InvalidDataException($"Invalid restored texture name: {name}");
                    if (output.Length + bmp.Payload.Length > MaximumModelBytes)
                        throw new InvalidDataException("Restored model exceeds the processing memory limit.");
                    Write(source, record.Entry + 68, bmp.Width);
                    Write(source, record.Entry + 72, bmp.Height);
                    Write(source, record.Entry + 76, checked((int)output.Position));
                    output.Write(bmp.Payload);
                    source.AsSpan(record.Entry, 64).Clear();
                    Encoding.Latin1.GetBytes(name).CopyTo(source, record.Entry);
                    replaced++;
                }
                else missing++;
            }
            if (!names.Add(name)) throw new InvalidDataException($"Restored texture names are ambiguous: {name}");
            if (assignAdditive && IsAdditiveName(name) && (record.Flags & 32) == 0)
            {
                Write(source, record.Entry + 64, record.Flags | 32);
                assigned++;
            }
        }
        if (replaced == 0 && assigned == 0) return new(0, missing, 0, false);
        byte[] result = output.ToArray();
        source.CopyTo(result, 0);
        Write(result, 72, result.Length);
        result = RepackTexturePayloads(result);
        ReadTextures(result);
        // Only the file length field and the texture table may change within the original data.
        int table = Read(source, 184), tableEnd = checked(table + records.Count * 80);
        for (int p = 0; p < source.Length; p++)
            if (!(p >= 72 && p < 76) && !(p >= 188 && p < 192) && !(p >= table && p < tableEnd) && source[p] != result[p])
                throw new InvalidDataException("Texture processing changed model geometry or other preserved data.");
        string temporary = path + ".textures-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, result);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new(replaced, missing, assigned, true);
    }

    internal static byte[] RepackTexturePayloads(byte[] data)
    {
        Need(data, 0, 244);
        int count = Read(data, 180), table = Read(data, 184);
        if (count < 0 || count > 4096) throw new InvalidDataException("Invalid model texture count.");
        if (count == 0) return data;
        Need(data, table, checked(count * 80));
        long length = (data.Length + 3L) & ~3L;
        int textureStart = checked((int)length);
        for (int i = 0; i < count; i++)
        {
            int entry = table + i * 80;
            int width = Read(data, entry + 68), height = Read(data, entry + 72);
            if (width <= 0 || height <= 0 || width > 8192 || height > 8192)
                throw new InvalidDataException("Invalid model texture dimensions.");
            int bytes = checked(width * height + 768);
            Need(data, Read(data, entry + 76), bytes);
            length += bytes;
            if (length > MaximumModelBytes) throw new InvalidDataException("Model texture layout exceeds the processing memory limit.");
        }
        byte[] result = new byte[checked((int)length)];
        data.CopyTo(result, 0);
        // OpenGL caches the bytes before texturedataindex. The software renderer reads textures sequentially.
        // Keep all metadata before that boundary and pack the texture data after it.
        int cursor = textureStart;
        for (int i = 0; i < count; i++)
        {
            int entry = table + i * 80;
            int bytes = checked(Read(data, entry + 68) * Read(data, entry + 72) + 768);
            data.AsSpan(Read(data, entry + 76), bytes).CopyTo(result.AsSpan(cursor));
            Write(result, entry + 76, cursor);
            cursor += bytes;
        }
        Write(result, 188, textureStart);
        Write(result, 72, result.Length);
        return result;
    }

    private static bool HasSizePrefix(string name)
    {
        // CSO uses three digits each for width and height. The name itself may start with digits.
        return name.Length > 7 && name[0] == '#' && name.AsSpan(1, 6).IndexOfAnyExceptInRange('0', '9') < 0 &&
            !name.AsSpan(1, 3).SequenceEqual("000") && !name.AsSpan(4, 3).SequenceEqual("000");
    }

    private static string RemoveSizePrefix(string name, int width, int height)
    {
        if (!name.StartsWith('#')) return name;
        string exact = $"#{width}{height}";
        bool matches = name.StartsWith(exact, StringComparison.Ordinal) && name.Length > exact.Length;
        if (matches && exact.Length > 7) return name[exact.Length..];
        if (HasSizePrefix(name))
        {
            int expectedWidth = int.Parse(name.AsSpan(1, 3));
            int expectedHeight = int.Parse(name.AsSpan(4, 3));
            if (width != expectedWidth || height != expectedHeight)
                throw new InvalidDataException($"Texture size mismatch: {name} requires {expectedWidth}x{expectedHeight}, got {width}x{height}.");
            return name[7..];
        }
        if (matches) return name[exact.Length..];
        int[] sizes = [8192, 4096, 2048, 1024, 512, 256, 128, 64, 32, 16, 8, 4, 2, 1];
        var prefixes = (from w in sizes from h in sizes select $"#{w}{h}")
            .Where(p => name.StartsWith(p, StringComparison.Ordinal) && name.Length > p.Length && !char.IsDigit(name[p.Length]))
            .Distinct().ToArray();
        if (prefixes.Length != 1) throw new InvalidDataException($"Ambiguous texture size prefix: {name}");
        return name[prefixes[0].Length..];
    }

    private sealed record Bmp(int Width, int Height, byte[] Payload);
    private static Bmp IndexColors(int width, int height, byte[] bgra, bool masked, CancellationToken cancellation)
    {
        var histogram = new IndexedPalette.Histogram();
        for (int i = 0; i < bgra.Length; i += 4)
        {
            if ((i & 65535) == 0) cancellation.ThrowIfCancellationRequested();
            if (!masked || bgra[i + 3] >= 128)
                histogram.Add(bgra[i + 2], bgra[i + 1], bgra[i]);
        }
        var palette = IndexedPalette.BuildPalette(histogram, masked ? 254 : 255);
        // Masked textures reserve index 255 for transparency.
        var search = new IndexedPalette.PaletteSearch(masked ? palette[..255] : palette);
        int count = checked(width * height);
        byte[] payload = new byte[count + 768];
        for (int i = 0; i < count; i++)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            int p = i * 4;
            payload[i] = masked && bgra[p + 3] < 128 ? (byte)255
                : search.Nearest(bgra[p + 2], bgra[p + 1], bgra[p]);
        }
        foreach (var color in palette)
        {
            payload[count++] = color.R;
            payload[count++] = color.G;
            payload[count++] = color.B;
        }
        return new(width, height, payload);
    }

    private static Bmp ReadTexture(string path, bool masked, CancellationToken cancellation)
    {
        if (DdsTextureConverter.IsDds(path))
        {
            var image = DdsTextureConverter.ReadImage(path, cancellation);
            return IndexColors(image.Width, image.Height, image.Pixels, masked, cancellation);
        }
        if (new FileInfo(path).Length > 80L * 1024 * 1024) throw new InvalidDataException("BMP exceeds the size limit.");
        byte[] data = File.ReadAllBytes(path);
        Need(data, 0, 54);
        if (data[0] != 'B' || data[1] != 'M') throw new InvalidDataException($"Invalid BMP: {path}");
        int dib = Read(data, 14), pixels = Read(data, 10);
        if (dib < 40 || dib > 4096) throw new InvalidDataException("Unsupported BMP header.");
        Need(data, 14, dib);
        int width = Read(data, 18), signedHeight = Read(data, 22);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(28, 2));
        if (width <= 0 || width > 8192 || signedHeight == 0 || signedHeight < -8192 || signedHeight > 8192 ||
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(26, 2)) != 1 ||
            bits is not (8 or 24) || Read(data, 30) != 0 || pixels < 14 + dib)
            throw new InvalidDataException("Texture BMP must be an uncompressed 8-bit or 24-bit image.");
        int height = Math.Abs(signedHeight), stride = checked((width * (bits / 8) + 3) & ~3);
        Need(data, pixels, checked(stride * height));
        if (bits == 24)
        {
            byte[] bgra = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                int row = pixels + (signedHeight > 0 ? height - 1 - y : y) * stride;
                for (int x = 0; x < width; x++)
                {
                    int target = (y * width + x) * 4;
                    data.AsSpan(row + x * 3, 3).CopyTo(bgra.AsSpan(target));
                    bgra[target + 3] = 255;
                }
            }
            return IndexColors(width, height, bgra, masked, cancellation);
        }
        int colors = Read(data, 46);
        if (colors == 0) colors = 256;
        if (colors < 1 || colors > 256 || pixels < 14 + dib + colors * 4)
            throw new InvalidDataException("Invalid BMP palette.");
        Need(data, 14 + dib, colors * 4);
        byte[] payload = new byte[checked(width * height + 768)];
        for (int y = 0; y < height; y++)
        {
            var row = data.AsSpan(pixels + (signedHeight > 0 ? height - 1 - y : y) * stride, width);
            foreach (byte index in row)
                if (index >= colors) throw new InvalidDataException("BMP pixel refers to a missing palette color.");
            row.CopyTo(payload.AsSpan(y * width));
        }
        for (int i = 0; i < colors; i++)
        {
            int palette = 14 + dib + i * 4, target = width * height + i * 3;
            payload[target] = data[palette + 2];
            payload[target + 1] = data[palette + 1];
            payload[target + 2] = data[palette];
        }
        return new(width, height, payload);
    }

    private static int Read(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
    private static void Write(byte[] data, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset, 4), value);
    private static void Need(byte[] data, int offset, int length)
    {
        if (offset < 0 || length < 0 || (long)offset + length > data.Length)
            throw new InvalidDataException("Texture data points outside the file.");
    }
}
