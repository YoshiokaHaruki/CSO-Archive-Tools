using System.Buffers.Binary;
using System.IO;
using System.Text;
using ICSharpCode.SharpZipLib.BZip2;
using Csopak.Wpf.Models;

namespace Csopak.Wpf.Nar;

// NAR layout and legacy XOR/LZ decoding are adapted from NARTools/NARToolLib
// (Copyright 2010 Da_FileServer), licensed under GPL-3.0-or-later.
// See THIRD_PARTY_NOTICES.md and COPYING.
public sealed class NarArchive : IDisposable
{
    private static readonly byte[] HeaderXor = [0x19, 0x5B, 0x7B, 0x2C, 0x65, 0x5E, 0x79, 0x25,
        0x6E, 0x4B, 0x07, 0x21, 0x62, 0x7F, 0x00, 0x29];
    private readonly string archivePath;
    private readonly FileStream stream;
    private readonly List<NarEntry> entries;

    public NarArchive(string path)
    {
        archivePath = path;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.RandomAccess);
        try { entries = ParseDirectory(stream); }
        catch { stream.Dispose(); throw; }
    }

    public IReadOnlyList<NarEntry> Entries => entries;

    public static List<ResourceInfo> ReadIndex(string path)
    {
        using var nar = new NarArchive(path);
        return nar.entries.Select((e, i) => new ResourceInfo(e.Path, e.Size, (uint)e.Storage, i,
            e.ModifiedUtc, true, e.Storage switch { NarStorage.Raw => "Raw", NarStorage.Encoded => "Encoded", _ => "Encoded + compressed" })).ToList();
    }

    public void ExtractTo(int index, Stream output, CancellationToken cancellation)
    {
        // Each extraction owns its file cursor, allowing callers to decode several entries
        // from one parsed archive concurrently without seeking over another worker's read.
        using var source = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.RandomAccess);
        Extract(source, entries[index], output, cancellation);
    }

    private static void Extract(Stream stream, NarEntry entry, Stream output, CancellationToken cancellation)
    {
        stream.Position = entry.Offset;
        using var bounded = new BoundedReadStream(stream, entry.StoredSize, leaveOpen: true);
        using var checksumStream = new Crc32ReadStream(bounded, entry.Crc, leaveOpen: true);
        using Stream decoded = entry.Storage == NarStorage.Raw ? checksumStream : new XorReadStream(checksumStream, entry.Path, leaveOpen: true);
        using Stream content = entry.Storage == NarStorage.EncodedAndCompressed
            ? new NarLzStream(decoded, leaveOpen: true) : decoded;
        byte[] buffer = new byte[65536];
        long remaining = entry.Size;
        while (remaining > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            int read = content.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0) throw new InvalidDataException($"NAR entry is truncated: {entry.Path}");
            output.Write(buffer, 0, read);
            remaining -= read;
        }
        checksumStream.VerifyChecksum();
    }

    private static List<NarEntry> ParseDirectory(Stream input)
    {
        if (input.Length < 16) throw new InvalidDataException("NAR archive is too short.");
        Span<byte> signature = stackalloc byte[4];
        input.Position = 0;
        input.ReadExactly(signature);
        if (!signature.SequenceEqual("NAR\0"u8)) throw new InvalidDataException("Invalid NAR signature.");
        Span<byte> head = stackalloc byte[4];
        input.ReadExactly(head);
        if (BinaryPrimitives.ReadInt32LittleEndian(head) != 0x01000000) throw new InvalidDataException("Unsupported NAR version.");
        input.Position = input.Length - 8;
        input.ReadExactly(head);
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(head) ^ 0x4076551F;
        if (headerSize < 1 || headerSize > 256 * 1024 * 1024 || headerSize > input.Length - 16)
            throw new InvalidDataException("Invalid NAR directory size.");
        long headerOffset = input.Length - 8 - headerSize;
        input.Position = input.Length - 4;
        input.ReadExactly(signature);
        if (!signature.SequenceEqual("NAR\0"u8)) throw new InvalidDataException("Invalid NAR footer signature.");
        input.Position = headerOffset;
        byte[] encrypted = new byte[headerSize];
        input.ReadExactly(encrypted);
        for (int i = 0; i < encrypted.Length; i++) encrypted[i] ^= HeaderXor[i & 15];
        using var source = new MemoryStream(encrypted, writable: false);
        using var decoded = new MemoryStream();
        BZip2.Decompress(source, decoded, false);
        byte[] data = decoded.ToArray();
        if (data.Length < 20) throw new InvalidDataException("NAR directory header is truncated.");
        int version = I32(data, 0);
        if (version is not (1 or 2)) throw new InvalidDataException("Unsupported NAR directory version.");
        int count = I32(data, 16);
        if (count < 0 || count > 2_000_000) throw new InvalidDataException("Invalid NAR entry count.");
        int cursor = 20;
        var result = new List<NarEntry>(count);
        Encoding encoding = Encoding.GetEncoding("euc-kr", EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
        for (int i = 0; i < count; i++)
        {
            Need(data, cursor, 2);
            int pathLength = U16(data, cursor); cursor += 2;
            Need(data, cursor, checked(pathLength + 24));
            string path = encoding.GetString(data, cursor, pathLength).Replace('\\', '/'); cursor += pathLength;
            var storage = (NarStorage)I32(data, cursor); cursor += 4;
            uint offset = U32(data, cursor); cursor += 4;
            int stored = I32(data, cursor); cursor += 4;
            int size = I32(data, cursor); cursor += 4;
            int epoch = I32(data, cursor); cursor += 4;
            uint crc = U32(data, cursor); cursor += 4; // entry CRC is over the stored bytes
            if (!Enum.IsDefined(storage) || stored < 0 || size < 0 || offset > input.Length || stored > input.Length - offset)
                throw new InvalidDataException($"Invalid NAR entry metadata: {path}");
            DateTime modified;
            try { modified = DateTime.UnixEpoch.AddSeconds(epoch); }
            catch (ArgumentOutOfRangeException ex) { throw new InvalidDataException("Invalid NAR entry timestamp.", ex); }
            result.Add(new NarEntry(path, checked((uint)size), storage, offset, stored, modified, crc));
        }
        return result;
    }

    private static int I32(byte[] b, int p) { Need(b, p, 4); return BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p, 4)); }
    private static uint U32(byte[] b, int p) { Need(b, p, 4); return BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p, 4)); }
    private static int U16(byte[] b, int p) { Need(b, p, 2); return BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p, 2)); }
    private static void Need(byte[] b, int p, int length)
    {
        if (p < 0 || length < 0 || p > b.Length - length) throw new InvalidDataException("NAR directory is truncated.");
    }

    public void Dispose() => stream.Dispose();
}

public enum NarStorage { Raw = 0, Encoded = 1, EncodedAndCompressed = 2 }
public sealed record NarEntry(string Path, uint Size, NarStorage Storage, long Offset, int StoredSize, DateTime ModifiedUtc, uint Crc);

internal sealed class Crc32ReadStream(Stream source, uint expectedCrc, bool leaveOpen) : Stream
{
    private static readonly uint[] Table = CreateTable();
    private uint crc = uint.MaxValue;
    private bool verified;
    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        if (read > 0) Update(buffer.AsSpan(offset, read));
        return read;
    }
    public override int Read(Span<byte> buffer)
    {
        byte[] temporary = new byte[Math.Min(buffer.Length, 65536)];
        int read = source.Read(temporary, 0, Math.Min(buffer.Length, temporary.Length));
        if (read > 0)
        {
            Update(temporary.AsSpan(0, read));
            temporary.AsSpan(0, read).CopyTo(buffer);
        }
        return read;
    }
    public void VerifyChecksum()
    {
        if (verified) return;
        byte[] buffer = new byte[65536];
        while (Read(buffer, 0, buffer.Length) > 0) { }
        uint actual = crc ^ uint.MaxValue;
        if (actual != expectedCrc)
            throw new InvalidDataException($"NAR checksum mismatch (expected {expectedCrc:X8}, got {actual:X8}).");
        verified = true;
    }
    private void Update(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes) crc = Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
    }
    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => source.Length;
    public override long Position { get => source.Position; set => throw new NotSupportedException(); }
    protected override void Dispose(bool disposing) { if (disposing && !leaveOpen) source.Dispose(); base.Dispose(disposing); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class BoundedReadStream(Stream source, long length, bool leaveOpen) : Stream
{
    private long remaining = length;
    private readonly long totalLength = length;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => totalLength;
    public override long Position { get => totalLength - remaining; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (remaining == 0) return 0;
        int read = source.Read(buffer, offset, (int)Math.Min(count, remaining));
        remaining -= read;
        return read;
    }
    public override int Read(Span<byte> buffer)
    {
        if (remaining == 0) return 0;
        int read = source.Read(buffer[..(int)Math.Min(buffer.Length, remaining)]);
        remaining -= read;
        return read;
    }
    protected override void Dispose(bool disposing) { if (disposing && !leaveOpen) source.Dispose(); base.Dispose(disposing); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class XorReadStream(Stream source, string path, bool leaveOpen) : Stream
{
    private readonly byte[] key = MakeKey(path);
    private long position;
    private static byte[] MakeKey(string path)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] pathBytes = Encoding.GetEncoding("euc-kr").GetBytes(path);
        uint seed = 0;
        foreach (byte b in pathBytes) seed = unchecked(seed * 1_000_003) ^ b;
        // NARTools uses PythonHash(data): the final hash is XORed with the byte length.
        seed ^= (uint)pathBytes.Length;
        byte[] result = new byte[16];
        for (int i = 0; i < result.Length; i++) { seed = unchecked(seed * 1103515245 + 12345); result[i] = (byte)seed; }
        return result;
    }
    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = source.Read(buffer, offset, count);
        for (int i = 0; i < n; i++) buffer[offset + i] ^= key[(position + i) & 15];
        position += n;
        return n;
    }
    public override int Read(Span<byte> buffer)
    {
        int n = source.Read(buffer);
        for (int i = 0; i < n; i++) buffer[i] ^= key[(position + i) & 15];
        position += n;
        return n;
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => source.Length;
    public override long Position { get => position; set => throw new NotSupportedException(); }
    protected override void Dispose(bool disposing) { if (disposing && !leaveOpen) source.Dispose(); base.Dispose(disposing); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class NarLzStream(Stream source, bool leaveOpen) : Stream
{
    private const int WindowSize = 8192;
    private readonly byte[] window = new byte[WindowSize];
    private int cursor;
    private int pendingDistance;
    private int pendingLength;
    private int ReadByteChecked()
    {
        int value = source.ReadByte();
        return value >= 0 ? value : throw new InvalidDataException("NAR compressed entry is truncated.");
    }
    public override int Read(byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            if (pendingLength == 0)
            {
                int tag = source.ReadByte();
                if (tag < 0) break;
                int op = tag >> 5, len = tag & 31;
                if (op == 0) { pendingDistance = 0; pendingLength = len + 1; }
                else
                {
                    if (op == 7) op += ReadByteChecked();
                    pendingDistance = (((len << 8) | ReadByteChecked()) + 1);
                    pendingLength = op + 2;
                    if (pendingDistance > WindowSize) throw new InvalidDataException("NAR back-reference exceeds its window.");
                }
            }
            int n = Math.Min(count - total, pendingLength);
            if (pendingDistance == 0)
            {
                n = source.Read(buffer, offset + total, n);
                if (n == 0) throw new InvalidDataException("NAR literal run is truncated.");
                for (int i = 0; i < n; i++) { window[cursor] = buffer[offset + total + i]; cursor = (cursor + 1) & (WindowSize - 1); }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    byte value = window[(cursor - pendingDistance + WindowSize) & (WindowSize - 1)];
                    buffer[offset + total + i] = value;
                    window[cursor] = value; cursor = (cursor + 1) & (WindowSize - 1);
                }
            }
            pendingLength -= n; total += n;
        }
        return total;
    }
    public override int Read(Span<byte> buffer)
    {
        byte[] temp = new byte[Math.Min(buffer.Length, 65536)];
        int read = Read(temp, 0, Math.Min(temp.Length, buffer.Length));
        temp.AsSpan(0, read).CopyTo(buffer);
        return read;
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    protected override void Dispose(bool disposing) { if (disposing && !leaveOpen) source.Dispose(); base.Dispose(disposing); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
