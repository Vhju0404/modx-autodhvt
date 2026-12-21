using System;
using System.Runtime.CompilerServices;
using System.Threading;

public sealed class CpuTexture
{
    public readonly byte[] Data;
    public readonly int width, height, BytesPerPixel;
    public readonly uint[] Palette;
    private readonly OwnedPixelBuffer native;
    private int activeReaders;
    internal bool HasActiveReaders => Volatile.Read(ref activeReaders) != 0;
    internal bool NativeBacked => native != null;
    internal bool HasPixels => Data != null || native != null && !native.IsClosed;
    internal Span<byte> PixelBytes => native == null ? Data.AsSpan() : native.Bytes;
    public long StorageBytes => (Data?.LongLength ?? (native?.IsClosed == false ? native.Length : 0)) + (Palette?.LongLength ?? 0) * sizeof(uint);
    internal CpuTexture(int w, int h, int bytesPerPixel, uint[] palette, bool nativePixels)
    {
        width = w; height = h; BytesPerPixel = bytesPerPixel; Palette = palette;
        int length = checked(w * h * bytesPerPixel);
        if (nativePixels) native = new OwnedPixelBuffer(length); else Data = new byte[length];
        MemoryMetrics.Track(this);
    }
    internal void ReleaseNative() => native?.Dispose();
    internal PixelLease Acquire() => new(this);
    internal readonly ref struct PixelLease
    {
        private readonly OwnedPixelBuffer.Lease lease;
        private readonly CpuTexture texture;
        internal readonly Span<byte> Bytes;
        internal PixelLease(CpuTexture texture)
        {
            this.texture = texture;
            Interlocked.Increment(ref texture.activeReaders);
            lease = texture.native == null ? default : texture.native.Acquire();
            Bytes = texture.native == null ? texture.Data : lease.Bytes;
        }
        public void Dispose()
        {
            lease.Dispose();
            if (texture != null) Interlocked.Decrement(ref texture.activeReaders);
        }
    }
    public CpuTexture(int w, int h) : this(w, h, new byte[checked(w * h * 4)]) { }
    public CpuTexture(int w, int h, byte[] pixels, int bytesPerPixel = 4, uint[] palette = null)
    {
        width = w; height = h; Data = pixels; BytesPerPixel = bytesPerPixel; Palette = palette;
        MemoryMetrics.Track(this);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint GetPixel(int index)
    {
        using var lease = Acquire();
        return CpuFrame.ReadSourcePixel(lease.Bytes, index, BytesPerPixel, Palette);
    }
    public byte[] EncodeToPNG()
    {
        if (BytesPerPixel == 4) { using var lease = Acquire(); return PngCodec.Encode(Data ?? lease.Bytes.ToArray(), width, height); }
        byte[] rgba = new byte[checked(width * height * 4)];
        for (int i = 0; i < width * height; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(rgba.AsSpan(i * 4, 4), GetPixel(i));
        return PngCodec.Encode(rgba, width, height);
    }
}
