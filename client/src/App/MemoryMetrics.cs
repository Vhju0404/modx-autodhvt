using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

internal sealed class MemoryMetrics : IDisposable
{
    private static List<WeakReference<CpuTexture>> tracking;
    private readonly List<WeakReference<CpuTexture>> textures = new();
    private readonly StreamWriter writer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private long nextSample;

    internal MemoryMetrics(string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full));
        writer = new StreamWriter(full, false) { AutoFlush = true };
		writer.WriteLine("ElapsedMs,Scene,MapId,ManagedEstimatedBytes,LastGcHeapBytes,LastGcFragmentedBytes,GcCommittedBytes,AllocatedBytes,Gen0,Gen1,Gen2,TrackedTextures,TrackedTextureBytes,IconCount,IconBytes,AtlasCount,AtlasBytes,NamedCount,NamedBytes,AudioBytes,FramebufferBytes,Tick,PresentationActive,DrawFrame,NativePixelBytes,NativeFramebufferBytes,TotalOwnedNativeBytes,ImageSources,ImageRegions,ImageManagedPixelBytes,ImagePaletteBytes,ImageEncodedBytes,ImageReaders,ImageStagingFiles,FontFaces,FontGlyphs,FontMaskBytes,FontAdvanceBytes,FontOutlineBytes,AudioPcmBytes,AudioStreamBytes,AudioMixerBytes,AudioQueuedBytes,AudioVoices,DibSurfaceBytes,DibTexturePayloadBytes,DibRenderer,Session1IncomingCount,Session1IncomingCharge,Session1ReservedCharge,Session1OutgoingCount,Session1OutgoingCharge,Session2IncomingCount,Session2IncomingCharge,Session2ReservedCharge,Session2OutgoingCount,Session2OutgoingCharge,OwnedNativeCommittedBytes,OwnedNativeReservedBytes,OwnedNativeFallbackBytes,OwnedNativeSlabs,FontManagedMaskBytes,FontNativeMaskBytes,CaptchaFileHandles,CaptchaTransportDiskBytes,CaptchaCompactDiskBytes,CaptchaStorageFailures,HideCleanupRequests,HideCleanupCollections,HideCleanupPendingGeneration,HideCleanupLastMs,HideTrimAttempts,HideTrims,HideTrimError,HideTrimLastMs,Win32DibBytes,Rgb24Presentation,FontPackOpenHandles,FontPackOpens,FontPackMaskReads,FontPackDirectoryBytes");
        Volatile.Write(ref tracking, textures);
    }

    internal static void Track(CpuTexture texture)
    {
        var current = Volatile.Read(ref tracking);
        if (current != null) lock (current) current.Add(new WeakReference<CpuTexture>(texture));
    }

    internal void Sample(Win32Host host, int tick, bool drawFrame)
    {
        CpuFrame frame = host.Frame; WaveAudioEngine audio = host.AudioEngine;
        long now = clock.ElapsedMilliseconds;
        if (now < nextSample) return;
        nextSample = now + 1000;
        long bytes = 0;
        int count = 0;
        lock (textures)
        {
            for (int i = textures.Count - 1; i >= 0; i--)
                if (textures[i].TryGetTarget(out CpuTexture texture))
                {
                    count++;
                    bytes += texture.StorageBytes;
                }
                else textures.RemoveAt(i);
        }
        var icons = SmallImage.GetMemorySnapshot();
        var named = ImgByName.GetMemorySnapshot();
        var images = Image.GetMemorySnapshot();
        var fonts = TtfFont.GetMemorySnapshot();
        var audioMemory = audio?.GetMemorySnapshot() ?? default;
        var presenter = host.GetMemorySnapshot();
		var ownedPages = OwnedPixelBuffer.GetMemorySnapshot();
		var captcha = CaptchaImageTransport.GetMemorySnapshot();
		var hideCleanup = HiddenMemoryCleanup.GetSnapshot();
        var session1 = Session_ME.IncomingMemory; var session2 = Session_ME2.IncomingMemory;
        var gc = GC.GetGCMemoryInfo();
        string scene = GameCanvas.currentScreen is GameScr ? "map" :
            GameCanvas.currentScreen is LoginScr ? "login" : "other";
        writer.WriteLine(string.Join(",", now, scene, TileMap.mapID,
            GC.GetTotalMemory(false), gc.HeapSizeBytes, gc.FragmentedBytes, gc.TotalCommittedBytes,
            GC.GetTotalAllocatedBytes(false), GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
            count, bytes, icons.Count, icons.Bytes, icons.AtlasCount, icons.AtlasBytes,
            named.Count, named.Bytes, audio?.CachedSampleBytes ?? 0, frame?.ManagedPixelBytes ?? 0,
            tick, PresentationState.Active, drawFrame, images.NativePixels,
            (frame?.NativePixelBytes ?? 0) + host.Rgb24PresentationBytes, OwnedPixelBuffer.LiveBytes + host.Rgb24PresentationBytes, images.Sources, images.Regions,
            images.ManagedPixels, images.Palettes, images.EncodedBytes, images.Readers, images.StagingFiles,
            fonts.Faces, fonts.Glyphs, fonts.Masks, fonts.Advances, fonts.Outlines,
            audioMemory.Pcm, audioMemory.Streams, audioMemory.Mixer, audioMemory.Queued, audioMemory.Voices,
            presenter.SurfaceBytes, presenter.TexturePayloadBytes, presenter.Renderer,
            session1.Count, session1.ChargedBytes, session1.ReservedBytes, Session_ME.OutgoingSender.Count, Session_ME.OutgoingSender.QueuedBytes,
            session2.Count, session2.ChargedBytes, session2.ReservedBytes, Session_ME2.OutgoingSender.Count, Session_ME2.OutgoingSender.QueuedBytes,
            ownedPages.Committed, ownedPages.Reserved, ownedPages.Fallback, ownedPages.Slabs, fonts.ManagedMasks, fonts.NativeMasks,
            captcha.Files, captcha.TransportBytes, captcha.CompactBytes, captcha.Failures,
            hideCleanup.Requests, hideCleanup.Collections, hideCleanup.PendingGeneration,
            hideCleanup.LastMs.ToString("F3", CultureInfo.InvariantCulture),
            hideCleanup.TrimAttempts, hideCleanup.Trims, hideCleanup.TrimError,
            hideCleanup.TrimLastMs.ToString("F3", CultureInfo.InvariantCulture),
            host.Rgb24PresentationBytes, host.Rgb24Presentation, Volatile.Read(ref FontGlyphPack.OpenHandles),
            Interlocked.Read(ref FontGlyphPack.Opens), Interlocked.Read(ref FontGlyphPack.MaskReads), Interlocked.Read(ref FontGlyphPack.DirectoryBytes)));
    }

    public void Dispose()
    {
        Volatile.Write(ref tracking, null);
        writer.Dispose();
    }
}
