using System;
using System.Runtime.InteropServices;

internal sealed class Win32DibPresenter : IDisposable
{
    private IntPtr window, dc, bitmap, previous, targetDc;
    internal IntPtr Pixels { get; private set; }
    internal int Pitch { get; private set; }
    internal int Width { get; private set; }
    internal int Height { get; private set; }
    internal long Bytes => Pixels == IntPtr.Zero ? 0 : (long)Pitch * Height;

    internal static Win32DibPresenter TryCreate(IntPtr hwnd, int width, int height)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero) return null;
        var result = new Win32DibPresenter { window = hwnd, Width = width, Height = height,
            Pitch = checked((checked(width * 3) + 3) & ~3) };
        try
        {
            result.dc = CreateCompatibleDC(IntPtr.Zero);
            if (result.dc == IntPtr.Zero) return null;
            result.targetDc = GetDC(hwnd);
            if (result.targetDc == IntPtr.Zero) return null;
            var header = new BitmapInfo { Size = 40, Width = width, Height = -height,
                Planes = 1, Bits = 24, ImageSize = checked((uint)((long)result.Pitch * height)) };
            result.bitmap = CreateDIBSection(result.dc, ref header, 0, out IntPtr pixels, IntPtr.Zero, 0);
            if (result.bitmap == IntPtr.Zero || pixels == IntPtr.Zero) return null;
            result.Pixels = pixels;
            result.previous = SelectObject(result.dc, result.bitmap);
            if (result.previous == IntPtr.Zero || result.previous == new IntPtr(-1)) return null;
            return result;
        }
        finally { if (result.previous == IntPtr.Zero || result.previous == new IntPtr(-1)) result.Dispose(); }
    }

    internal bool Present() => Present(Width, Height);

    internal bool Present(int destW, int destH)
    {
        if (Pixels == IntPtr.Zero || targetDc == IntPtr.Zero) return false;
        if (destW <= 0 || destH <= 0 || (destW == Width && destH == Height))
            return BitBlt(targetDc, 0, 0, Width, Height, dc, 0, 0, 0x00cc0020);
        SetStretchBltMode(targetDc, 4);
        SetBrushOrgEx(targetDc, 0, 0, IntPtr.Zero);
        return StretchBlt(targetDc, 0, 0, destW, destH, dc, 0, 0, Width, Height, 0x00cc0020);
    }
    internal bool BeginCpuAccess()
        => Pixels != IntPtr.Zero && GdiFlush();

    public void Dispose()
    {
        if (dc != IntPtr.Zero) GdiFlush();
        if (dc != IntPtr.Zero && previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
        if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
        if (dc != IntPtr.Zero) DeleteDC(dc);
        if (window != IntPtr.Zero && targetDc != IntPtr.Zero) ReleaseDC(window, targetDc);
        window = dc = bitmap = previous = targetDc = Pixels = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, Bits;
        internal uint Compression, ImageSize;
        internal int XPelsPerMeter, YPelsPerMeter;
        internal uint ColorsUsed, ColorsImportant;
        internal uint Color;
    }
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr value);
    [DllImport("gdi32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
    [DllImport("gdi32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(IntPtr target, int x, int y, int w, int h, IntPtr source, int sx, int sy, uint operation);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr lppt);
    [DllImport("gdi32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}
