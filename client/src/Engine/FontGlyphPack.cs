using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using StbTrueTypeSharp;

internal sealed class FontGlyphPack : IDisposable
{
    private const int HeaderBytes = 32, RecordBytes = 20;
    private readonly FileStream stream;
    private readonly int count;
    private readonly long dataStart;
    private readonly OwnedPixelBuffer directory;
    internal static long Opens, MaskReads;
    internal static long DirectoryBytes;
    internal static int OpenHandles;

    private FontGlyphPack(FileStream stream, int count)
    {
        this.stream = stream; this.count = count;
        dataStart = HeaderBytes + (long)count * RecordBytes;
        directory = new OwnedPixelBuffer(checked(count * RecordBytes));
        try { stream.ReadExactly(directory.Bytes); }
        catch { directory.Dispose(); throw; }
        Interlocked.Add(ref DirectoryBytes, directory.Length);
        Interlocked.Increment(ref Opens); Interlocked.Increment(ref OpenHandles);
    }

    internal static FontGlyphPack TryOpen(string name, int zoom, float scale)
    {
        if (zoom < 1 || zoom > 4 || !PresentationState.Active) return null;
        string path = Path.Combine(AssetCatalog.Root, "fonts", name + ".x" + zoom + ".gly");
        if (!File.Exists(path)) return null;
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        try
        {
            Span<byte> header = stackalloc byte[HeaderBytes]; stream.ReadExactly(header);
            int count = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            if (!header[..4].SequenceEqual("GLY1"u8) || count < 1 || count > 65535 ||
                BinaryPrimitives.ReadInt32LittleEndian(header[12..]) != RecordBytes ||
                BinaryPrimitives.ReadInt64LittleEndian(header[16..]) != stream.Length ||
                stream.Length < HeaderBytes + (long)count * RecordBytes)
                throw new InvalidDataException("Invalid compiled font glyph header.");
            if (BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != BitConverter.SingleToInt32Bits(scale))
            { stream.Dispose(); return null; }
            return new FontGlyphPack(stream, count);
        }
        catch { stream.Dispose(); throw; }
    }

    internal TtfFont.G Describe(int glyph, float scale, out long offset)
    {
        if ((uint)glyph >= (uint)count) throw new InvalidDataException("Compiled glyph index out of range.");
        using var lease = directory.Acquire();
        ReadOnlySpan<byte> record = lease.Bytes.Slice(glyph * RecordBytes, RecordBytes);
        offset = BinaryPrimitives.ReadInt64LittleEndian(record);
        var result = new TtfFont.G {
            w = BinaryPrimitives.ReadUInt16LittleEndian(record[8..]), h = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]),
            ox = BinaryPrimitives.ReadInt16LittleEndian(record[12..]), oy = BinaryPrimitives.ReadInt16LittleEndian(record[14..]),
            adv = BinaryPrimitives.ReadUInt16LittleEndian(record[16..]) * scale
        };
        long bytes = (long)result.w * result.h;
        if (bytes > TtfFont.MaximumCachedMaskBytes || offset < dataStart || offset > stream.Length - bytes)
            throw new InvalidDataException("Invalid compiled glyph bounds.");
        return result;
    }

    internal void ReadMask(long offset, Span<byte> output)
    {
        ReadExactly(offset, output);
        Interlocked.Increment(ref MaskReads);
    }

    private void ReadExactly(long offset, Span<byte> output)
    {
        while (!output.IsEmpty)
        {
            int read = System.IO.RandomAccess.Read(stream.SafeFileHandle, output, offset);
            if (read == 0) throw new EndOfStreamException("Truncated compiled glyph.");
            output = output[read..]; offset += read;
        }
    }

    private bool disposed;
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { stream.Dispose(); }
        finally { directory.Dispose(); Interlocked.Add(ref DirectoryBytes, -directory.Length); Interlocked.Decrement(ref OpenHandles); }
    }

    internal static unsafe void Compile(string ttfPath, int zoom, float scale)
    {
        byte[] outline = File.ReadAllBytes(ttfPath);
        fixed (byte* pointer = outline)
        {
            var info = new StbTrueType.stbtt_fontinfo();
            if (StbTrueType.stbtt_InitFont(info, pointer, 0) == 0) throw new InvalidDataException(ttfPath);
            int count = info.numGlyphs;
            if (count < 1 || count > 65535) throw new InvalidDataException("Invalid font glyph count.");
            string target = Path.Combine(Path.GetDirectoryName(ttfPath), Path.GetFileNameWithoutExtension(ttfPath) + ".x" + zoom + ".gly");
            string temporary = target + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    long end = HeaderBytes + (long)count * RecordBytes; stream.SetLength(end);
                    Span<byte> record = stackalloc byte[RecordBytes];
                    for (int glyph = 0; glyph < count; glyph++)
                    {
                        int advance, bearing, w, h, x, y;
                        StbTrueType.stbtt_GetGlyphHMetrics(info, glyph, &advance, &bearing);
                        byte* mask = StbTrueType.stbtt_GetGlyphBitmap(info, scale, scale, glyph, &w, &h, &x, &y);
                        try
                        {
                            if (mask == null || w <= 0 || h <= 0) { w = h = x = y = 0; }
                            int bytes = checked(w * h);
                            if (bytes > TtfFont.MaximumCachedMaskBytes) throw new InvalidDataException("Compiled glyph exceeds runtime bound.");
                            record.Clear(); BinaryPrimitives.WriteInt64LittleEndian(record, end);
                            BinaryPrimitives.WriteUInt16LittleEndian(record[8..], checked((ushort)w));
                            BinaryPrimitives.WriteUInt16LittleEndian(record[10..], checked((ushort)h));
                            BinaryPrimitives.WriteInt16LittleEndian(record[12..], checked((short)x));
                            BinaryPrimitives.WriteInt16LittleEndian(record[14..], checked((short)y));
                            BinaryPrimitives.WriteUInt16LittleEndian(record[16..], checked((ushort)advance));
                            stream.Position = HeaderBytes + (long)glyph * RecordBytes; stream.Write(record);
                            stream.Position = end;
                            if (bytes != 0) stream.Write(new ReadOnlySpan<byte>(mask, bytes));
                            end += bytes;
                        }
                        finally { if (mask != null) StbTrueType.stbtt_FreeBitmap(mask, null); }
                    }
                    Span<byte> header = stackalloc byte[HeaderBytes]; header.Clear(); "GLY1"u8.CopyTo(header);
                    BinaryPrimitives.WriteInt32LittleEndian(header[4..], count);
                    BinaryPrimitives.WriteInt32LittleEndian(header[8..], BitConverter.SingleToInt32Bits(scale));
                    BinaryPrimitives.WriteInt32LittleEndian(header[12..], RecordBytes);
                    BinaryPrimitives.WriteInt64LittleEndian(header[16..], stream.Length);
                    stream.Position = 0; stream.Write(header);
                }
                File.Move(temporary, target, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
