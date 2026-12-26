using System.Buffers.Binary;
using System.Numerics;
using System.IO;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace Csopak.Wpf.Services;

public static class DdsTextureConverter
{
    public static bool IsDds(string path) => Path.GetExtension(path).Equals(".dds", StringComparison.OrdinalIgnoreCase);

    public static string[] Convert(string path, DdsOutputFormat format, bool keepOriginal, CancellationToken cancellation)
    {
        path = Path.GetFullPath(path);
        cancellation.ThrowIfCancellationRequested();
        string[] extensions = format switch
        {
            DdsOutputFormat.Bmp => [".bmp"],
            DdsOutputFormat.Tga => [".tga"],
            DdsOutputFormat.BmpAndTga => [".bmp", ".tga"],
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        var outputs = extensions.Select(ext => Path.ChangeExtension(path, ext)!).ToArray();
        foreach (string target in outputs)
            if (File.Exists(target)) throw new IOException($"Output already exists: {target}");

        var image = ReadImage(path, cancellation);
        foreach (string target in outputs)
        {
            cancellation.ThrowIfCancellationRequested();
            WriteAtomically(target, target.EndsWith(".bmp", StringComparison.Ordinal) ? EncodeBmp(image) : EncodeTga(image), cancellation);
        }
        cancellation.ThrowIfCancellationRequested();
        if (!keepOriginal) File.Delete(path);
        return outputs;
    }

    internal readonly record struct Image(int Width, int Height, byte[] Pixels);

    internal static Image ReadImage(string path, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (new FileInfo(path).Length is < 128 or > 256L * 1024 * 1024)
            throw new InvalidDataException("DDS file size is outside the supported range.");
        return Decode(File.ReadAllBytes(path), cancellation);
    }

    private static Image Decode(byte[] data, CancellationToken cancellation)
    {
        if (data.Length < 128 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4)) != 0x20534444)
            throw new InvalidDataException("Invalid DDS header.");
        int height = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12, 4)));
        int width = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16, 4)));
        if (width is < 1 or > 4096 || height is < 1 or > 4096) throw new InvalidDataException("Unsupported DDS dimensions.");
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(80, 4));
        uint fourCc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(84, 4));
        int rgbBits = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(88, 4)));
        uint rMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(92, 4));
        uint gMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(96, 4));
        uint bMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(100, 4));
        uint aMask = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(104, 4));
        if ((flags & 4) != 0)
        {
            int offset = 128;
            CompressionFormat format;
            if (fourCc == 0x30315844) // DX10
            {
                if (data.Length < 148) throw new InvalidDataException("DDS DX10 header is truncated.");
                offset = 148;
                uint dxgi = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(128));
                format = dxgi switch
                {
                    71 or 72 => CompressionFormat.Bc1WithAlpha,
                    74 or 75 => CompressionFormat.Bc2,
                    77 or 78 => CompressionFormat.Bc3,
                    80 => CompressionFormat.Bc4,
                    83 => CompressionFormat.Bc5,
                    98 or 99 => CompressionFormat.Bc7,
                    _ => throw new InvalidDataException($"Unsupported DDS DXGI format: {dxgi}.")
                };
            }
            else
            {
                format = fourCc switch
                {
                    0x31545844 => CompressionFormat.Bc1WithAlpha, // DXT1
                    0x33545844 => CompressionFormat.Bc2, // DXT3
                    0x35545844 => CompressionFormat.Bc3, // DXT5
                    0x31495441 or 0x55344342 => CompressionFormat.Bc4, // ATI1, BC4U
                    0x32495441 or 0x55354342 or 0x35434742 => CompressionFormat.Bc5, // ATI2, BC5U, BCG5
                    _ => throw new InvalidDataException($"Unsupported DDS FourCC: 0x{fourCc:X8}.")
                };
            }

            // Декодируем только основной уровень. Даже 4×2 требует целого блока.
            int blockBytes = format is CompressionFormat.Bc1WithAlpha or CompressionFormat.Bc4 ? 8 : 16;
            int size = checked(((width + 3) / 4) * ((height + 3) / 4) * blockBytes);
            if (data.Length - offset < size)
                throw new InvalidDataException($"DDS {format} payload is truncated: expected {size} bytes, found {data.Length - offset}. Original preserved.");
            var decoder = new BcDecoder();
            var colors = decoder.DecodeRawAsync(data.AsMemory(offset, size), format, width, height, cancellation)
                .GetAwaiter().GetResult();
            var bgra = new byte[width * height * 4];
            for (int i = 0; i < colors.Length; i++)
            {
                if ((i & 16383) == 0) cancellation.ThrowIfCancellationRequested();
                var color = colors[i];
                if (format == CompressionFormat.Bc5)
                {
                    // Карты нормалей хранят X и Y. Восстанавливаем положительную Z в синем канале.
                    double x = color.r / 127.5 - 1, y = color.g / 127.5 - 1;
                    color.b = (byte)Math.Round((Math.Sqrt(Math.Max(0, 1 - x * x - y * y)) + 1) * 127.5);
                }
                bgra[i * 4] = color.b;
                bgra[i * 4 + 1] = color.g;
                bgra[i * 4 + 2] = color.r;
                bgra[i * 4 + 3] = color.a;
            }
            return new Image(width, height, bgra);
        }

        if (rgbBits is not (24 or 32)) throw new InvalidDataException("Unsupported DDS pixel format.");
        int bytes = rgbBits / 8;
        var pixels = new byte[width * height * 4];
        var payload = data.AsSpan(128);
        if (payload.Length < width * height * bytes) throw new InvalidDataException("DDS payload is truncated.");
        for (int i = 0; i < width * height; i++)
        {
            if ((i & 16383) == 0) cancellation.ThrowIfCancellationRequested();
            var pixel = payload.Slice(i * bytes, bytes);
            uint value = bytes == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(pixel)
                : (uint)(pixel[0] | pixel[1] << 8 | pixel[2] << 16);
            pixels[i * 4] = Channel(value, bMask);
            pixels[i * 4 + 1] = Channel(value, gMask);
            pixels[i * 4 + 2] = Channel(value, rMask);
            pixels[i * 4 + 3] = aMask == 0 ? (byte)255 : Channel(value, aMask);
        }
        return new Image(width, height, pixels);
    }

    private static byte Channel(uint value, uint mask)
    {
        if (mask == 0) return 0;
        int shift = BitOperations.TrailingZeroCount(mask);
        uint max = mask >> shift;
        return (byte)((((value & mask) >> shift) * 255L + max / 2) / max);
    }

    private static byte[] EncodeBmp(Image image)
    {
        int stride = (image.Width * 3 + 3) & ~3;
        byte[] output = new byte[54 + stride * image.Height];
        "BM"u8.CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(2), output.Length);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(18), image.Width);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(22), -image.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(34), stride * image.Height);
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                int source = (y * image.Width + x) * 4;
                image.Pixels.AsSpan(source, 3).CopyTo(output.AsSpan(54 + y * stride + x * 3));
            }
        }
        return output;
    }

    private static byte[] EncodeTga(Image image)
    {
        byte[] output = new byte[18 + image.Pixels.Length];
        output[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(12), (ushort)image.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(14), (ushort)image.Height);
        output[16] = 32;
        output[17] = 8;
        int row = image.Width * 4;
        for (int y = 0; y < image.Height; y++)
            Buffer.BlockCopy(image.Pixels, y * row, output, 18 + (image.Height - y - 1) * row, row);
        return output;
    }

    private static void WriteAtomically(string path, byte[] data, CancellationToken cancellation)
    {
        string temporary = path + ".csopak-dds-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, data);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
