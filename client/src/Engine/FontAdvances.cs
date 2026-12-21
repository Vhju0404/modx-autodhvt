using System;
using System.IO;
using System.Buffers.Binary;
using StbTrueTypeSharp;

public sealed class FontAdvances
{
    private uint[] points;
    private ushort[] widths;
    private ushort[] glyphs;
    private ushort missing;
    internal int Ascent, Descent, Gap;
    internal int Bytes => points.Length * 4 + widths.Length * 2 + glyphs.Length * 2;
    internal int Glyph(int point)
    {
        int index = Array.BinarySearch(points, (uint)point);
        return index < 0 ? 0 : glyphs[index];
    }
    internal int Advance(int point)
    {
        int index = Array.BinarySearch(points, (uint)point);
        return index < 0 ? missing : widths[index];
    }
    internal static FontAdvances Load(string name)
    {
        if (!PresentationState.Active) return null;
        return LoadDirectory(Path.Combine(AssetCatalog.Root, "fonts"), name);
    }
    internal static FontAdvances LoadDirectory(string directory, string name)
    {
        using var stream = File.OpenRead(Path.Combine(directory, name + ".adv"));
        Span<byte> header = stackalloc byte[24]; stream.ReadExactly(header);
        int count = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        if (!header[..4].SequenceEqual("ADV3"u8) || count < 0 || count > 0x110000 || stream.Length != 24L + count * 8L) throw new InvalidDataException("Invalid font advances.");
        var result = new FontAdvances { missing = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]), points = new uint[count], widths = new ushort[count], glyphs = new ushort[count],
            Ascent = BinaryPrimitives.ReadInt32LittleEndian(header[12..]), Descent = BinaryPrimitives.ReadInt32LittleEndian(header[16..]), Gap = BinaryPrimitives.ReadInt32LittleEndian(header[20..]) };
        Span<byte> block = stackalloc byte[8];
        for (int i = 0; i < count; i++)
        {
            stream.ReadExactly(block); result.points[i] = BinaryPrimitives.ReadUInt32LittleEndian(block);
            result.widths[i] = BinaryPrimitives.ReadUInt16LittleEndian(block[4..]);
            result.glyphs[i] = BinaryPrimitives.ReadUInt16LittleEndian(block[6..]);
            if (result.points[i] > 0x10ffff || i > 0 && result.points[i] <= result.points[i - 1]) throw new InvalidDataException("Unsorted font advances.");
        }
        return result;
    }
    public static unsafe void Compile(string ttfPath)
    {
        byte[] bytes = File.ReadAllBytes(ttfPath);
        fixed (byte* pointer = bytes)
        {
            var info = new StbTrueType.stbtt_fontinfo();
            if (StbTrueType.stbtt_InitFont(info, pointer, 0) == 0) throw new InvalidDataException(ttfPath);
            string target = Path.ChangeExtension(ttfPath, ".adv");
            using var stream = File.Create(target);
            int advance, bearing, count = 0;
            StbTrueType.stbtt_GetGlyphHMetrics(info, 0, &advance, &bearing);
            Span<byte> header = stackalloc byte[24]; header.Clear(); "ADV3"u8.CopyTo(header);
            int asc, desc, gap; StbTrueType.stbtt_GetFontVMetrics(info, &asc, &desc, &gap);
            BinaryPrimitives.WriteInt32LittleEndian(header[12..], asc); BinaryPrimitives.WriteInt32LittleEndian(header[16..], desc); BinaryPrimitives.WriteInt32LittleEndian(header[20..], gap);
            BinaryPrimitives.WriteUInt16LittleEndian(header[4..], checked((ushort)advance)); stream.Write(header);
            Span<byte> record = stackalloc byte[8];
            for (int cp = 0; cp <= 0x10ffff; cp++)
            {
                int glyph = StbTrueType.stbtt_FindGlyphIndex(info, cp);
                if (glyph == 0) continue;
                StbTrueType.stbtt_GetGlyphHMetrics(info, glyph, &advance, &bearing);
                BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)cp);
                BinaryPrimitives.WriteUInt16LittleEndian(record[4..], checked((ushort)advance));
                BinaryPrimitives.WriteUInt16LittleEndian(record[6..], checked((ushort)glyph)); stream.Write(record); count++;
            }
            BinaryPrimitives.WriteInt32LittleEndian(header[8..], count); stream.Position = 0; stream.Write(header);
        }
    }
}
