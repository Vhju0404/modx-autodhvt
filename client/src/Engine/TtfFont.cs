using System;
using System.Collections.Generic;
using StbTrueTypeSharp;

public static unsafe class TtfFont
{
    public const int MaximumCachedGlyphs = 512;
    public const int MaximumCachedMaskBytes = 256 * 1024;

    internal struct CachedGlyph
    {
        public G Glyph;
        public LinkedListNode<int> Node;
        public long Seen;
    }
    public struct G
    {
        public byte[] mask;
        internal OwnedPixelBuffer nativeMask;
        public bool HasMask => mask != null || nativeMask?.IsClosed == false;
        internal int MaskBytes => mask?.Length ?? (nativeMask?.IsClosed == false ? nativeMask.Length : 0);
        internal void Release() => nativeMask?.Dispose();
        internal MaskLease AcquireMask() => new(this);
        public int w, h;
        public int ox, oy;
        public float adv;
    }
    internal readonly ref struct MaskLease
    {
        private readonly OwnedPixelBuffer.Lease lease;
        internal readonly ReadOnlySpan<byte> Bytes;
        internal MaskLease(G glyph)
        {
            lease = glyph.nativeMask == null ? default : glyph.nativeMask.Acquire();
            Bytes = glyph.nativeMask == null ? glyph.mask : lease.Bytes;
        }
        public void Dispose() => lease.Dispose();
    }

    public sealed class Face
    {
        public string name;
        public int px;
        internal int zoom;
        public StbTrueType.stbtt_fontinfo info;
        public float scale;
        public float ascent;
        public float descent;
        public float lineSpacing;
        internal readonly Dictionary<int, CachedGlyph> glyphs = new();
        internal readonly LinkedList<int> recency = new();
        internal int maskBytes;
        public int CachedGlyphCount { get { lock (glyphs) return glyphs.Count; } }
        public int CachedMaskBytes { get { lock (glyphs) return maskBytes; } }
        public G space;
        internal FontAdvances advances;
        internal long NativeSeen;
        internal bool NativeMasksOwned;
        internal FontGlyphPack pack;
        internal bool PackUnavailable;
        internal long PackSeen;
    }

    private static readonly Dictionary<string, Face> cache = new Dictionary<string, Face>();
    private static readonly Dictionary<string, OwnedPixelBuffer> nativePins = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, FontAdvances> advances = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> nativeLengths = new(StringComparer.Ordinal);
    private static readonly List<string> unusedFonts = new();
    private static readonly HashSet<OwnedPixelBuffer> transientMasks = new();
    internal static long NativeFontBytes;
    internal static long NativeFontReads;
    internal static (int Faces, int Glyphs, long Masks, long Advances, long Outlines, long ManagedMasks, long NativeMasks) GetMemorySnapshot()
    {
        lock (cache)
        {
            int glyphs = 0; long masks = 0, metricBytes = 0, managed = 0, native = 0;
            foreach (Face face in cache.Values) lock (face.glyphs)
            {
                glyphs += face.glyphs.Count; masks += face.maskBytes;
                foreach (var glyph in face.glyphs.Values) { managed += glyph.Glyph.mask?.Length ?? 0; if (glyph.Glyph.nativeMask?.IsClosed == false) native += glyph.Glyph.nativeMask.Length; }
            }
            foreach (var buffer in transientMasks) if (!buffer.IsClosed) { native += buffer.Length; masks += buffer.Length; }
            foreach (FontAdvances metrics in advances.Values) metricBytes += metrics.Bytes;
            return (cache.Count, glyphs, masks, metricBytes, NativeFontBytes, managed, native);
        }
    }
    private static long renderFrame;
    private static readonly List<int> expiredGlyphs = new();

    internal static void BeginFrame() { lock (cache) renderFrame++; }

    internal static void EndFrame()
    {
        lock (cache)
        {
            foreach (Face face in cache.Values)
                lock (face.glyphs)
                {
                    expiredGlyphs.Clear();
                    if (face.pack != null && renderFrame - face.PackSeen > 300) { face.pack.Dispose(); face.pack = null; }
                    foreach (var pair in face.glyphs)
                        if (renderFrame - pair.Value.Seen > 300) expiredGlyphs.Add(pair.Key);
                    foreach (int index in expiredGlyphs)
                    {
                        CachedGlyph glyph = face.glyphs[index];
                        face.maskBytes -= glyph.Glyph.MaskBytes;
                        glyph.Glyph.Release();
                        face.recency.Remove(glyph.Node); face.glyphs.Remove(index);
                    }
                    expiredGlyphs.Clear();
                }
            unusedFonts.Clear();
            foreach (var mask in transientMasks) mask.Dispose(); transientMasks.Clear();
            foreach (string name in nativePins.Keys)
            {
                bool visible = false;
                foreach (Face face in cache.Values) if (face.name == name && renderFrame - face.NativeSeen <= 300) { visible = true; break; }
                if (!visible) unusedFonts.Add(name);
            }
            foreach (string name in unusedFonts) ReleaseNative(name);
            unusedFonts.Clear();
        }
    }

    public static readonly int[] ChelthmSizes = { 0, 8, 16, 24, 34 };
    public static readonly int[] BarmenebSizes = { 0, 11, 19, 28, 39 };
    public static readonly int[] StaccatoSizes = { 0, 13, 22, 35, 45 };

    public static int[] SizesFor(string fontName)
    {
        if (fontName == "barmeneb") return BarmenebSizes;
        if (fontName == "staccato") return StaccatoSizes;
        return ChelthmSizes;
    }

    public static Face Get(string fontName, int zoom)
    {
        string key = fontName + "@" + zoom;
        lock (cache)
        {
            Face f;
            if (cache.TryGetValue(key, out f))
            {
                if (f.NativeMasksOwned != Image.NativePixels) { ClearGlyphs(f); f.NativeMasksOwned = Image.NativePixels; }
                return f;
            }
            if (!PresentationState.Active) return null;
            int px = SizesFor(fontName)[zoom];
            if (px <= 0) return null;
            f = new Face();
            f.name = fontName;
            f.NativeMasksOwned = Image.NativePixels;
            f.px = px;
            f.zoom = zoom;
            if (!advances.TryGetValue(fontName, out f.advances))
            {
                f.advances = FontAdvances.Load(fontName);
                advances.Add(fontName, f.advances);
            }
            f.scale = (float)px / (f.advances.Ascent - f.advances.Descent);
            try
            {
                byte[] js = AssetCatalog.LoadAssetFile("fonts/fontsys/x" + zoom + "/" + fontName + ".json");
                if (js != null)
                {
                    var metrics = FontMetricsReader.Parse(js);
                    f.ascent = metrics.Ascent;
                    f.descent = metrics.Descent;
                    f.lineSpacing = metrics.LineSpacing;
                }
            }
            catch (Exception) { }
            if (f.ascent > 0f && f.descent < 0f)
            {
                int unitsHeight = f.advances.Ascent - f.advances.Descent;
                if (unitsHeight > 0) f.scale = (f.ascent - f.descent) / unitsHeight;
            }
            if (f.lineSpacing <= 0f)
            {
                int asc = f.advances.Ascent, desc = f.advances.Descent, gap = f.advances.Gap;
                f.ascent = asc * f.scale;
                f.descent = desc * f.scale;
                f.lineSpacing = (asc - desc + gap) * f.scale;
            }
            f.space = new G { adv = f.advances.Advance(32) * f.scale };
            cache[key] = f;
            return f;
        }
    }

    public static void CompileGlyphs(string ttfPath)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(ttfPath);
        FontAdvances.Compile(ttfPath);
        FontAdvances metrics = FontAdvances.LoadDirectory(System.IO.Path.GetDirectoryName(ttfPath), name);
        for (int zoom = 1; zoom <= 4; zoom++)
        {
            float scale = (float)SizesFor(name)[zoom] / (metrics.Ascent - metrics.Descent);
            string json = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ttfPath), "fontsys", "x" + zoom, name + ".json");
            if (System.IO.File.Exists(json))
            {
                var document = FontMetricsReader.Parse(System.IO.File.ReadAllBytes(json));
                float ascent = document.Ascent, descent = document.Descent;
                if (ascent > 0 && descent < 0) scale = (ascent - descent) / (metrics.Ascent - metrics.Descent);
            }
            FontGlyphPack.Compile(ttfPath, zoom, scale);
        }
    }

    public static G GetGlyph(Face f, int cp)
        => GetGlyphCore(f, cp, null, 0, 0);

    public static G GetGlyphForClip(Face f, int cp, CpuFrame frame, int pen, int baseline)
        => GetGlyphCore(f, cp, frame, pen, baseline);

    private static G GetGlyphCore(Face f, int cp, CpuFrame frame, int pen, int baseline)
    {
        lock (cache) return GetGlyphLocked(f, cp, frame, pen, baseline);
    }

    private static G GetGlyphLocked(Face f, int cp, CpuFrame frame, int pen, int baseline)
    {
        if (f == null || !PresentationState.Active) return default(G);
        lock (f.glyphs)
        {
            int glyphIndex = f.advances.Glyph(cp);
            if (f.glyphs.TryGetValue(glyphIndex, out CachedGlyph cached))
            {
                if (frame != null && (pen + cached.Glyph.ox + cached.Glyph.w <= frame.ClipX ||
                    baseline + cached.Glyph.oy + cached.Glyph.h <= frame.ClipY ||
                    pen + cached.Glyph.ox >= frame.ClipX + frame.ClipW ||
                    baseline + cached.Glyph.oy >= frame.ClipY + frame.ClipH))
                    return new G { adv = cached.Glyph.adv };
                if (cached.Seen != renderFrame) { cached.Seen = renderFrame; f.glyphs[glyphIndex] = cached; }
                if (!ReferenceEquals(f.recency.Last, cached.Node)) { f.recency.Remove(cached.Node); f.recency.AddLast(cached.Node); }
                return cached.Glyph;
            }
            G g;
            if (!f.PackUnavailable && f.zoom != 0)
            {
                if (f.pack == null) f.pack = FontGlyphPack.TryOpen(f.name, f.zoom, f.scale);
                if (f.pack == null) f.PackUnavailable = true;
            }
            if (f.pack != null)
            {
                f.PackSeen = renderFrame;
                g = f.pack.Describe(glyphIndex, f.scale, out long offset);
                if (frame != null && (pen + g.ox + g.w <= frame.ClipX || baseline + g.oy + g.h <= frame.ClipY ||
                    pen + g.ox >= frame.ClipX + frame.ClipW || baseline + g.oy >= frame.ClipY + frame.ClipH))
                    return new G { adv = g.adv };
                int maskBytes = checked(g.w * g.h);
                if (maskBytes != 0)
                {
                    if (f.NativeMasksOwned)
                    {
                        var buffer = new OwnedPixelBuffer(maskBytes);
                        try { f.pack.ReadMask(offset, buffer.Bytes); g.nativeMask = buffer; }
                        catch { buffer.Dispose(); throw; }
                    }
                    else { g.mask = new byte[maskBytes]; f.pack.ReadMask(offset, g.mask); }
                }
            }
            else
            {
                RestoreNative(f);
                if (f.info == null) return new G { adv = f.advances.Advance(cp) * f.scale };
                f.NativeSeen = renderFrame;
                g = default;
                int adv, lsb;
                StbTrueType.stbtt_GetGlyphHMetrics(f.info, glyphIndex, &adv, &lsb);
                g.adv = adv * f.scale;
                int left, top, right, bottom;
                StbTrueType.stbtt_GetGlyphBitmapBox(f.info, glyphIndex, f.scale, f.scale,
                    &left, &top, &right, &bottom);
                if (frame != null)
                {
                    if (pen + right <= frame.ClipX || baseline + bottom <= frame.ClipY ||
                        pen + left >= frame.ClipX + frame.ClipW || baseline + top >= frame.ClipY + frame.ClipH)
                        return g;
                }
                if (f.NativeMasksOwned && right > left && bottom > top)
                {
                    g.w = right - left; g.h = bottom - top; g.ox = left; g.oy = top;
                    var buffer = new OwnedPixelBuffer(checked(g.w * g.h));
                    try
                    {
                        buffer.Bytes.Clear();
                        fixed (byte* output = buffer.Bytes) StbTrueType.stbtt_MakeGlyphBitmap(f.info, output, g.w, g.h, g.w, f.scale, f.scale, glyphIndex);
                        g.nativeMask = buffer;
                    }
                    catch { buffer.Dispose(); throw; }
                }
                else if (!f.NativeMasksOwned)
                {
                    int w, h, x0, y0;
                    byte* bmp = StbTrueType.stbtt_GetGlyphBitmap(f.info, f.scale, f.scale, glyphIndex, &w, &h, &x0, &y0);
                    try
                    {
                        if (bmp != null && w > 0 && h > 0)
                        {
                            g.w = w; g.h = h; g.ox = x0; g.oy = y0;
                            g.mask = new ReadOnlySpan<byte>(bmp, checked(w * h)).ToArray();
                        }
                    }
                    finally { if (bmp != null) StbTrueType.stbtt_FreeBitmap(bmp, null); }
                }
            }
            int bytes = g.MaskBytes;
            if (bytes > MaximumCachedMaskBytes) { if (g.nativeMask != null) transientMasks.Add(g.nativeMask); return g; }
            while (f.glyphs.Count >= MaximumCachedGlyphs || f.maskBytes + bytes > MaximumCachedMaskBytes)
            {
                int oldest = f.recency.First.Value;
                f.maskBytes -= f.glyphs[oldest].Glyph.MaskBytes;
                f.glyphs[oldest].Glyph.Release();
                f.glyphs.Remove(oldest);
                f.recency.RemoveFirst();
            }
            f.glyphs.Add(glyphIndex, new CachedGlyph { Glyph = g, Node = f.recency.AddLast(glyphIndex), Seen = renderFrame });
            f.maskBytes += bytes;
            return g;
        }
    }

    public static float AdvanceOf(Face f, string s)
    {
        if (f == null || s == null) return 0f;
        float total = 0f;
        for (int i = 0; i < s.Length; i++)
        {
            int cp = s[i];
            if (cp >= 0xD800 && cp <= 0xDBFF && i + 1 < s.Length)
            {
                int lo = s[i + 1];
                if (lo >= 0xDC00 && lo <= 0xDFFF)
                {
                    cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00);
                    i++;
                }
            }
            int advance = f.advances.Advance(cp);
            float scaled = advance * f.scale;
            total += scaled > 0f ? scaled : f.space.adv;
        }
        return total;
    }

    internal static void SuspendPresentation()
    {
        lock (cache)
        {
            foreach (Face face in cache.Values) { ClearGlyphs(face); face.info = null; face.pack?.Dispose(); face.pack = null; }
            foreach (var mask in transientMasks) mask.Dispose(); transientMasks.Clear(); transientMasks.TrimExcess();
            foreach (OwnedPixelBuffer pointer in nativePins.Values) pointer.Dispose();
            nativePins.Clear(); NativeFontBytes = 0; expiredGlyphs.Clear(); expiredGlyphs.TrimExcess();
            nativeLengths.Clear();
        }
    }
    private static void ClearGlyphs(Face face)
    {
        lock (face.glyphs)
        {
            foreach (var glyph in face.glyphs.Values) glyph.Glyph.Release();
            face.glyphs.Clear(); face.glyphs.TrimExcess(); face.recency.Clear(); face.maskBytes = 0;
        }
    }
    private static void RestoreNative(Face face)
    {
        lock (cache)
        {
            if (face.info != null || !PresentationState.Active) return;
            if (!nativePins.TryGetValue(face.name, out OwnedPixelBuffer pointer))
            {
                using var stream = new System.IO.FileStream(System.IO.Path.Combine(AssetCatalog.Root, "fonts", face.name + ".ttf"),
                    System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read, 1);
                int length = checked((int)stream.Length);
                pointer = new OwnedPixelBuffer(length);
                try { stream.ReadExactly(pointer.Bytes); }
                catch { pointer.Dispose(); throw; }
                NativeFontReads++;
                nativePins.Add(face.name, pointer); nativeLengths.Add(face.name, length); NativeFontBytes += length;
            }
            face.info = new StbTrueType.stbtt_fontinfo();
            if (StbTrueType.stbtt_InitFont(face.info, (byte*)pointer.DangerousGetHandle(), 0) == 0) throw new System.IO.InvalidDataException(face.name);
        }
    }
    private static void ReleaseNative(string name)
    {
        foreach (Face face in cache.Values) if (face.name == name) face.info = null;
        nativePins[name].Dispose(); nativePins.Remove(name);
        NativeFontBytes -= nativeLengths[name]; nativeLengths.Remove(name);
    }
}
