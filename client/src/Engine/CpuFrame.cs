using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

public sealed class CpuFrame
{
    public int W;
    public int H;
    public int[] Pix = null!;
    private IntPtr surfacePixels;
    private int surfacePitch;
    private bool bgr24Surface;
    private OwnedPixelBuffer ownedPixels;
    public long ManagedPixelBytes => (Pix?.LongLength ?? 0) * sizeof(int);
    public long NativePixelBytes => ownedPixels?.IsClosed == false ? ownedPixels.Length : 0;
    internal unsafe Span<int> Pixels => bgr24Surface ? throw new InvalidOperationException("RGB24 has no duplicate ARGB framebuffer.") : surfacePixels != IntPtr.Zero
        ? new Span<int>((void*)surfacePixels, checked(W * H))
        : ownedPixels?.IsClosed == false ? MemoryMarshal.Cast<byte, int>(ownedPixels.Bytes)
        : Pix != null ? Pix.AsSpan() : throw new InvalidOperationException("Framebuffer is not bound to a render surface.");

    public int ClipX, ClipY, ClipW, ClipH;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DivideBy255(int value) => (value + 1 + (value >> 8)) >> 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ReadSourcePixel(ReadOnlySpan<byte> source, int index, int bytesPerPixel, uint[] palette)
    {
        if (bytesPerPixel == 1) return palette[source[index]];
        int offset = index * bytesPerPixel;
        uint rgb = (uint)(source[offset] | source[offset + 1] << 8 | source[offset + 2] << 16);
        return rgb | (bytesPerPixel == 3 ? 0xff000000u : (uint)source[offset + 3] << 24);
    }

    public CpuFrame(int w, int h) : this(w, h, true) { }

    internal CpuFrame(int w, int h, bool allocatePixels)
    {
        W = System.Math.Max(1, w); H = System.Math.Max(1, h);
        if (allocatePixels) Pix = new int[checked(W * H)];
        ResetClip();
    }

    internal void BindSurface(IntPtr pixels) => BindSurface(pixels, checked(W * sizeof(int)), false);
    internal void BindSurface(IntPtr pixels, int pitch, bool bgr24)
    {
        if (pixels == IntPtr.Zero || Pix != null || ownedPixels != null || surfacePixels != IntPtr.Zero || pitch < checked(W * (bgr24 ? 3 : 4)))
            throw new InvalidOperationException("Invalid framebuffer surface ownership.");
        surfacePixels = pixels; surfacePitch = pitch; bgr24Surface = bgr24;
    }
    internal void UnbindSurface() { surfacePixels = IntPtr.Zero; surfacePitch = 0; bgr24Surface = false; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private unsafe Span<T> PixelRow<T>(int y) where T : unmanaged, IFramePixel<T>
    {
        if (surfacePixels != IntPtr.Zero) return new Span<T>((byte*)surfacePixels + y * surfacePitch, W);
        return MemoryMarshal.Cast<int, T>(Pixels.Slice(y * W, W));
    }
    internal int ReadPixel(int x, int y)
    {
        if ((uint)x >= (uint)W || (uint)y >= (uint)H) throw new ArgumentOutOfRangeException();
        return bgr24Surface ? Bgr24Pixel.Read(in PixelRow<Bgr24Pixel>(y)[x]) : Argb32Pixel.Read(in PixelRow<Argb32Pixel>(y)[x]);
    }
    internal void CopyArgb(Span<int> destination)
    {
        if (destination.Length != checked(W * H)) throw new ArgumentException("Framebuffer snapshot dimensions changed.");
        if (!bgr24Surface) { Pixels.CopyTo(destination); return; }
        for (int y = 0; y < H; y++)
        {
            Span<Bgr24Pixel> row = PixelRow<Bgr24Pixel>(y);
            for (int x = 0; x < W; x++) destination[y * W + x] = Bgr24Pixel.Read(in row[x]);
        }
    }
    internal void ReleaseStorage()
    {
        if (surfacePixels != IntPtr.Zero) throw new InvalidOperationException("Cannot release a locked framebuffer.");
        Pix = null;
        ownedPixels?.Dispose(); ownedPixels = null;
    }

    internal void AllocatePresenterStorage()
    {
        if (surfacePixels != IntPtr.Zero) throw new InvalidOperationException("Cannot replace a locked framebuffer.");
        var replacement = new OwnedPixelBuffer(checked(W * H * sizeof(int)));
        replacement.Bytes.Clear();
        ReleaseStorage(); ownedPixels = replacement;
        ResetClip();
    }

    public void Resize(int w, int h)
    {
        if (surfacePixels != IntPtr.Zero) throw new InvalidOperationException("Cannot resize a locked render surface.");
        if (w < 1) w = 1;
        if (h < 1) h = 1;
        var replacement = new int[checked(w * h)];
        ReleaseStorage(); W = w; H = h;
        Pix = replacement;
        ResetClip();
    }

    public void ResetClip()
    {
        ClipX = 0; ClipY = 0; ClipW = W; ClipH = H;
    }

    public void Clear(int rgb)
    {
        int v = unchecked((int)(0xFF000000u | ((uint)rgb & 0xFFFFFFu)));
        if (!bgr24Surface) { Pixels.Fill(v); return; }
        for (int y = 0; y < H; y++) Bgr24Pixel.Fill(PixelRow<Bgr24Pixel>(y), v);
    }

    public void FillRect(int x, int y, int w, int h, int r, int g, int b, int a)
    {
        if (bgr24Surface) FillRectCore<Bgr24Pixel>(x, y, w, h, r, g, b, a);
        else FillRectCore<Argb32Pixel>(x, y, w, h, r, g, b, a);
    }
    private void FillRectCore<T>(int x, int y, int w, int h, int r, int g, int b, int a) where T : unmanaged, IFramePixel<T>
    {
        if (w <= 0 || h <= 0 || a <= 0) return;
        if (x < ClipX) { w -= ClipX - x; x = ClipX; }
        if (y < ClipY) { h -= ClipY - y; y = ClipY; }
        int x2 = ClipX + ClipW, y2 = ClipY + ClipH;
        if (x + w > x2) w = x2 - x;
        if (y + h > y2) h = y2 - y;
        if (w <= 0 || h <= 0) return;
        if (a >= 255)
        {
            int v = unchecked((int)(0xFF000000u | ((uint)((r << 16) | (g << 8) | b) & 0xFFFFFFu)));
            for (int j = 0; j < h; j++)
            {
                T.Fill(PixelRow<T>(y + j).Slice(x, w), v);
            }
            return;
        }
        int inv = 255 - a;
        int sr = r * a, sg = g * a, sb = b * a;
        for (int j = 0; j < h; j++)
        {
            Span<T> p = PixelRow<T>(y + j).Slice(x, w);
            for (int i = 0; i < w; i++)
            {
                T.BlendPremultiplied(ref p[i], sr, sg, sb, inv);
            }
        }
    }

    public void Line(int x1, int y1, int x2, int y2, int r, int g, int b, int a)
    {
        if (a <= 0) return;
        if (x1 == x2) { FillRect(x1, y1 < y2 ? y1 : y2, 1, (y1 < y2 ? y2 - y1 : y1 - y2) + 1, r, g, b, a); return; }
        if (y1 == y2) { FillRect(x1 < x2 ? x1 : x2, y1, (x1 < x2 ? x2 - x1 : x1 - x2) + 1, 1, r, g, b, a); return; }
        if (bgr24Surface) LineCore<Bgr24Pixel>(x1, y1, x2, y2, r, g, b, a);
        else LineCore<Argb32Pixel>(x1, y1, x2, y2, r, g, b, a);
    }
    private void LineCore<T>(int x1, int y1, int x2, int y2, int r, int g, int b, int a) where T : unmanaged, IFramePixel<T>
    {
        int dx = x2 > x1 ? x2 - x1 : x1 - x2;
        int dy = y2 > y1 ? y2 - y1 : y1 - y2;
        int sx = x1 < x2 ? 1 : -1, sy = y1 < y2 ? 1 : -1;
        int err = dx - dy, x = x1, y = y1;
        while (true)
        {
            Plot<T>(x, y, r, g, b, a);
            if (x == x2 && y == y2) break;
            int e2 = err << 1;
            if (e2 > -dy) { err -= dy; x += sx; }
            if (e2 < dx) { err += dx; y += sy; }
        }
    }

    private void Plot<T>(int x, int y, int r, int g, int b, int a) where T : unmanaged, IFramePixel<T>
    {
        if (x < ClipX || y < ClipY || x >= ClipX + ClipW || y >= ClipY + ClipH) return;
        Span<T> pixels = PixelRow<T>(y);
        if (a >= 255)
        {
            T.Write(ref pixels[x], unchecked((int)(0xFF000000u | (uint)(((r << 16) | (g << 8) | b) & 0xFFFFFF))));
            return;
        }
        int inv = 255 - a;
        T.BlendPremultiplied(ref pixels[x], r * a, g * a, b * a, inv);
    }

    public void Blit(ReadOnlySpan<byte> src, int sw, int sh,
        int sx, int sy, int bw, int bh, int dx, int dy,
        int transform, int tint, int alpha, float blendAmount = 0, int blendColor = 0, int bytesPerPixel = 4, uint[] palette = null!)
    {
        if (bgr24Surface) BlitCore<Bgr24Pixel>(src, sw, sh, sx, sy, bw, bh, dx, dy, transform, tint, alpha, blendAmount, blendColor, bytesPerPixel, palette);
        else BlitCore<Argb32Pixel>(src, sw, sh, sx, sy, bw, bh, dx, dy, transform, tint, alpha, blendAmount, blendColor, bytesPerPixel, palette);
    }
    private void BlitCore<T>(ReadOnlySpan<byte> src, int sw, int sh, int sx, int sy, int bw, int bh, int dx, int dy,
        int transform, int tint, int alpha, float blendAmount, int blendColor, int bytesPerPixel, uint[] palette) where T : unmanaged, IFramePixel<T>
    {
        if (src.IsEmpty || bw <= 0 || bh <= 0 || alpha <= 0) return;
        bool swap = transform >= 4;
        int dw = swap ? bh : bw;
        int dh = swap ? bw : bh;
        int ix0 = dx < ClipX ? ClipX - dx : 0;
        int iy0 = dy < ClipY ? ClipY - dy : 0;
        int ix1 = dx + dw > ClipX + ClipW ? ClipX + ClipW - dx : dw;
        int iy1 = dy + dh > ClipY + ClipH ? ClipY + ClipH - dy : dh;
        if (ix0 >= ix1 || iy0 >= iy1) return;
        if (ix0 < 0) ix0 = 0;
        if (iy0 < 0) iy0 = 0;
        if (ix1 > dw) ix1 = dw;
        if (iy1 > dh) iy1 = dh;

        if (bytesPerPixel == 4 && transform == 0 && tint < 0 && alpha >= 255 && blendAmount == 0 &&
            sx + ix0 >= 0 && sy + iy0 >= 0 &&
            sx + ix1 <= sw && sy + iy1 <= sh)
        {
            for (int iy = iy0; iy < iy1; iy++)
            {
                Span<T> pixels = PixelRow<T>(dy + iy);
                int di = dx + ix0;
                int si = ((sy + iy) * sw + sx + ix0) << 2;
                for (int ix = ix0; ix < ix1; ix++, di++, si += 4)
                {
                    int sa = src[si + 3];
                    if (sa == 0) continue;
                    int sr = src[si], sg = src[si + 1], sb = src[si + 2];
                    if (sa >= 255)
                    {
                        T.WriteRgb(ref pixels[di], sr, sg, sb);
                    }
                    else
                    {
                        T.BlendPremultiplied(ref pixels[di], sr * sa, sg * sa, sb * sa, 255 - sa);
                    }
                }
            }
            return;
        }

        if (bytesPerPixel != 4 && transform == 0 && tint < 0 && alpha >= 255 && blendAmount == 0 &&
            sx + ix0 >= 0 && sy + iy0 >= 0 && sx + ix1 <= sw && sy + iy1 <= sh)
        {
            for (int iy = iy0; iy < iy1; iy++)
            {
                Span<T> pixels = PixelRow<T>(dy + iy);
                int di = dx + ix0, si = (sy + iy) * sw + sx + ix0;
                for (int ix = ix0; ix < ix1; ix++, di++, si++)
                {
                    uint pixel = ReadSourcePixel(src, si, bytesPerPixel, palette);
                    int sa = (int)(pixel >> 24);
                    if (sa == 0) continue;
                    int sr = (int)pixel & 255, sg = (int)(pixel >> 8) & 255, sb = (int)(pixel >> 16) & 255;
                    if (sa == 255) T.WriteRgb(ref pixels[di], sr, sg, sb);
                    else
                    {
                        T.BlendPremultiplied(ref pixels[di], sr * sa, sg * sa, sb * sa, 255 - sa);
                    }
                }
            }
            return;
        }

        int tr = (tint >> 16) & 0xFF, tg = (tint >> 8) & 0xFF, tb = tint & 0xFF;
        bool useTint = tint >= 0;
        int bw1 = bw - 1, bh1 = bh - 1;

        int originX = sx, originY = sy, columnX = 1, columnY = 0, rowX = 0, rowY = 1;
        switch (transform)
        {
            case 1: originY += bh1; rowY = -1; break;
            case 2: originX += bw1; columnX = -1; break;
            case 3: originX += bw1; originY += bh1; columnX = rowY = -1; break;
            case 4: columnX = rowY = 0; columnY = rowX = 1; break;
            case 5: originY += bh1; columnX = rowY = 0; columnY = -1; rowX = 1; break;
            case 6: originX += bw1; columnX = rowY = 0; columnY = 1; rowX = -1; break;
            case 7: originX += bw1; originY += bh1; columnX = rowY = 0; columnY = rowX = -1; break;
        }
        if (columnX != 0)
        {
            ClipSourceAxis(ref ix0, ref ix1, originX, columnX, sw);
            ClipSourceAxis(ref iy0, ref iy1, originY, rowY, sh);
        }
        else
        {
            ClipSourceAxis(ref ix0, ref ix1, originY, columnY, sh);
            ClipSourceAxis(ref iy0, ref iy1, originX, rowX, sw);
        }
        if (ix0 >= ix1 || iy0 >= iy1) return;
        int columnStep = columnY * sw + columnX;
        int rowStep = rowY * sw + rowX;
        int sourceRow = (originY + iy0 * rowY + ix0 * columnY) * sw + originX + iy0 * rowX + ix0 * columnX;

        for (int iy = iy0; iy < iy1; iy++, sourceRow += rowStep)
        {
            Span<T> p = PixelRow<T>(dy + iy);
            int sourceIndex = sourceRow;
            for (int ix = ix0; ix < ix1; ix++, sourceIndex += columnStep)
            {
                uint pixel = ReadSourcePixel(src, sourceIndex, bytesPerPixel, palette);
                int sa = (int)(pixel >> 24);
                if (sa == 0) continue;
                int sr = (int)pixel & 255, sg = (int)(pixel >> 8) & 255, sb = (int)(pixel >> 16) & 255;
                if (blendAmount != 0)
                {
                    sr = BlendChannel(sr, (blendColor >> 16) & 255, blendAmount);
                    sg = BlendChannel(sg, (blendColor >> 8) & 255, blendAmount);
                    sb = BlendChannel(sb, blendColor & 255, blendAmount);
                }
                if (useTint)
                {
                    sr = DivideBy255(sr * tr); sg = DivideBy255(sg * tg); sb = DivideBy255(sb * tb);
                }
                int effA = alpha >= 255 ? sa : DivideBy255(sa * alpha);
                int di = dx + ix;
                if (effA >= 255)
                {
                    T.WriteRgb(ref p[di], sr, sg, sb);
                }
                else
                {
                    T.BlendPremultiplied(ref p[di], sr * effA, sg * effA, sb * effA, 255 - effA);
                }
            }
        }
    }

    private static void ClipSourceAxis(ref int start, ref int end, int origin, int step, int length)
    {
        start = System.Math.Max(start, step > 0 ? -origin : origin - length + 1);
        end = System.Math.Min(end, step > 0 ? length - origin : origin + 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int BlendChannel(int value, int target, float amount)
        => System.Math.Clamp((int)MathF.Round(value + (target * (255f / 256f) - value) * amount), 0, 255);

    public void BlitMask(byte[] src, int sw, int sh,
        int sx, int sy, int bw, int bh, int dx, int dy,
        int r, int g, int b, int alpha)
        => BlitMask((ReadOnlySpan<byte>)src, sw, sh, sx, sy, bw, bh, dx, dy, r, g, b, alpha);

    public void BlitMask(ReadOnlySpan<byte> src, int sw, int sh,
        int sx, int sy, int bw, int bh, int dx, int dy,
        int r, int g, int b, int alpha)
    {
        if (bgr24Surface) BlitMaskCore<Bgr24Pixel>(src, sw, sh, sx, sy, bw, bh, dx, dy, r, g, b, alpha);
        else BlitMaskCore<Argb32Pixel>(src, sw, sh, sx, sy, bw, bh, dx, dy, r, g, b, alpha);
    }
    private void BlitMaskCore<T>(ReadOnlySpan<byte> src, int sw, int sh, int sx, int sy, int bw, int bh, int dx, int dy,
        int r, int g, int b, int alpha) where T : unmanaged, IFramePixel<T>
    {
        if (src.IsEmpty || bw <= 0 || bh <= 0 || alpha <= 0) return;
        int ix0 = dx < ClipX ? ClipX - dx : 0;
        int iy0 = dy < ClipY ? ClipY - dy : 0;
        int ix1 = dx + bw > ClipX + ClipW ? ClipX + ClipW - dx : bw;
        int iy1 = dy + bh > ClipY + ClipH ? ClipY + ClipH - dy : bh;
        if (ix0 >= ix1 || iy0 >= iy1) return;
        if (ix0 < 0) ix0 = 0;
        if (iy0 < 0) iy0 = 0;
        if (ix1 > bw) ix1 = bw;
        if (iy1 > bh) iy1 = bh;
        ix0 = System.Math.Max(ix0, -sx); ix1 = System.Math.Min(ix1, sw - sx);
        iy0 = System.Math.Max(iy0, -sy); iy1 = System.Math.Min(iy1, sh - sy);
        int rgb = unchecked((int)(0xff000000u | (uint)(r << 16 | g << 8 | b)));
        for (int iy = iy0; iy < iy1; iy++)
        {
            Span<T> p = PixelRow<T>(dy + iy);
            int srow = (sy + iy) * sw + sx;
            for (int ix = ix0; ix < ix1; ix++)
            {
                int sa = src[srow + ix];
                if (sa == 0) continue;
                int effA = alpha >= 255 ? sa : DivideBy255(sa * alpha);
                int di = dx + ix;
                if (effA >= 255)
                {
                    T.Write(ref p[di], rgb);
                }
                else
                {
                    T.BlendPremultiplied(ref p[di], r * effA, g * effA, b * effA, 255 - effA);
                }
            }
        }
    }

    public void StretchBlit(ReadOnlySpan<byte> src, int sw, int sh,
        int sx0, int sy0, int sww, int shh, int dx, int dy, int dw, int dh,
        int storageX = 0, int storageY = 0, int storageWidth = 0, int storageHeight = 0, int bytesPerPixel = 4, uint[] palette = null!)
    {
        if (bgr24Surface) StretchBlitCore<Bgr24Pixel>(src, sw, sh, sx0, sy0, sww, shh, dx, dy, dw, dh, storageX, storageY, storageWidth, storageHeight, bytesPerPixel, palette);
        else StretchBlitCore<Argb32Pixel>(src, sw, sh, sx0, sy0, sww, shh, dx, dy, dw, dh, storageX, storageY, storageWidth, storageHeight, bytesPerPixel, palette);
    }
    private void StretchBlitCore<T>(ReadOnlySpan<byte> src, int sw, int sh, int sx0, int sy0, int sww, int shh, int dx, int dy, int dw, int dh,
        int storageX, int storageY, int storageWidth, int storageHeight, int bytesPerPixel, uint[] palette) where T : unmanaged, IFramePixel<T>
    {
        if (src.IsEmpty || dw <= 0 || dh <= 0) return;
        int stepX = sww >= 0 ? 1 : -1;
        int aw = sww >= 0 ? sww : -sww;
        int ah = shh >= 0 ? shh : -shh;
        if (aw <= 0 || ah <= 0) return;
        if (storageWidth == 0) storageWidth = sw;
        if (storageHeight == 0) storageHeight = sh;

        int i0 = dx < ClipX ? ClipX - dx : 0;
        int i1 = dx + dw > ClipX + ClipW ? ClipX + ClipW - dx : dw;
        int j0 = dy < ClipY ? ClipY - dy : 0;
        int j1 = dy + dh > ClipY + ClipH ? ClipY + ClipH - dy : dh;
        if (i0 >= i1 || j0 >= j1) return;
        if (i0 < 0) i0 = 0;
        if (i1 > dw) i1 = dw;
        if (j0 < 0) j0 = 0;
        if (j1 > dh) j1 = dh;
        if (i0 >= i1 || j0 >= j1) return;

        int baseAdvanceX = aw / dw;
        int remainderX = aw % dw;
        long initialNumerator = (long)i0 * aw;
        int initialSourceX = sx0 + stepX * (int)(initialNumerator / dw);
        int initialFraction = (int)(initialNumerator % dw);
        for (int j = j0; j < j1; j++)
        {
            int syy = sy0 + j * ah / dh;
            if (syy < storageY || syy >= storageY + storageHeight || syy < 0 || syy >= sh) continue;
            int dyy = dy + j;
            Span<T> p = PixelRow<T>(dyy);
            int sxx = initialSourceX;
            int fraction = initialFraction;
            int di = dx + i0;
            for (int i = i0; i < i1; i++, di++)
            {
                if ((uint)sxx < (uint)sw && sxx >= storageX && sxx < storageX + storageWidth)
                {
                    uint pixel = ReadSourcePixel(src, (syy - storageY) * storageWidth + sxx - storageX, bytesPerPixel, palette);
                    int sa = (int)(pixel >> 24);
                    if (sa != 0)
                    {
                        if (sa >= 255)
                        {
                            T.WriteRgb(ref p[di], (int)pixel & 255, (int)(pixel >> 8) & 255, (int)(pixel >> 16) & 255);
                        }
                        else
                        {
                            T.BlendPremultiplied(ref p[di], ((int)pixel & 255) * sa, ((int)(pixel >> 8) & 255) * sa,
                                ((int)(pixel >> 16) & 255) * sa, 255 - sa);
                        }
                    }
                }
                sxx += stepX * baseAdvanceX;
                fraction += remainderX;
                if (fraction >= dw)
                {
                    sxx += stepX;
                    fraction -= dw;
                }
            }
        }
    }
}
