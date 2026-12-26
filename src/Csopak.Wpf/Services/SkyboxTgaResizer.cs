using System.Buffers.Binary;
using System.IO;

namespace Csopak.Wpf.Services;

/// <summary>Decodes TGA images and resizes them using bilinear interpolation without external libraries.</summary>
public static class SkyboxTgaResizer
{
    public static bool IsSkybox(string path) => path.Replace('\\', '/').Contains("/gfx/env/", StringComparison.OrdinalIgnoreCase)
        && path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase);

    public static bool Resize(string path, SkyboxResizeSettings options, CancellationToken cancellation)
    {
        if (!options.HasValidSize) throw new InvalidDataException("Skybox dimensions must be between 1 and 4096.");
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Skybox path contains a symbolic link or junction.");
        using var input = File.OpenRead(path);
        if (input.Length is < 18 or > 256 * 1024 * 1024) throw new InvalidDataException("Invalid TGA file size.");
        using var reader = new BinaryReader(input);
        byte[] header = reader.ReadBytes(18);
        int width = U16(header, 12), height = U16(header, 14), depth = header[16], type = header[2];
        if (width is < 1 or > 4096 || height is < 1 or > 4096) throw new InvalidDataException("Unsupported TGA dimensions.");
        bool indexed = type is 1 or 9, gray = type is 3 or 11, rle = type is 9 or 10 or 11;
        if (type is not (1 or 2 or 3 or 9 or 10 or 11) || (header[17] & 0xc0) != 0 ||
            (indexed ? depth is not (8 or 16) : gray ? depth is not (8 or 16) : depth is not (16 or 24 or 32)))
            throw new InvalidDataException("Unsupported TGA pixel format.");
        input.Position += header[0];
        int paletteStart = U16(header, 3), paletteCount = U16(header, 5);
        byte[][]? palette = null;
        if (header[1] == 1)
        {
            if (header[7] is not (15 or 16 or 24 or 32) || paletteCount == 0 || paletteStart + paletteCount > 65536)
                throw new InvalidDataException("Invalid TGA color map.");
            palette = new byte[paletteCount][];
            for (int i = 0; i < paletteCount; i++) palette[i] = ReadColor(reader, header[7], false, header[7] == 32);
        }
        else if (header[1] != 0 || indexed) throw new InvalidDataException("TGA color map is missing or unsupported.");
        byte[] ReadPixel()
        {
            if (!indexed) return ReadColor(reader, depth, gray, gray ? depth == 16 : (header[17] & 15) > 0);
            int index = depth == 8 ? reader.ReadByte() : reader.ReadUInt16();
            if (index < paletteStart || index - paletteStart >= paletteCount) throw new InvalidDataException("TGA color map index is out of range.");
            return palette![index - paletteStart];
        }
        byte[] pixels = new byte[checked(width * height * 4)];
        int pixel = 0, count = width * height;
        while (pixel < count)
        {
            cancellation.ThrowIfCancellationRequested();
            int packet = rle ? reader.ReadByte() : 0;
            int length = rle ? (packet & 127) + 1 : 1;
            if (length > count - pixel) throw new InvalidDataException("TGA RLE packet exceeds the image bounds.");
            byte[]? repeated = rle && (packet & 128) != 0 ? ReadPixel() : null;
            for (int i = 0; i < length; i++, pixel++)
            {
                int x = pixel % width, y = pixel / width;
                if ((header[17] & 16) != 0) x = width - x - 1;
                if ((header[17] & 32) == 0) y = height - y - 1;
                (repeated ?? ReadPixel()).CopyTo(pixels, (y * width + x) * 4);
            }
        }
        if (width == options.Width && height == options.Height) return false;
        bool alpha = false;
        for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 255) { alpha = true; break; }
        int channels = alpha ? 4 : 3;
        byte[] output = new byte[checked(18 + options.Width * options.Height * channels)];
        output[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(12), (ushort)options.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(14), (ushort)options.Height);
        output[16] = (byte)(channels * 8);
        // The standard GoldSrc loader expects a bottom-left origin.
        output[17] = alpha ? (byte)8 : (byte)0;
        for (int y = 0; y < options.Height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            double sy = Math.Clamp((y + 0.5) * height / options.Height - 0.5, 0, height - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, height - 1);
            double fy = sy - y0;
            for (int x = 0; x < options.Width; x++)
            {
                double sx = Math.Clamp((x + 0.5) * width / options.Width - 0.5, 0, width - 1);
                int x0 = (int)sx, x1 = Math.Min(x0 + 1, width - 1);
                double fx = sx - x0;
                int target = 18 + ((options.Height - y - 1) * options.Width + x) * channels;
                for (int channel = 0; channel < channels; channel++)
                {
                    double upper = pixels[(y0 * width + x0) * 4 + channel] * (1 - fx) + pixels[(y0 * width + x1) * 4 + channel] * fx;
                    double lower = pixels[(y1 * width + x0) * 4 + channel] * (1 - fx) + pixels[(y1 * width + x1) * 4 + channel] * fx;
                    output[target + channel] = (byte)Math.Clamp((int)Math.Round(upper * (1 - fy) + lower * fy), 0, 255);
                }
            }
        }
        input.Dispose();
        string temporary = path + ".csopak-resize-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, output);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return true;
    }

    private static byte[] ReadColor(BinaryReader reader, int depth, bool gray, bool alpha)
    {
        if (gray)
        {
            byte value = reader.ReadByte(), opacity = depth == 16 ? reader.ReadByte() : (byte)255;
            return [value, value, value, opacity];
        }
        if (depth is 15 or 16)
        {
            int color = reader.ReadUInt16();
            return [(byte)((color & 31) * 255 / 31), (byte)(((color >> 5) & 31) * 255 / 31),
                (byte)(((color >> 10) & 31) * 255 / 31), alpha && depth == 16 ? (byte)((color & 32768) == 0 ? 0 : 255) : (byte)255];
        }
        byte blue = reader.ReadByte(), green = reader.ReadByte(), red = reader.ReadByte();
        byte a = depth == 32 ? reader.ReadByte() : (byte)255;
        return [blue, green, red, alpha ? a : (byte)255];
    }
    private static int U16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
}
