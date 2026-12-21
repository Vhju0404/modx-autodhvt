using System;
using System.IO;
using System.IO.Compression;

public static class PngCodec
{
    private const int MaxImageDimension = 4096;
    private const long MaxImagePixels = 16_777_216;
    private static long decodeOperations;
    internal static long DecodeOperations => System.Threading.Interlocked.Read(ref decodeOperations);
    private static readonly uint[] crcTable = CreateCrcTable();

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
            table[i] = crc;
        }
        return table;
    }

    internal static bool ValidateEncoded(ReadOnlySpan<byte> png, out int width, out int height)
    {
        if (!TryGetSize(png, out width, out height)) return false;
        bool data = false;
        int offset = 8;
        while (png.Length - offset >= 12)
        {
            int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png[offset..]);
            if (length < 0 || length > png.Length - offset - 12) return false;
            ReadOnlySpan<byte> chunk = png.Slice(offset + 4, length + 4);
            uint crc = uint.MaxValue;
            foreach (byte value in chunk) crc = (crc >> 8) ^ crcTable[(crc ^ value) & 255];
            if (~crc != System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png[(offset + 8 + length)..])) return false;
            if (chunk[..4].SequenceEqual("IDAT"u8)) data = true;
            if (chunk[..4].SequenceEqual("IEND"u8)) return data && length == 0 && offset + 12 == png.Length;
            offset += length + 12;
        }
        return false;
    }

    internal static bool TryGetSize(ReadOnlySpan<byte> header, out int w, out int h)
    {
        w = h = 0;
        if (header.Length < 33 || header[0] != 137 || !header.Slice(1, 7).SequenceEqual("PNG\r\n\u001a\n"u8) ||
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[8..]) != 13 ||
            !header.Slice(12, 4).SequenceEqual("IHDR"u8)) return false;
        int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        if (width <= 0 || height <= 0 || width > MaxImageDimension || height > MaxImageDimension ||
            (long)width * height > MaxImagePixels) return false;
        uint crc = uint.MaxValue;
        foreach (byte b in header.Slice(12, 17))
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        }
        if (~crc != System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[29..])) return false;
        w = width; h = height;
        return true;
    }

    public static byte[] Decode(byte[] png, out int w, out int h)
    {
        w = 0; h = 0;
        if (png == null || png.Length < 8) return null;
        try
        {
            if (png.AsSpan().StartsWith("CPX3"u8)) return PixelRaster.Decode(png, out w, out h);
            using var input = new MemoryStream(png, writable: false);
            return DecodeStream(input, out w, out h);
        }
        catch (Exception ex)
        {
            w = h = 0;
            Console.Error.WriteLine("PngCodec decode loi: " + ex.Message);
            return null;
        }
    }

    internal static byte[] DecodeStream(Stream input, out int width, out int height)
    {
        Span<byte> header = stackalloc byte[33]; input.ReadExactly(header); input.Position = 0;
        if (!TryGetSize(header, out width, out height)) return null;
        byte[] result = new byte[checked(width * height * 4)];
        DecodeScanlines(input, null, result, width, height, 0, 0, out _, out _, out _, out _);
        return result;
    }

    internal static void WriteRaster(Stream png, Stream raster, out int width, out int height, out int top, out int bottom, PixelRaster.Analysis analysis = null, int presentationGeneration = -1)
        => DecodeScanlines(png, raster, null, 0, 0, 0, 0, out width, out height, out top, out bottom, analysis: analysis, presentationGeneration: presentationGeneration);

    internal static CpuTexture DecodeRegion(Stream png, int x, int y, int width, int height, out int top, out int bottom, int presentationGeneration = -1)
    {
        PresentationState.CheckGeneration(presentationGeneration);
        var result = new CpuTexture(width, height);
        DecodeScanlines(png, null, result.Data, width, height, x, y, out _, out _, out top, out bottom, presentationGeneration: presentationGeneration);
        return result;
    }

    internal static CpuTexture DecodeSampledRegion(Stream png, int targetWidth, int targetHeight, int startX, int startY,
        int width, int height, bool mirrored, out int top, out int bottom, int presentationGeneration = -1)
    {
        PresentationState.CheckGeneration(presentationGeneration);
        var result = new CpuTexture(width, height);
        DecodeScanlines(png, null, result.Data, width, height, startX, startY, out _, out _, out top, out bottom, targetWidth, targetHeight, mirrored, presentationGeneration: presentationGeneration);
        return result;
    }

    private static void DecodeScanlines(Stream png, Stream raster, byte[] region, int regionWidth, int regionHeight, int regionX, int regionY,
        out int width, out int height, out int top, out int bottom, int targetWidth = 0, int targetHeight = 0, bool mirrored = false, PixelRaster.Analysis analysis = null, int presentationGeneration = -1)
    {
        top = bottom = 0;
        Span<byte> header = stackalloc byte[33]; png.ReadExactly(header);
        if (!TryGetSize(header, out width, out height)) throw new InvalidDataException("Invalid PNG header.");
        int depth = header[24], color = header[25], interlace = header[28];
        int channels = color switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        bool validDepth = color == 3 ? depth is 1 or 2 or 4 or 8 : color == 0 ? depth is 1 or 2 or 4 or 8 or 16 : depth is 8 or 16;
        if (channels == 0 || !validDepth || header[26] != 0 || header[27] != 0 || interlace > 1)
            throw new InvalidDataException("Unsupported PNG encoding.");
        System.Threading.Interlocked.Increment(ref decodeOperations);
        var chunks = new IdatStream(png);
        byte[] palette = null, transparency = null;
        chunks.NextChunk();
        while (chunks.Type != 0x49444154)
        {
            if (chunks.Type == 0x504c5445)
            {
                if (chunks.Remaining is < 3 or > 768 || chunks.Remaining % 3 != 0) throw new InvalidDataException("Invalid PNG palette.");
                palette = new byte[chunks.Remaining]; chunks.ReadChunkExactly(palette);
            }
            else if (chunks.Type == 0x74524e53)
            {
                if (chunks.Remaining > 256) throw new InvalidDataException("Invalid PNG transparency.");
                transparency = new byte[chunks.Remaining]; chunks.ReadChunkExactly(transparency);
            }
            else if (chunks.Type == 0x49454e44 || (chunks.Type & 0x20000000) == 0)
                throw new InvalidDataException("Missing PNG data or unknown critical chunk.");
            else chunks.SkipChunk();
            chunks.NextChunk();
        }
        if (color == 3 && palette == null) throw new InvalidDataException("Missing PNG palette.");
        int rowCapacity = checked((width * channels * depth + 7) / 8), filterBytes = System.Math.Max(1, (channels * depth + 7) / 8);
        byte[] current = new byte[rowCapacity], previous = new byte[rowCapacity], rgba = new byte[checked(width * 4)];
        raster?.SetLength(20L + (long)width * height * 4);
        ReadOnlySpan<int> startX = [0, 4, 0, 2, 0, 1, 0], startY = [0, 0, 4, 0, 2, 0, 1];
        ReadOnlySpan<int> stepX = [8, 8, 4, 4, 2, 2, 1], stepY = [8, 8, 8, 4, 4, 2, 2];
        using (var inflate = new ZLibStream(chunks, CompressionMode.Decompress, leaveOpen: true))
        {
            int passes = interlace == 0 ? 1 : 7;
            for (int pass = 0; pass < passes; pass++)
            {
                int x0 = interlace == 0 ? 0 : startX[pass], y0 = interlace == 0 ? 0 : startY[pass];
                int dx = interlace == 0 ? 1 : stepX[pass], dy = interlace == 0 ? 1 : stepY[pass];
                int columns = (width - x0 + dx - 1) / dx, rows = (height - y0 + dy - 1) / dy;
                if (columns <= 0 || rows <= 0) continue;
                int rowBytes = (columns * channels * depth + 7) / 8;
                Array.Clear(previous);
                for (int row = 0; row < rows; row++)
                {
                    PresentationState.CheckGeneration(presentationGeneration);
                    int filter = inflate.ReadByte();
                    if (filter is < 0 or > 4) throw new InvalidDataException("Invalid PNG scanline filter.");
                    inflate.ReadExactly(current.AsSpan(0, rowBytes));
                    for (int i = 0; i < rowBytes; i++)
                    {
                        int left = i >= filterBytes ? current[i - filterBytes] : 0, above = previous[i], corner = i >= filterBytes ? previous[i - filterBytes] : 0;
                        int predictor = filter switch { 0 => 0, 1 => left, 2 => above, 3 => (left + above) / 2, _ => Paeth(left, above, corner) };
                        current[i] = unchecked((byte)(current[i] + predictor));
                    }
                    ConvertRow(current.AsSpan(0, rowBytes), rgba, columns, depth, color, palette, transparency);
                    analysis?.Add(rgba.AsSpan(0, columns * 4));
                    int y = y0 + row * dy;
                    int middle = width / 2;
                    if (middle >= x0 && (middle - x0) % dx == 0)
                    {
                        int edge = Argb(rgba.AsSpan((middle - x0) / dx * 4, 4));
                        if (y == 0) top = edge;
                        if (y == height - 1) bottom = edge;
                    }
                    if (raster != null && dx == 1)
                    {
                        raster.Position = 20L + ((long)y * width + x0) * 4;
                        raster.Write(rgba.AsSpan(0, columns * 4));
                    }
                    else if (raster != null) for (int column = 0; column < columns; column++)
                    {
                        raster.Position = 20L + ((long)y * width + x0 + column * dx) * 4;
                        raster.Write(rgba.AsSpan(column * 4, 4));
                    }
                    else if (targetWidth != 0)
                    {
                        int firstRow = (int)System.Math.Max(0, ((long)y * targetHeight + height - 1) / height - regionY);
                        int lastRow = (int)System.Math.Min(regionHeight, ((long)(y + 1) * targetHeight + height - 1) / height - regionY);
                        for (int destinationY = firstRow; destinationY < lastRow; destinationY++)
                        for (int destinationX = 0; destinationX < regionWidth; destinationX++)
                        {
                            int sourceX = (int)((long)(regionX + destinationX) * width / targetWidth);
                            if (mirrored) sourceX = width - 1 - sourceX;
                            if (sourceX < x0 || (sourceX - x0) % dx != 0) continue;
                            int column = (sourceX - x0) / dx;
                            if (column < columns) rgba.AsSpan(column * 4, 4).CopyTo(region.AsSpan((destinationY * regionWidth + destinationX) * 4, 4));
                        }
                    }
                    else if (y >= regionY && y < regionY + regionHeight)
                    {
                        int first = System.Math.Max(0, (regionX - x0 + dx - 1) / dx);
                        int end = System.Math.Min(columns, (regionX + regionWidth - x0 + dx - 1) / dx);
                        if (dx == 1 && end > first)
                            rgba.AsSpan(first * 4, (end - first) * 4).CopyTo(region.AsSpan(((y - regionY) * regionWidth + x0 + first - regionX) * 4));
                        else for (int column = first; column < end; column++)
                            rgba.AsSpan(column * 4, 4).CopyTo(region.AsSpan(((y - regionY) * regionWidth + x0 + column * dx - regionX) * 4));
                    }
                    (current, previous) = (previous, current);
                }
            }
            if (inflate.ReadByte() != -1) throw new InvalidDataException("Excess PNG scanlines.");
        }
        chunks.FinishImage();
        if (raster == null) return;
        Span<byte> nativeHeader = stackalloc byte[20]; "RGBA"u8.CopyTo(nativeHeader);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(nativeHeader[4..], width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(nativeHeader[8..], height);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(nativeHeader[12..], top);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(nativeHeader[16..], bottom);
        raster.Position = 0; raster.Write(nativeHeader);
    }

    private static int Argb(ReadOnlySpan<byte> rgba) => (rgba[3] << 24) | (rgba[0] << 16) | (rgba[1] << 8) | rgba[2];
    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, da = System.Math.Abs(p - a), db = System.Math.Abs(p - b), dc = System.Math.Abs(p - c);
        return da <= db && da <= dc ? a : db <= dc ? b : c;
    }
    private static int Sample(ReadOnlySpan<byte> row, int index, int depth)
        => depth == 8 ? row[index] : depth == 16 ? (row[index * 2] << 8) | row[index * 2 + 1] :
            (row[index * depth / 8] >> (8 - depth - index * depth % 8)) & ((1 << depth) - 1);
    private static int Channel(int sample, int depth) => depth == 16 ? sample >> 8 : depth == 8 ? sample : sample * 255 / ((1 << depth) - 1);
    private static void ConvertRow(ReadOnlySpan<byte> row, Span<byte> rgba, int columns, int depth, int color, byte[] palette, byte[] transparency)
    {
        for (int x = 0; x < columns; x++)
        {
            int r, g, b, a = 255;
            if (color == 3)
            {
                int index = Sample(row, x, depth);
                if (index >= palette.Length / 3) throw new InvalidDataException("PNG palette index is out of range.");
                r = palette[index * 3]; g = palette[index * 3 + 1]; b = palette[index * 3 + 2];
                if (transparency != null && index < transparency.Length) a = transparency[index];
            }
            else if (color is 0 or 4)
            {
                int sample = Sample(row, x * (color == 4 ? 2 : 1), depth);
                r = g = b = Channel(sample, depth);
                if (color == 4) a = Channel(Sample(row, x * 2 + 1, depth), depth);
                else if (transparency?.Length == 2 && sample == ((transparency[0] << 8) | transparency[1])) a = 0;
            }
            else
            {
                int n = color == 6 ? 4 : 3, sr = Sample(row, x * n, depth), sg = Sample(row, x * n + 1, depth), sb = Sample(row, x * n + 2, depth);
                r = Channel(sr, depth); g = Channel(sg, depth); b = Channel(sb, depth);
                if (color == 6) a = Channel(Sample(row, x * 4 + 3, depth), depth);
                else if (transparency?.Length == 6 && sr == ((transparency[0] << 8) | transparency[1]) &&
                    sg == ((transparency[2] << 8) | transparency[3]) && sb == ((transparency[4] << 8) | transparency[5])) a = 0;
            }
            int p = x * 4; rgba[p] = (byte)r; rgba[p + 1] = (byte)g; rgba[p + 2] = (byte)b; rgba[p + 3] = (byte)a;
        }
    }

    private sealed class IdatStream : Stream
    {
        private readonly Stream encoded;
        private uint crc;
        private bool active;
        internal uint Type { get; private set; }
        internal int Remaining { get; private set; }
        internal IdatStream(Stream encoded) { this.encoded = encoded; }
        internal void NextChunk()
        {
            Span<byte> data = stackalloc byte[8];
            if (active)
            {
                if (Remaining != 0) throw new InvalidDataException("Unread PNG chunk bytes.");
                encoded.ReadExactly(data[..4]);
                if (~crc != System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data)) throw new InvalidDataException("PNG chunk CRC mismatch.");
            }
            encoded.ReadExactly(data);
            Remaining = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data);
            if (Remaining < 0) throw new InvalidDataException("Invalid PNG chunk length.");
            Type = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
            crc = uint.MaxValue; UpdateCrc(data[4..]); active = true;
        }
        private void UpdateCrc(ReadOnlySpan<byte> data)
        {
            foreach (byte value in data) crc = (crc >> 8) ^ crcTable[(crc ^ value) & 255];
        }
        internal void ReadChunkExactly(Span<byte> buffer)
        {
            if (buffer.Length > Remaining) throw new InvalidDataException("PNG chunk length mismatch.");
            encoded.ReadExactly(buffer); UpdateCrc(buffer); Remaining -= buffer.Length;
        }
        internal void SkipChunk()
        {
            Span<byte> buffer = stackalloc byte[1024];
            while (Remaining != 0) ReadChunkExactly(buffer[..System.Math.Min(buffer.Length, Remaining)]);
        }
        internal void FinishImage()
        {
            while (Type == 0x49444154) { SkipChunk(); NextChunk(); }
            while (Type != 0x49454e44)
            {
                if ((Type & 0x20000000) == 0) throw new InvalidDataException("Unexpected critical PNG chunk.");
                SkipChunk(); NextChunk();
            }
            if (Remaining != 0) throw new InvalidDataException("Invalid PNG terminator.");
            Span<byte> crcBytes = stackalloc byte[4]; encoded.ReadExactly(crcBytes);
            if (~crc != System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(crcBytes) || encoded.ReadByte() != -1)
                throw new InvalidDataException("Invalid PNG terminator CRC or trailing bytes.");
        }
        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0) return 0;
            while (Type == 0x49444154 && Remaining == 0) NextChunk();
            if (Type != 0x49444154) return 0;
            int count = System.Math.Min(buffer.Length, Remaining); ReadChunkExactly(buffer[..count]); return count;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public static byte[] Encode(byte[] rgba, int w, int h)
    {
        if (rgba == null || w <= 0 || h <= 0) return null;
        try
        {
            if (rgba.Length < checked(w * h * 4)) return null;
            using var ms = new MemoryStream();
            ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10]; ms.Write(signature);
            Span<byte> header = stackalloc byte[13]; header.Clear();
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, w);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header[4..], h);
            header[8] = 8; header[9] = 6;
            WriteChunk(ms, "IHDR"u8, header);
            using (var chunks = new PngOutput(ms))
            using (var zlib = new ZLibStream(chunks, CompressionLevel.Fastest, leaveOpen: true))
                for (int row = 0; row < h; row++) { zlib.WriteByte(0); zlib.Write(rgba.AsSpan(row * w * 4, w * 4)); }
            WriteChunk(ms, "IEND"u8, ReadOnlySpan<byte>.Empty);
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("PngCodec encode loi: " + ex.Message);
            return null;
        }
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> value = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(value, data.Length);
        output.Write(value); output.Write(type); output.Write(data);
        uint crc = uint.MaxValue;
        foreach (byte b in type) crc = (crc >> 8) ^ crcTable[(crc ^ b) & 255];
        foreach (byte b in data) crc = (crc >> 8) ^ crcTable[(crc ^ b) & 255];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(value, ~crc); output.Write(value);
    }

    private sealed class PngOutput : Stream
    {
        private readonly Stream output;
        private readonly byte[] buffer = new byte[8192];
        private int count;
        internal PngOutput(Stream output) { this.output = output; }
        public override void Write(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                int length = System.Math.Min(data.Length, buffer.Length - count);
                data[..length].CopyTo(buffer.AsSpan(count)); count += length; data = data[length..];
                if (count == buffer.Length) Flush();
            }
        }
        public override void Write(byte[] data, int offset, int length) => Write(data.AsSpan(offset, length));
        public override void Flush() { if (count != 0) { WriteChunk(output, "IDAT"u8, buffer.AsSpan(0, count)); count = 0; } }
        protected override void Dispose(bool disposing) { if (disposing) Flush(); base.Dispose(disposing); }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] data, int offset, int length) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
