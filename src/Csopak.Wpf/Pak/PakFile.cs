using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using Csopak.Wpf.Models;

namespace Csopak.Wpf.Pak;

public sealed class PakFile
{
    private const string Suffix = "CqeLFV@*0IfewH(";
    private readonly byte[] archive;
    private readonly string fileName;
    private int entriesOffset;
    private int dataOffset;
    public IReadOnlyList<PakEntry> Entries { get; private set; } = [];

    public PakFile(byte[] archive, string fileName)
    {
        this.archive = archive;
        this.fileName = fileName;
    }

    public void Parse()
    {
        int headerOffset = checked(fileName.Sum(c => (int)c) % 312 + 30);
        if (headerOffset + 12 > archive.Length) throw new InvalidDataException("PAK header is outside the archive.");
        byte[] header = new byte[12];
        var headerCipher = new SnowCipher();
        headerCipher.SetKey(HeaderKey(fileName));
        headerCipher.Decrypt(archive.AsSpan(headerOffset, 12), header);
        uint checksum = BinaryPrimitives.ReadUInt32LittleEndian(header);
        byte version = header[4];
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(5, 4));
        if (version != 2 || checksum != count + version || count > 1_000_000)
            throw new InvalidDataException("Unsupported or invalid PAK v2 header.");

        int special = fileName.Sum(c => (int)c * 3);
        entriesOffset = checked(headerOffset + 42 + special % 212);
        if (entriesOffset >= archive.Length) throw new InvalidDataException("PAK entry table is outside the archive.");
        var reader = new CipherReader(archive.AsMemory(entriesOffset), EntriesKey(fileName));
        var entries = new List<PakEntry>((int)count);
        for (int i = 0; i < count; i++)
        {
            uint pathLength = reader.ReadUInt32();
            if (pathLength > 16_384) throw new InvalidDataException("PAK resource path is too long.");
            string path = Encoding.Unicode.GetString(reader.ReadBytes(checked((int)pathLength * 2)));
            uint unknown = reader.ReadUInt32();
            uint flags = reader.ReadUInt32();
            uint offset = reader.ReadUInt32();
            uint realSize = reader.ReadUInt32();
            uint packedSize = reader.ReadUInt32();
            uint[] baseKey = [reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32()];
            entries.Add(new PakEntry(path, unknown, flags, offset, realSize, packedSize, baseKey, i));
        }
        dataOffset = checked(entriesOffset + ((reader.Consumed + 3) & ~3));
        dataOffset = (dataOffset + 1023) & ~1023;
        if (dataOffset > archive.Length) throw new InvalidDataException("PAK data offset is outside the archive.");
        Entries = entries;
    }

    public byte[] Unpack(PakEntry entry)
    {
        if ((entry.Flags & 1) != 0) throw new NotSupportedException("Compressed PAK resources are not supported by the source engine.");
        if (entry.RealSize > int.MaxValue) throw new InvalidDataException("Resource is too large.");
        int size = (int)entry.RealSize;
        long absolute = (long)dataOffset + ((long)entry.FileOffset << 10);
        if (absolute < 0 || absolute + ((size + 3L) & ~3L) > archive.Length)
            throw new InvalidDataException("Resource data is outside the archive.");
        byte[] result = new byte[size];
        if ((entry.Flags & 4) != 0)
        {
            int alignedSize = (size + 3) & ~3;
            byte[] decoded = new byte[alignedSize];
            var cipher = new SnowCipher();
            cipher.SetKey(DataKey(entry.Path, entry.BaseKey));
            cipher.Decrypt(archive.AsSpan((int)absolute, alignedSize), decoded);
            decoded.AsSpan(0, size).CopyTo(result);
        }
        else
        {
            archive.AsSpan((int)absolute, size).CopyTo(result);
        }
        if ((entry.Flags & 2) != 0)
        {
            int top = Math.Min((size + 3) & ~3, 1024);
            byte[] padded = new byte[top];
            result.AsSpan(0, Math.Min(size, top)).CopyTo(padded);
            var cipher = new SnowCipher();
            cipher.SetKey(DataKey(entry.Path, entry.BaseKey));
            cipher.Decrypt(padded, padded);
            padded.AsSpan(0, Math.Min(size, top)).CopyTo(result);
        }
        return result;
    }

    public byte[] ContentHash(PakEntry entry)
    {
        long absolute = (long)dataOffset + ((long)entry.FileOffset << 10);
        long storedSize = entry.PackedSize == 0 ? entry.RealSize : entry.PackedSize;
        if (absolute < 0 || storedSize < 0 || absolute + storedSize > archive.Length)
            throw new InvalidDataException("Resource data is outside the archive.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> metadata = stackalloc byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(metadata, entry.Flags);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata[4..], entry.RealSize);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata[8..], entry.PackedSize);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata[12..], entry.FileOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata[16..], entry.Unknown);
        hash.AppendData(metadata);
        hash.AppendData(archive.AsSpan((int)absolute, checked((int)storedSize)));
        return hash.GetHashAndReset();
    }

    public static byte[] HeaderKey(string name)
    {
        string full = name + Suffix;
        byte[] key = new byte[128];
        for (int i = 0; i < key.Length; i++) key[i] = unchecked((byte)(i + full[i % full.Length]));
        return key;
    }

    public static byte[] EntriesKey(string name)
    {
        string full = name + Suffix;
        byte[] key = new byte[128];
        for (int i = 0; i < key.Length; i++)
        {
            long quotient = (0x55555556L * i) >> 32;
            long factor = i - 3 * (quotient + (quotient >> 31)) + 2;
            key[i] = unchecked((byte)(i + factor * full[full.Length - i % full.Length - 1]));
        }
        return key;
    }

    public static byte[] DataKey(string path, uint[] baseKey)
    {
        if (path.Length == 0) throw new InvalidDataException("Empty resource path.");
        byte[] baseBytes = new byte[16];
        for (int i = 0; i < 4; i++) BinaryPrimitives.WriteUInt32LittleEndian(baseBytes.AsSpan(i * 4), baseKey[i]);
        byte[] key = new byte[128];
        for (int i = 0; i < key.Length; i++)
        {
            long quotient = (0x66666667L * i) >> 32;
            long factor = i + baseBytes[i % 16] - 5 * ((quotient >> 1) + (quotient >> 31)) + 2;
            key[i] = unchecked((byte)(i + path[i % path.Length] * factor));
        }
        return key;
    }

    private sealed class CipherReader
    {
        private readonly ReadOnlyMemory<byte> encrypted;
        private readonly SnowCipher cipher = new();
        private byte[] decoded = [];
        private int decodedPosition;
        private int encryptedPosition;
        public int Consumed { get; private set; }

        public CipherReader(ReadOnlyMemory<byte> encrypted, byte[] key)
        {
            this.encrypted = encrypted;
            cipher.SetKey(key);
        }

        public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(4));

        public byte[] ReadBytes(int length)
        {
            byte[] result = new byte[length];
            int written = 0;
            while (written < length)
            {
                if (decodedPosition == decoded.Length) Fill();
                int take = Math.Min(length - written, decoded.Length - decodedPosition);
                decoded.AsSpan(decodedPosition, take).CopyTo(result.AsSpan(written));
                decodedPosition += take;
                written += take;
            }
            Consumed = checked(Consumed + length);
            return result;
        }

        private void Fill()
        {
            int remaining = encrypted.Length - encryptedPosition;
            int length = Math.Min(64 * 1024, remaining) & ~3;
            if (length == 0) throw new EndOfStreamException("PAK entry table is truncated.");
            decoded = new byte[length];
            cipher.Decrypt(encrypted.Span.Slice(encryptedPosition, length), decoded);
            encryptedPosition += length;
            decodedPosition = 0;
        }
    }
}

public sealed record PakEntry(string Path, uint Unknown, uint Flags, uint FileOffset, uint RealSize,
    uint PackedSize, uint[] BaseKey, int Index)
{
    public ResourceInfo ToResourceInfo() => new(Path, RealSize, Flags, Index);
}
