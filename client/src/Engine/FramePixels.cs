using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

internal interface IFramePixel<T> where T : unmanaged, IFramePixel<T>
{
    static abstract int Read(in T pixel);
    static abstract void Write(ref T pixel, int argb);
    static abstract void WriteRgb(ref T pixel, int r, int g, int b);
    static abstract void BlendPremultiplied(ref T pixel, int rAlpha, int gAlpha, int bAlpha, int inverseAlpha);
    static abstract void Fill(Span<T> pixels, int argb);
}

[StructLayout(LayoutKind.Sequential)]
internal struct Argb32Pixel : IFramePixel<Argb32Pixel>
{
    internal int Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Read(in Argb32Pixel pixel) => pixel.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write(ref Argb32Pixel pixel, int argb) => pixel.Value = argb;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteRgb(ref Argb32Pixel pixel, int r, int g, int b)
        => pixel.Value = unchecked((int)(0xff000000u | (uint)(r << 16 | g << 8 | b)));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void BlendPremultiplied(ref Argb32Pixel pixel, int rAlpha, int gAlpha, int bAlpha, int inverseAlpha)
    {
        int d = pixel.Value;
        WriteRgb(ref pixel, FramePixelMath.DivideBy255(rAlpha + ((d >> 16) & 255) * inverseAlpha) & 255,
            FramePixelMath.DivideBy255(gAlpha + ((d >> 8) & 255) * inverseAlpha) & 255,
            FramePixelMath.DivideBy255(bAlpha + (d & 255) * inverseAlpha) & 255);
    }
    public static void Fill(Span<Argb32Pixel> pixels, int argb) => MemoryMarshal.Cast<Argb32Pixel, int>(pixels).Fill(argb);
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Bgr24Pixel : IFramePixel<Bgr24Pixel>
{
    internal byte B, G, R;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Read(in Bgr24Pixel pixel) => unchecked((int)0xff000000) | pixel.R << 16 | pixel.G << 8 | pixel.B;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write(ref Bgr24Pixel pixel, int argb)
    {
        pixel.B = (byte)argb; pixel.G = (byte)(argb >> 8); pixel.R = (byte)(argb >> 16);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteRgb(ref Bgr24Pixel pixel, int r, int g, int b)
    {
        pixel.B = (byte)b; pixel.G = (byte)g; pixel.R = (byte)r;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void BlendPremultiplied(ref Bgr24Pixel pixel, int rAlpha, int gAlpha, int bAlpha, int inverseAlpha)
    {
        pixel.R = (byte)FramePixelMath.DivideBy255(rAlpha + pixel.R * inverseAlpha);
        pixel.G = (byte)FramePixelMath.DivideBy255(gAlpha + pixel.G * inverseAlpha);
        pixel.B = (byte)FramePixelMath.DivideBy255(bAlpha + pixel.B * inverseAlpha);
    }
    public static void Fill(Span<Bgr24Pixel> pixels, int argb)
    {
        uint rgb = (uint)argb & 0xffffff;
        ulong first = rgb | (ulong)rgb << 24 | (ulong)(rgb & 0xffff) << 48;
        ulong second = (ulong)(rgb >> 16) | (ulong)rgb << 8 | (ulong)rgb << 32 | (ulong)(rgb & 0xff) << 56;
        ulong third = (ulong)(rgb >> 8) | (ulong)rgb << 16 | (ulong)rgb << 40;
        Span<byte> bytes = MemoryMarshal.AsBytes(pixels);
        int offset = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var a = Vector128.Create(first, second).AsByte();
            var b = Vector128.Create(third, first).AsByte();
            var c = Vector128.Create(second, third).AsByte();
            while (bytes.Length - offset >= 48)
            {
                ref byte start = ref bytes[offset];
                a.StoreUnsafe(ref start);
                b.StoreUnsafe(ref Unsafe.Add(ref start, 16));
                c.StoreUnsafe(ref Unsafe.Add(ref start, 32));
                offset += 48;
            }
        }
        while (bytes.Length - offset >= 24)
        {
            ref byte start = ref bytes[offset];
            Unsafe.WriteUnaligned(ref start, first);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref start, 8), second);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref start, 16), third);
            offset += 24;
        }
        for (int pixel = offset / 3; pixel < pixels.Length; pixel++) Write(ref pixels[pixel], argb);
    }
}

internal static class FramePixelMath
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int DivideBy255(int value) => (value + 1 + (value >> 8)) >> 8;
}
