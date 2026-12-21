using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

public sealed class BitmapFontMetrics
{
    public readonly struct Glyph
    {
        public readonly short X, Y, Width, Height;
        public Glyph(short x, short y, short width, short height)
        {
            X = x; Y = y; Width = width; Height = height;
        }
    }

    private static readonly Dictionary<string, BitmapFontMetrics> Tables =
        new Dictionary<string, BitmapFontMetrics>(StringComparer.OrdinalIgnoreCase);

    public readonly Glyph[] Glyphs;
    public readonly int Height;

    private BitmapFontMetrics(Glyph[] glyphs, int height)
    {
        Glyphs = glyphs;
        Height = height;
    }

    public static BitmapFontMetrics Get(string resourcePath)
    {
        string key = AssetCatalog.Zoom + ":" + resourcePath;
        lock (Tables)
        {
            if (Tables.TryGetValue(key, out BitmapFontMetrics table)) return table;
            string dataKey = resourcePath.Trim().TrimStart('/');
            if (dataKey.StartsWith("myfont/", StringComparison.OrdinalIgnoreCase))
                dataKey = "res/" + dataKey;
            byte[] bytes = AssetCatalog.LoadDataBytes(dataKey);
            if (bytes == null || bytes.Length < 2)
                throw new InvalidDataException("Missing bitmap font metrics: " + resourcePath);
            int count = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(0, 2));
            if (count < 0 || 2L + (long)count * 8 > bytes.Length)
                throw new InvalidDataException("Invalid bitmap font metrics: " + resourcePath);
            Glyph[] glyphs = new Glyph[count];
            int height = 0;
            for (int i = 0, offset = 2; i < count; i++, offset += 8)
            {
                short x = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(offset, 2));
                short y = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(offset + 2, 2));
                short width = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(offset + 4, 2));
                short glyphHeight = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(offset + 6, 2));
                glyphs[i] = new Glyph(x, y, width, glyphHeight);
                if (glyphHeight > height) height = glyphHeight;
            }
            table = new BitmapFontMetrics(glyphs, height);
            Tables.Add(key, table);
            return table;
        }
    }
}
