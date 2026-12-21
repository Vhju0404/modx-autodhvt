using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

internal static class HiddenMemoryCleanup
{
    private static int pendingGeneration = -1, claimedGeneration = -1;
    private static long requests, collections, lastElapsedTicks;
    private static long trimAttempts, trims, trimElapsedTicks;
    private static int trimError;
    internal static (long Requests, long Collections, int PendingGeneration, double LastMs,
        long TrimAttempts, long Trims, int TrimError, double TrimLastMs) GetSnapshot()
        => (Interlocked.Read(ref requests), Interlocked.Read(ref collections), Volatile.Read(ref pendingGeneration),
            Interlocked.Read(ref lastElapsedTicks) * 1000.0 / Stopwatch.Frequency,
            Interlocked.Read(ref trimAttempts), Interlocked.Read(ref trims), Volatile.Read(ref trimError),
            Interlocked.Read(ref trimElapsedTicks) * 1000.0 / Stopwatch.Frequency);

    internal static void Request(int generation)
    {
        if (PresentationState.Active || generation != PresentationState.Generation ||
            generation == Volatile.Read(ref claimedGeneration)) return;
        if (Interlocked.Exchange(ref pendingGeneration, generation) != generation)
            Interlocked.Increment(ref requests);
    }
    internal static void Cancel() => Interlocked.Exchange(ref pendingGeneration, -1);

    internal static void CompactAndTrimWorkingSet()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            Image.TrimUnusedMetadata();
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch { }
    }

    internal static void Tick()
    {
        int token = Volatile.Read(ref pendingGeneration);
        if (token < 0) return;
        if (PresentationState.Active || token != PresentationState.Generation) { Cancel(); return; }
        if (!Image.WaitForWrites(0) || WaveAudioEngine.Current?.LoaderIdle == false || OwnedPixelBuffer.LiveBytes != 0) return;
        if (Interlocked.CompareExchange(ref pendingGeneration, -1, token) != token) return;
        if (PresentationState.Active || token != PresentationState.Generation) return;
        Volatile.Write(ref claimedGeneration, token);
        long started = Stopwatch.GetTimestamp();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Image.TrimUnusedMetadata();
        if (OperatingSystem.IsWindows() && !PresentationState.Active && token == PresentationState.Generation)
        {
            long trimStarted = Stopwatch.GetTimestamp();
            Interlocked.Increment(ref trimAttempts);
            bool trimmed = EmptyWorkingSet(GetCurrentProcess());
            Volatile.Write(ref trimError, trimmed ? 0 : Marshal.GetLastPInvokeError());
            if (trimmed) Interlocked.Increment(ref trims);
            Interlocked.Exchange(ref trimElapsedTicks, Stopwatch.GetTimestamp() - trimStarted);
        }
        Interlocked.Exchange(ref lastElapsedTicks, Stopwatch.GetTimestamp() - started);
        Interlocked.Increment(ref collections);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("psapi.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr process);
}
