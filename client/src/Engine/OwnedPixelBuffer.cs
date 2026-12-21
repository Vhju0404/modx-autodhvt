using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal sealed unsafe class OwnedPixelBuffer : SafeHandleZeroOrMinusOneIsInvalid
{
    private const int PageSize = 4096, SlabSize = 65536, Unit = 64, DirectThreshold = 16384;
    private static readonly object allocationGate = new();
    private static readonly List<Slab> slabs = new();
    private static Slab lastSlab;
    private static long committedBytes, reservedBytes, fallbackBytes;
    private Slab slab;
    private int offset, units;
    private readonly bool virtualRegion;
    internal readonly int Length;
    internal static long LiveBytes;
    internal static (long Committed, long Reserved, long Fallback, int Slabs) GetMemorySnapshot()
    {
        lock (allocationGate) return (Volatile.Read(ref committedBytes), Volatile.Read(ref reservedBytes), Volatile.Read(ref fallbackBytes), slabs.Count);
    }

    internal OwnedPixelBuffer(int length) : base(true)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        Length = length;
        IntPtr pointer;
        if (OperatingSystem.IsWindows() && length < DirectThreshold)
        {
            units = (System.Math.Max(1, length) + Unit - 1) / Unit;
            lock (allocationGate)
            {
                if (lastSlab != null && lastSlab.TryAllocate(units, out offset)) slab = lastSlab;
                else
                {
                    foreach (Slab candidate in slabs)
                        if (candidate.TryAllocate(units, out offset)) { slab = candidate; break; }
                    if (slab == null)
                    {
                        slabs.EnsureCapacity(slabs.Count + 1);
                        var created = new Slab();
                        try { if (!created.TryAllocate(units, out offset)) throw new OutOfMemoryException(); }
                        catch { created.ReleaseReservation(); throw; }
                        slab = created; slabs.Add(slab);
                    }
                    lastSlab = slab;
                }
                pointer = slab.Pointer + offset * Unit;
            }
        }
        else
        {
            virtualRegion = OperatingSystem.IsWindows();
            pointer = virtualRegion ? VirtualAlloc(IntPtr.Zero, (nuint)length, 0x3000, 0x04)
                : (IntPtr)NativeMemory.Alloc((nuint)System.Math.Max(1, length));
            if (pointer == IntPtr.Zero) throw new OutOfMemoryException();
            if (virtualRegion)
            {
                Interlocked.Add(ref committedBytes, Align(length, PageSize));
                Interlocked.Add(ref reservedBytes, Align(length, PageSize));
            }
            else Interlocked.Add(ref fallbackBytes, length);
        }
        SetHandle(pointer); Interlocked.Add(ref LiveBytes, length);
    }
    private static long Align(int length, int alignment) => ((long)length + alignment - 1) / alignment * alignment;
    internal Span<byte> Bytes => new((void*)handle, Length);
    internal Lease Acquire() => new(this);
    internal readonly ref struct Lease
    {
        private readonly OwnedPixelBuffer owner;
        internal readonly Span<byte> Bytes;
        internal Lease(OwnedPixelBuffer buffer)
        {
            owner = buffer;
            if (buffer == null) { Bytes = default; return; }
            bool added = false;
            try { buffer.DangerousAddRef(ref added); Bytes = buffer.Bytes; }
            catch (ObjectDisposedException) { owner = null; Bytes = default; }
        }
        public void Dispose() { owner?.DangerousRelease(); }
    }
    protected override bool ReleaseHandle()
    {
        bool released = true;
        if (slab != null)
        {
            lock (allocationGate)
            {
                slab.Free(offset, units);
                if (slab.FreeUnits == SlabSize / Unit)
                {
                    if (slab.ReleaseReservation())
                    {
                        slabs.Remove(slab);
                        if (ReferenceEquals(lastSlab, slab)) lastSlab = null;
                    }
                    if (slabs.Count == 0) slabs.TrimExcess();
                }
                else lastSlab = slab;
                slab = null;
            }
        }
        else if (virtualRegion)
        {
            released = VirtualFree(handle, 0, 0x8000);
            if (released)
            {
                Interlocked.Add(ref committedBytes, -Align(Length, PageSize));
                Interlocked.Add(ref reservedBytes, -Align(Length, PageSize));
            }
        }
        else { NativeMemory.Free((void*)handle); Interlocked.Add(ref fallbackBytes, -Length); }
        if (released) Interlocked.Add(ref LiveBytes, -Length);
        return released;
    }

    private sealed class Slab
    {
        internal readonly IntPtr Pointer;
        private readonly ulong[] used = new ulong[SlabSize / Unit / 64];
        private readonly ushort[] pageOwners = new ushort[SlabSize / PageSize];
        private readonly bool[] pageCommitted = new bool[SlabSize / PageSize];
        private int hint;
        internal int FreeUnits = SlabSize / Unit;
        internal Slab()
        {
            Pointer = VirtualAlloc(IntPtr.Zero, SlabSize, 0x2000, 0x04);
            if (Pointer == IntPtr.Zero) throw new OutOfMemoryException();
            Interlocked.Add(ref reservedBytes, SlabSize);
        }
        internal bool TryAllocate(int count, out int start)
        {
            start = 0;
            if (FreeUnits < count) return false;
            int run = 0, capacity = SlabSize / Unit;
            for (int scanned = 0; scanned < capacity * 2 - hint; scanned++)
            {
                int slot = (hint + scanned) % capacity;
                if (slot == 0) run = 0;
                if ((used[slot / 64] & (1UL << (slot % 64))) != 0) { run = 0; continue; }
                if (++run != count) continue;
                start = slot - count + 1;
                int first = start * Unit / PageSize, last = (start + count - 1) * Unit / PageSize;
                int committedThrough = first - 1;
                try
                {
                    for (int page = first; page <= last; page++)
                    {
                        if (pageCommitted[page]) continue;
                        if (VirtualAlloc(Pointer + page * PageSize, PageSize, 0x1000, 0x04) == IntPtr.Zero) throw new OutOfMemoryException();
                        committedThrough = page;
                        pageCommitted[page] = true;
                        Interlocked.Add(ref committedBytes, PageSize);
                    }
                }
                catch
                {
                    for (int page = first; page <= committedThrough; page++) if (pageOwners[page] == 0) Decommit(page);
                    throw;
                }
                for (int page = first; page <= last; page++) pageOwners[page]++;
                for (int bit = start; bit <= slot; bit++) used[bit / 64] |= 1UL << (bit % 64);
                hint = (slot + 1) % capacity; FreeUnits -= count;
                return true;
            }
            return false;
        }
        internal void Free(int start, int count)
        {
            int first = start * Unit / PageSize, last = (start + count - 1) * Unit / PageSize;
            for (int bit = start; bit < start + count; bit++) used[bit / 64] &= ~(1UL << (bit % 64));
            for (int page = first; page <= last; page++) if (--pageOwners[page] == 0) Decommit(page);
            FreeUnits += count; hint = start;
        }
        private void Decommit(int page)
        {
            if (pageCommitted[page] && VirtualFree(Pointer + page * PageSize, PageSize, 0x4000))
            {
                pageCommitted[page] = false;
                Interlocked.Add(ref committedBytes, -PageSize);
            }
        }
        internal bool ReleaseReservation()
        {
            if (!VirtualFree(Pointer, 0, 0x8000)) return false;
            foreach (bool committed in pageCommitted) if (committed) Interlocked.Add(ref committedBytes, -PageSize);
            Interlocked.Add(ref reservedBytes, -SlabSize);
            return true;
        }
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr address, nuint size, uint allocation, uint protection);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFree(IntPtr address, nuint size, uint freeType);
}
