using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

public static class PixelRaster
{
    internal readonly record struct Header(int Width, int Height, int BytesPerPixel, int Colors, int Top, int Bottom, long OriginalBytes, long OriginalTime, bool Packed, long EncodedBytes, int Offset = 0)
    {
        internal long DataOffset => Offset + 64L + Colors * 4 + (Packed ? (Height + 1L) * 4 : 0);
    }
    internal static bool TryReadHeader(Stream stream, out Header result, int offset = 0)
    {
        result = default;
        Span<byte> bytes = stackalloc byte[64]; stream.Position = offset; stream.ReadExactly(bytes);
        if (!bytes[..4].SequenceEqual("CPX3"u8) || bytes[52] > 1) return false;
        bool packed = bytes[52] != 0;
        int w = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]), h = BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]);
        int bpp = BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]), colors = BinaryPrimitives.ReadInt32LittleEndian(bytes[16..]);
        long encoded = packed ? BinaryPrimitives.ReadInt64LittleEndian(bytes[44..]) : (long)w * h * bpp;
        long dataOffset = 64L + colors * 4 + (packed ? (h + 1L) * 4 : 0);
        if (w <= 0 || h <= 0 || w > 4096 || h > 4096 || bpp is not (1 or 3 or 4) || encoded <= 0 ||
            encoded > (long)h * w * (bpp + 1) ||
            (bpp == 1 ? colors is < 1 or > 256 : colors != 0) || stream.Length != offset + dataOffset + encoded) return false;
        result = new(w, h, bpp, colors, BinaryPrimitives.ReadInt32LittleEndian(bytes[20..]), BinaryPrimitives.ReadInt32LittleEndian(bytes[24..]),
            BinaryPrimitives.ReadInt64LittleEndian(bytes[28..]), BinaryPrimitives.ReadInt64LittleEndian(bytes[36..]), packed, encoded, offset);
        return true;
    }
    internal static uint[] ReadPalette(Stream stream, Header header)
    {
        if (header.Colors == 0) return null;
        uint[] palette = new uint[header.Colors];
        stream.Position = header.Offset + 64;
        Span<byte> bytes = stackalloc byte[1024]; stream.ReadExactly(bytes[..(palette.Length * 4)]);
        for (int i = 0; i < palette.Length; i++) palette[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(i * 4)..]);
        return palette;
    }
    internal static CpuTexture ReadRegion(Stream stream, Header header, uint[] palette, int x, int y, int width, int height, CpuTexture reusable, bool forceRgba = false, bool nativePixels = false)
    {
        int left = System.Math.Max(0, x), right = (int)System.Math.Min(header.Width, (long)x + width);
        int top = System.Math.Max(0, y), bottom = (int)System.Math.Min(header.Height, (long)y + height);
        bool padded = left != x || top != y || right - left != width || bottom - top != height;
        bool expanded = forceRgba || padded || header.BytesPerPixel == 1 && (long)width * height + palette.Length * 4 >= (long)width * height * 4;
        int bpp = expanded ? 4 : header.BytesPerPixel;
        if (reusable?.BytesPerPixel != bpp || reusable.width != width || reusable.height != height || reusable.NativeBacked != nativePixels || !ReferenceEquals(reusable.Palette, expanded ? null : palette)) reusable = null;
        CpuTexture result = reusable ?? new CpuTexture(width, height, bpp, expanded ? null : palette, nativePixels);
        try
        {
        Span<byte> pixels = result.PixelBytes;
        if (padded) pixels.Clear();
        if (right <= left || bottom <= top) return result;
        Span<byte> rowOffsets = stackalloc byte[header.Packed ? (bottom - top + 1) * 4 : 0];
        if (header.Packed)
        {
            stream.Position = header.Offset + 64L + header.Colors * 4 + top * 4L; stream.ReadExactly(rowOffsets);
        }
        if (!expanded && !header.Packed && width == header.Width)
        {
            stream.Position = header.DataOffset + (long)top * width * bpp;
            stream.ReadExactly(pixels);
        }
        else if (!expanded)
        {
            for (int row = top; row < bottom; row++)
            {
                ReadRowSlice(stream, header, row, left, width, pixels.Slice((row - y) * width * bpp, width * bpp), rowOffsets.IsEmpty ? default : rowOffsets.Slice((row - top) * 4, 8));
            }
        }
        else
        {
            Span<byte> rowPixels = stackalloc byte[(right - left) * header.BytesPerPixel];
            for (int row = top; row < bottom; row++)
            {
                ReadRowSlice(stream, header, row, left, right - left, rowPixels, rowOffsets.IsEmpty ? default : rowOffsets.Slice((row - top) * 4, 8));
                for (int column = left; column < right; column++)
                {
                    int offset = (column - left) * header.BytesPerPixel;
                    uint pixel;
                    if (header.BytesPerPixel == 1)
                    {
                        int index = rowPixels[offset];
                        if (index >= palette.Length) throw new InvalidDataException("Invalid compact colour index.");
                        pixel = palette[index];
                    }
                    else pixel = header.BytesPerPixel == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(rowPixels[offset..]) :
                        0xff000000u | (uint)(rowPixels[offset] | rowPixels[offset + 1] << 8 | rowPixels[offset + 2] << 16);
                    BinaryPrimitives.WriteUInt32LittleEndian(pixels.Slice(((row - y) * width + column - x) * 4, 4), pixel);
                }
            }
        }
        if (!expanded && bpp == 1)
            foreach (byte index in pixels) if (index >= palette.Length) throw new InvalidDataException("Invalid compact colour index.");
        return result;
        }
        catch { if (!ReferenceEquals(result, reusable)) result.ReleaseNative(); throw; }
    }

    internal static CpuTexture ReadSampledRegion(Stream stream, Header header, uint[] palette, int targetWidth, int targetHeight,
        int startX, int startY, int width, int height, bool mirrored, CpuTexture reusable, bool nativePixels = false)
    {
        int bpp = header.BytesPerPixel;
        if (bpp == 1 && (long)width * height + palette.Length * 4 >= (long)width * height * 4) bpp = 4;
        uint[] retainedPalette = bpp == 1 ? palette : null;
        if (reusable?.BytesPerPixel != bpp || reusable.width != width || reusable.height != height || reusable.NativeBacked != nativePixels || !ReferenceEquals(reusable.Palette, retainedPalette)) reusable = null;
        CpuTexture result = reusable ?? new CpuTexture(width, height, bpp, retainedPalette, nativePixels);
        try
        {
        Span<byte> pixels = result.PixelBytes;
        int firstX = (int)((long)startX * header.Width / targetWidth), lastX = (int)((long)(startX + width - 1) * header.Width / targetWidth);
        int left = mirrored ? header.Width - 1 - lastX : firstX, right = mirrored ? header.Width - 1 - firstX : lastX;
        Span<byte> row = stackalloc byte[(right - left + 1) * header.BytesPerPixel];
        int loadedY = -1;
        int advance = header.Width / targetWidth, remainder = header.Width % targetWidth;
        long initial = (long)startX * header.Width;
        int firstY = (int)((long)startY * header.Height / targetHeight), lastY = (int)((long)(startY + height - 1) * header.Height / targetHeight);
        Span<byte> rowOffsets = stackalloc byte[header.Packed ? (lastY - firstY + 2) * 4 : 0];
        if (header.Packed)
        {
            stream.Position = header.Offset + 64L + header.Colors * 4 + firstY * 4L; stream.ReadExactly(rowOffsets);
        }
        for (int dy = 0; dy < height; dy++)
        {
            int sy = (int)((long)(startY + dy) * header.Height / targetHeight);
            if (sy == loadedY)
            {
                pixels.Slice((dy - 1) * width * bpp, width * bpp).CopyTo(pixels.Slice(dy * width * bpp));
                continue;
            }
            if (sy != loadedY)
            {
                ReadRowSlice(stream, header, sy, left, right - left + 1, row, rowOffsets.IsEmpty ? default : rowOffsets.Slice((sy - firstY) * 4, 8)); loadedY = sy;
            }
            int sourceX = (int)(initial / targetWidth), fraction = (int)(initial % targetWidth);
            for (int dx = 0; dx < width; dx++)
            {
                int sx = sourceX;
                if (mirrored) sx = header.Width - 1 - sx;
                int offset = (sx - left) * header.BytesPerPixel, destination = (dy * width + dx) * bpp;
                if (header.BytesPerPixel == 1 && row[offset] >= palette.Length) throw new InvalidDataException("Invalid compact colour index.");
                if (bpp == 1) pixels[destination] = row[offset];
                else if (bpp == 3)
                {
                    pixels[destination] = row[offset]; pixels[destination + 1] = row[offset + 1]; pixels[destination + 2] = row[offset + 2];
                }
                else BinaryPrimitives.WriteUInt32LittleEndian(pixels.Slice(destination, 4), header.BytesPerPixel == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(row[offset..]) : palette[row[offset]]);
                sourceX += advance; fraction += remainder;
                if (fraction >= targetWidth) { sourceX++; fraction -= targetWidth; }
            }
        }
        return result;
        }
        catch { if (!ReferenceEquals(result, reusable)) result.ReleaseNative(); throw; }
    }

    private static void ReadRowSlice(Stream stream, Header header, int row, int x, int width, Span<byte> destination, ReadOnlySpan<byte> offsets)
    {
        int bpp = header.BytesPerPixel;
        if (!header.Packed)
        {
            stream.Position = header.DataOffset + ((long)row * header.Width + x) * bpp;
            stream.ReadExactly(destination); return;
        }
        int start = BinaryPrimitives.ReadInt32LittleEndian(offsets), end = BinaryPrimitives.ReadInt32LittleEndian(offsets[4..]);
        int limit = header.Width * (bpp + 1);
        if (start < 0 || end <= start || end > header.EncodedBytes || end - start > limit) throw new InvalidDataException("Invalid compact row offsets.");
        Span<byte> encoded = stackalloc byte[end - start];
        stream.Position = header.DataOffset + start; stream.ReadExactly(encoded);
        int input = 0, pixel = 0;
        while (input < encoded.Length)
        {
            byte command = encoded[input++]; bool repeat = command >= 128;
            int count = repeat ? (command & 127) + 2 : command + 1;
            int bytes = repeat ? bpp : count * bpp;
            if (pixel + count > header.Width || input + bytes > encoded.Length) throw new InvalidDataException("Invalid compact pixel run.");
            int first = System.Math.Max(pixel, x), last = System.Math.Min(pixel + count, x + width);
            if (last > first)
            {
                Span<byte> visible = destination.Slice((first - x) * bpp, (last - first) * bpp);
                if (!repeat) encoded.Slice(input + (first - pixel) * bpp, visible.Length).CopyTo(visible);
                else if (bpp == 1) visible.Fill(encoded[input]);
                else for (int i = 0; i < visible.Length; i += bpp) encoded.Slice(input, bpp).CopyTo(visible.Slice(i, bpp));
            }
            input += bytes; pixel += count;
            if (pixel >= x + width && x + width < header.Width) return;
        }
        if (pixel != header.Width) throw new InvalidDataException("Truncated compact pixel row.");
    }

    internal sealed class Analysis
    {
        internal readonly Dictionary<uint, byte> Colors = new();
        internal bool Indexed = true, Opaque = true;
        internal void Add(ReadOnlySpan<byte> rgba)
        {
            for (int i = 0; i < rgba.Length; i += 4)
            {
                if (rgba[i + 3] != 255) Opaque = false;
                if (!Indexed) continue;
                uint pixel = BinaryPrimitives.ReadUInt32LittleEndian(rgba[i..]);
                if (Colors.ContainsKey(pixel)) continue;
                if (Colors.Count == 256) { Indexed = false; Colors.Clear(); }
                else Colors.Add(pixel, (byte)Colors.Count);
            }
        }
    }

    internal static void Convert(Stream rgba, Stream output, long originalBytes = 0, long originalTime = 0, int prefix = -1, Analysis analysis = null, int presentationGeneration = -1)
    {
        Span<byte> original = stackalloc byte[20]; rgba.Position = 0; rgba.ReadExactly(original);
        if (!original[..4].SequenceEqual("RGBA"u8)) throw new InvalidDataException("Invalid source raster.");
        int w = BinaryPrimitives.ReadInt32LittleEndian(original[4..]), h = BinaryPrimitives.ReadInt32LittleEndian(original[8..]);
        if (w <= 0 || h <= 0 || w > 4096 || h > 4096 || rgba.Length != 20L + (long)w * h * 4) throw new InvalidDataException("Invalid source raster dimensions.");
        Span<byte> block = stackalloc byte[4096], packed = stackalloc byte[1024];
        if (analysis == null)
        {
            analysis = new Analysis();
            long remaining = (long)w * h * 4;
            while (remaining > 0)
            {
                int count = (int)System.Math.Min(block.Length, remaining); rgba.ReadExactly(block[..count]); remaining -= count;
                analysis.Add(block[..count]);
            }
        }
        var colors = analysis.Colors; bool indexed = analysis.Indexed, opaque = analysis.Opaque;
        int bpp = indexed && (long)w * h + colors.Count * 4 < (long)w * h * (opaque ? 3 : 4) ? 1 : opaque ? 3 : 4;
        int paletteCount = bpp == 1 ? colors.Count : 0;
        Span<byte> header = stackalloc byte[64]; header.Clear(); "CPX3"u8.CopyTo(header); header[52] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], w); BinaryPrimitives.WriteInt32LittleEndian(header[8..], h);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], bpp); BinaryPrimitives.WriteInt32LittleEndian(header[16..], paletteCount);
        original[12..20].CopyTo(header[20..]);
        BinaryPrimitives.WriteInt64LittleEndian(header[28..], originalBytes); BinaryPrimitives.WriteInt64LittleEndian(header[36..], originalTime);
        int offset = prefix < 0 ? 0 : 1;
        output.Position = 0; if (offset != 0) output.WriteByte((byte)prefix); output.Write(header);
        if (bpp == 1)
        {
            foreach (var pair in colors) BinaryPrimitives.WriteUInt32LittleEndian(packed.Slice(pair.Value * 4, 4), pair.Key);
            output.Write(packed[..(paletteCount * 4)]);
        }
        long table = offset + 64L + paletteCount * 4, dataOffset = table + (h + 1L) * 4;
        output.SetLength(dataOffset); output.Position = dataOffset;
        Span<byte> sourceRow = stackalloc byte[w * 4], pixelRow = stackalloc byte[w * bpp];
        Span<byte> offsetBytes = stackalloc byte[4];
        rgba.Position = 20;
        for (int row = 0; row < h; row++)
        {
            PresentationState.CheckGeneration(presentationGeneration);
            rgba.ReadExactly(sourceRow);
            int destination = 0;
            for (int i = 0; i < sourceRow.Length; i += 4)
            {
                if (bpp == 1) pixelRow[destination++] = colors[BinaryPrimitives.ReadUInt32LittleEndian(sourceRow[i..])];
                else
                {
                    pixelRow[destination++] = sourceRow[i]; pixelRow[destination++] = sourceRow[i + 1]; pixelRow[destination++] = sourceRow[i + 2];
                    if (bpp == 4) pixelRow[destination++] = sourceRow[i + 3];
                }
            }
            long position = output.Position;
            BinaryPrimitives.WriteInt32LittleEndian(offsetBytes, checked((int)(position - dataOffset)));
            output.Position = table + row * 4L; output.Write(offsetBytes); output.Position = position;
            WritePackedRow(output, pixelRow, bpp);
        }
        long endPosition = output.Position;
        BinaryPrimitives.WriteInt32LittleEndian(offsetBytes, checked((int)(endPosition - dataOffset)));
        output.Position = table + h * 4L; output.Write(offsetBytes);
        BinaryPrimitives.WriteInt64LittleEndian(header[44..], endPosition - dataOffset); output.Position = offset; output.Write(header);
        output.SetLength(endPosition); output.Position = endPosition;
        long rawOffset = offset + 64L + paletteCount * 4;
        if (endPosition >= rawOffset + (long)w * h * bpp)
        {
            header[52] = 0; header[44..52].Clear();
            output.Position = offset; output.Write(header); output.Position = rawOffset;
            rgba.Position = 20;
            for (int row = 0; row < h; row++)
            {
                PresentationState.CheckGeneration(presentationGeneration);
                rgba.ReadExactly(sourceRow);
                int destination = 0;
                for (int i = 0; i < sourceRow.Length; i += 4)
                {
                    if (bpp == 1) pixelRow[destination++] = colors[BinaryPrimitives.ReadUInt32LittleEndian(sourceRow[i..])];
                    else
                    {
                        sourceRow.Slice(i, bpp).CopyTo(pixelRow.Slice(destination, bpp)); destination += bpp;
                    }
                }
                output.Write(pixelRow);
            }
            output.SetLength(output.Position);
        }
    }

    private static void WritePackedRow(Stream output, ReadOnlySpan<byte> pixels, int bpp)
    {
        int count = pixels.Length / bpp, position = 0;
        while (position < count)
        {
            int run = 1;
            while (position + run < count && run < 129 && pixels.Slice(position * bpp, bpp).SequenceEqual(pixels.Slice((position + run) * bpp, bpp))) run++;
            if (run >= 2)
            {
                output.WriteByte((byte)(128 + run - 2)); output.Write(pixels.Slice(position * bpp, bpp)); position += run;
            }
            else
            {
                int start = position++;
                while (position < count && position - start < 128)
                {
                    if (position + 1 < count && pixels.Slice(position * bpp, bpp).SequenceEqual(pixels.Slice((position + 1) * bpp, bpp))) break;
                    position++;
                }
                output.WriteByte((byte)(position - start - 1)); output.Write(pixels.Slice(start * bpp, (position - start) * bpp));
            }
        }
    }

    public static void Compile(string pngPath, string outputPath)
    {
        string temporary = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var info = new FileInfo(pngPath);
            using (var png = File.OpenRead(pngPath))
            using (var rgba = new FileStream(temporary + ".rows", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                var analysis = new Analysis();
                PngCodec.WriteRaster(png, rgba, out _, out _, out _, out _, analysis);
                Convert(rgba, output, info.Length, info.LastWriteTimeUtc.Ticks, analysis: analysis);
            }
            File.Move(temporary, outputPath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void Compile(Stream png, string temporary, long originalBytes, int prefix = -1, int presentationGeneration = -1)
    {
        PresentationState.CheckGeneration(presentationGeneration);
        using var rgba = new FileStream(temporary + ".rows", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
        using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite);
        var analysis = new Analysis();
        PngCodec.WriteRaster(png, rgba, out _, out _, out _, out _, analysis, presentationGeneration);
        Convert(rgba, output, originalBytes, prefix: prefix, analysis: analysis, presentationGeneration: presentationGeneration);
    }

    internal static byte[] Decode(byte[] data, out int width, out int height)
    {
        width = height = 0;
        using var stream = new MemoryStream(data, writable: false);
        if (!TryReadHeader(stream, out var header)) return null;
        uint[] palette = ReadPalette(stream, header);
        CpuTexture pixels = ReadRegion(stream, header, palette, 0, 0, header.Width, header.Height, null, forceRgba: true);
        width = header.Width; height = header.Height;
        return pixels.Data;
    }
}
