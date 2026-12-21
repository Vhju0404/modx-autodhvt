using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

public class Image
{
	private sealed class Source
	{
		internal string Path;
		internal int Offset, Width, Height, Revision, WriteRevision, Top, Bottom, ResidentRegions;
		internal int PendingOffset, PendingPrefix = -1, StagingRevision, RenderRevision;
		internal string Staging;
		internal StagedFile StagingLifetime;
		internal PixelRaster.Header Header;
		internal string HeaderPath;
		internal int HeaderRevision, PaletteRevision;
		internal long RenderSeen;
		internal bool Available = true, EdgesKnown;
		internal long RetryAt;
		internal string Raster;
		internal FileStream RenderRaster;
		internal string RenderRasterPath;
		internal WeakReference<uint[]> RasterPalette;
		internal string PalettePath;
		internal sbyte[] PendingBytes;
		internal PixelRegion UnusedRegions;
		internal readonly object DecodeGate = new(), SaveGate = new();
	}
	private sealed class StagedFile : IDisposable
	{
		private readonly string path;
		private int disposed;
		internal StagedFile(string path) { this.path = path; }
		~StagedFile() { Delete(); }
		private void Delete()
		{
			if (Interlocked.Exchange(ref disposed, 1) != 0) return;
			try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
		public void Dispose() { Delete(); GC.SuppressFinalize(this); }
	}
	private readonly record struct RegionKey(Source Owner, int X, int Y, int Width, int Height, int ScaledWidth = 0, int ScaledHeight = 0, bool Mirrored = false);
	private sealed class PixelRegion
	{
		internal CpuTexture Pixels;
		internal long Seen;
		internal RegionKey Key;
		internal PixelRegion NextUnused;
		internal PixelRegion DemandPrevious, DemandNext;
		internal long LegacyFrame, Charge;
	}

	private CpuTexture pixels;
	private Source source;
	public int colorBlend;
	internal float TintAmount;
	internal int TintColor;
	private static readonly object gate = new();
	private static readonly Dictionary<string, WeakReference<Source>> sources = new(StringComparer.OrdinalIgnoreCase);
	private const int MaxSourceHints = 2048;
	private static int nextSourceSweep = MaxSourceHints;
	private static readonly List<string> expiredSources = new();
	private static readonly Dictionary<RegionKey, PixelRegion> resident = new();
	private static readonly List<RegionKey> expired = new();
	private static readonly HashSet<Source> renderReaders = new();
	private static readonly HashSet<CpuTexture> retiredPixels = new();
	private static long frame;
	private static int renderThread;
	private static bool frameOpen;
	private static long residentCharge, drawBudget = long.MaxValue;
	private static PixelRegion demandHead, demandTail;
	internal static bool Streaming { get; private set; }
	internal static bool NativePixels { get; private set; }
	internal bool FileBacked => source != null;

	private static readonly Dictionary<string, WeakReference<CpuTexture>> resourceTextures = new(StringComparer.OrdinalIgnoreCase);
	private static readonly Queue<string> resourceOrder = new();

	private sealed record ImageWrite(string Name, Source Owner, sbyte[] Bytes, int Revision, int StorageGeneration, int InputOffset, int Prefix);
	private static readonly Queue<Source> writeQueue = new();
	private static readonly Dictionary<Source, ImageWrite> writeJobs = new();
	private static bool writerRunning;
	private static ImageWrite activeWrite;
	private static long writeBytes;
	private const long WriteBudget = 4 * 1024 * 1024;

	private Image(CpuTexture texture) { pixels = texture; }
	private Image(Source backing) { source = backing; }
	private Image(int width, int height) { pixels = new CpuTexture(width, height); }

	internal static void EnableStreaming(bool nativePixels = false) { Streaming = true; NativePixels = nativePixels; }
	internal static void BeginFrame(long byteBudget = long.MaxValue)
	{
		lock (gate)
		{
			drawBudget = System.Math.Max(1, byteBudget);
			frame++; renderThread = Environment.CurrentManagedThreadId; frameOpen = true;
			TrimDrawBudget(0);
			foreach (var pair in resident) pair.Key.Owner.UnusedRegions = null;
			foreach (var pair in resident)
			{
				PixelRegion region = pair.Value;
				region.Key = pair.Key; region.NextUnused = pair.Key.Owner.UnusedRegions;
				pair.Key.Owner.UnusedRegions = region;
			}
		}
	}
	internal static void EndFrame()
	{
		lock (gate)
		{
			frameOpen = false;
			expired.Clear();
			foreach (var pair in resident)
			{
				pair.Key.Owner.UnusedRegions = null; pair.Value.NextUnused = null;
				if (pair.Value.Seen != frame) expired.Add(pair.Key);
			}
			foreach (RegionKey key in expired) RemoveResident(key, release: true);
			expired.Clear();
			foreach (CpuTexture pixels in retiredPixels) pixels.ReleaseNative();
			retiredPixels.Clear();
			foreach (Source backing in renderReaders)
			{
				if (backing.RenderSeen == frame && backing.ResidentRegions != 0) continue;
				backing.RenderRaster?.Dispose(); backing.RenderRaster = null;
				backing.RenderRasterPath = null;
			}
			renderReaders.RemoveWhere(backing => backing.RenderRaster == null);
		}
	}

	internal static void EvictUnusedRegionsImmediately()
	{
		lock (gate)
		{
			expired.Clear();
			foreach (var pair in resident)
			{
				pair.Key.Owner.UnusedRegions = null; pair.Value.NextUnused = null;
				if (pair.Value.Seen < frame) expired.Add(pair.Key);
			}
			foreach (RegionKey key in expired) RemoveResident(key, release: true);
			expired.Clear();
			foreach (CpuTexture pixels in retiredPixels) pixels.ReleaseNative();
			retiredPixels.Clear();
			foreach (Source backing in renderReaders)
			{
				if (backing.ResidentRegions == 0)
				{
					backing.RenderRaster?.Dispose(); backing.RenderRaster = null;
					backing.RenderRasterPath = null;
				}
			}
			renderReaders.RemoveWhere(backing => backing.RenderRaster == null);
		}
	}

	internal CpuTexture GetRegionForDraw(int x, int y, int width, int height, out bool cropped)
	{
		Source backing = source;
		cropped = backing != null;
		if (backing == null) return GetTextureSnapshot();
		if (width <= 0 || height <= 0 || x >= w || y >= h || (long)x + width <= 0 || (long)y + height <= 0) return null;
		RegionKey key = new(backing, x, y, width, height);
		return GetDemandedPixels(key);
	}

	internal CpuTexture GetScaledRegionForDraw(int targetWidth, int targetHeight, int startX, int startY, int width, int height, bool mirrored)
	{
		if (source == null) return GetTextureSnapshot();
		if (targetWidth <= 0 || targetHeight <= 0 || width <= 0 || height <= 0) return null;
		return GetDemandedPixels(new(source, startX, startY, width, height, targetWidth, targetHeight, mirrored));
	}

	private CpuTexture GetDemandedPixels(RegionKey key)
		=> GetDemandedPixels(key, acquire: false, out _);

	internal readonly ref struct DrawSnapshot
	{
		internal readonly CpuTexture Texture;
		private readonly CpuTexture.PixelLease lease;
		internal ReadOnlySpan<byte> Bytes => lease.Bytes;
		internal DrawSnapshot(CpuTexture texture, CpuTexture.PixelLease pixels) { Texture = texture; lease = pixels; }
		public void Dispose() => lease.Dispose();
	}
	internal DrawSnapshot AcquireRegionForDraw(int x, int y, int width, int height, out bool cropped, CpuTexture eager = null)
	{
		cropped = source != null;
		if (source == null)
		{
			CpuTexture texture = eager ?? GetTextureSnapshot();
			return new(texture, texture == null ? default : texture.Acquire());
		}
		if (width <= 0 || height <= 0 || x >= w || y >= h || (long)x + width <= 0 || (long)y + height <= 0) return default;
		CpuTexture selected = GetDemandedPixels(new(source, x, y, width, height), acquire: true, out var lease);
		return new(selected, lease);
	}
	internal DrawSnapshot AcquireScaledRegionForDraw(int targetWidth, int targetHeight, int x, int y, int width, int height, bool mirrored)
	{
		if (source == null || targetWidth <= 0 || targetHeight <= 0 || width <= 0 || height <= 0) return default;
		CpuTexture selected = GetDemandedPixels(new(source, x, y, width, height, targetWidth, targetHeight, mirrored), acquire: true, out var lease);
		return new(selected, lease);
	}
	private CpuTexture GetDemandedPixels(RegionKey key, bool acquire, out CpuTexture.PixelLease lease)
	{
		lease = default;
		if (!PresentationState.Active) return null;
		int presentationGeneration = PresentationState.Generation;
		Source backing = key.Owner;
		Span<byte> pngHeader = stackalloc byte[33];
		lock (backing.DecodeGate)
		while (true)
		{
			int revision, writeRevision, pendingOffset, pendingPrefix, storageGeneration;
			sbyte[] pending;
			string raster;
			CpuTexture reusable = null;
			PixelRegion reusedRegion = null;
			lock (gate)
			{
				if (!PresentationState.Active) return null;
				if (resident.TryGetValue(key, out PixelRegion current))
				{
					current.Seen = frame; backing.RenderSeen = frame; DemandFirst(current);
					if (acquire) lease = current.Pixels.Acquire(); else current.LegacyFrame = frame;
					return current.Pixels;
				}
				if (!backing.Available || Environment.TickCount64 < backing.RetryAt) return null;
				revision = backing.Revision; pending = backing.PendingBytes; raster = backing.Raster;
				writeRevision = backing.WriteRevision; pendingOffset = backing.PendingOffset; pendingPrefix = backing.PendingPrefix;
				storageGeneration = Rms.ImageGeneration;
				if (Environment.CurrentManagedThreadId == renderThread)
				{
					PixelRegion previous = null;
					for (PixelRegion candidate = backing.UnusedRegions; candidate != null; candidate = candidate.NextUnused)
					{
						if (candidate.Seen < frame && !candidate.Pixels.HasActiveReaders && candidate.Key.Width == key.Width && candidate.Key.Height == key.Height)
						{
							if (previous == null) backing.UnusedRegions = candidate.NextUnused; else previous.NextUnused = candidate.NextUnused;
							candidate.NextUnused = null;
							if (resident.ContainsKey(candidate.Key)) { RemoveResident(candidate.Key, release: false); reusedRegion = candidate; reusable = candidate.Pixels; }
							break;
						}
						previous = candidate;
					}
				}
			}
			CpuTexture loaded = null;
			int top = 0, bottom = 0;
			try
			{
				if (raster != null) loaded = ReadRaster(raster, key, reusable, writeRevision, out top, out bottom);
				if (loaded == null)
				{
					if (pending != null)
						raster = CompilePending(backing, pending, pendingOffset, pendingPrefix, writeRevision);
					else
					{
						using var encoded = new FileStream(backing.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); encoded.Position = backing.Offset;
						encoded.ReadExactly(pngHeader);
						if (PngCodec.TryGetSize(pngHeader, out _, out _))
						{
							encoded.Position = backing.Offset;
							string temporary = null;
							try
							{
								temporary = Rms.ImageStagingPath();
								int prefix = backing.Offset == 1 ? ReadPrefix(backing.Path) : -1;
								PixelRaster.Compile(encoded, temporary, encoded.Length - backing.Offset, prefix, presentationGeneration);
								encoded.Dispose();
								if (Rms.IsCacheFile(backing.Path))
								{
									if (Rms.CommitImageFile(temporary, Path.GetFileName(backing.Path), storageGeneration)) raster = backing.Path;
								}
								else { raster = Path.ChangeExtension(backing.Path, ".cpx"); File.Move(temporary, raster, overwrite: true); }
							}
							catch (IOException ex) { Cout.LogError("Resource conversion: " + ex.Message); }
							catch (UnauthorizedAccessException ex) { Cout.LogError("Resource conversion: " + ex.Message); }
							finally { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); }
						}
					}
					if (raster != null) loaded = ReadRaster(raster, key, reusable, writeRevision, out top, out bottom);
					if (loaded == null && storageGeneration == Rms.ImageGeneration)
					{
						PresentationState.CheckGeneration(presentationGeneration);
						using Stream encoded = pending == null ? File.OpenRead(backing.Path) : new MemoryStream((byte[])(object)pending, writable: false);
						encoded.Position = pending == null ? backing.Offset : pendingOffset;
						loaded = key.ScaledWidth == 0 ? PngCodec.DecodeRegion(encoded, key.X, key.Y, key.Width, key.Height, out top, out bottom, presentationGeneration) :
							PngCodec.DecodeSampledRegion(encoded, key.ScaledWidth, key.ScaledHeight, key.X, key.Y, key.Width, key.Height, key.Mirrored, out top, out bottom, presentationGeneration);
					}
				}
			}
			catch (OperationCanceledException) { reusable?.ReleaseNative(); return null; }
			catch (InvalidDataException ex) { Cout.LogError("Image read: " + ex.Message); }
			catch (IOException ex) { Cout.LogError("Image read: " + ex.Message); }
			catch (UnauthorizedAccessException ex) { Cout.LogError("Image read: " + ex.Message); }
			lock (gate)
			{
				if (!ReferenceEquals(loaded, reusable)) reusable?.ReleaseNative();
				if (!PresentationState.Active || presentationGeneration != PresentationState.Generation) { loaded?.ReleaseNative(); return null; }
				if (backing.Revision != revision) { loaded?.ReleaseNative(); continue; }
				if (!backing.Available) { loaded?.ReleaseNative(); return null; }
				if (loaded == null)
				{
					backing.RetryAt = Environment.TickCount64 + 1000;
					return null;
				}
				backing.Top = top; backing.Bottom = bottom; backing.EdgesKnown = true;
				if (backing.Raster == null) backing.Raster = raster;
				reusedRegion ??= new PixelRegion();
				reusedRegion.Pixels = loaded; reusedRegion.Seen = frame; reusedRegion.Key = key;
				reusedRegion.LegacyFrame = acquire ? -1 : frame;
				reusedRegion.Charge = loaded.StorageBytes;
				TrimDrawBudget(reusedRegion.Charge, backing);
				resident[key] = reusedRegion;
				backing.ResidentRegions++;
				residentCharge += reusedRegion.Charge; DemandFirst(reusedRegion);
				if (acquire) lease = loaded.Acquire();
				return loaded;
			}
		}
	}
	private static void DemandFirst(PixelRegion region)
	{
		if (ReferenceEquals(demandHead, region)) return;
		DetachDemand(region);
		region.DemandNext = demandHead;
		if (demandHead != null) demandHead.DemandPrevious = region; else demandTail = region;
		demandHead = region;
	}
	private static void DetachDemand(PixelRegion region)
	{
		if (region.DemandPrevious != null) region.DemandPrevious.DemandNext = region.DemandNext;
		else if (ReferenceEquals(demandHead, region)) demandHead = region.DemandNext;
		if (region.DemandNext != null) region.DemandNext.DemandPrevious = region.DemandPrevious;
		else if (ReferenceEquals(demandTail, region)) demandTail = region.DemandPrevious;
		region.DemandPrevious = region.DemandNext = null;
	}
	private static void RemoveResident(RegionKey key, bool release, Source incoming = null)
	{
		if (!resident.Remove(key, out PixelRegion region)) return;
		residentCharge -= region.Charge; DetachDemand(region);
		Source owner = key.Owner; owner.ResidentRegions--; PixelRegion previous = null;
		for (PixelRegion item = owner.UnusedRegions; item != null; item = item.NextUnused)
		{
			if (ReferenceEquals(item, region))
			{
				if (previous == null) owner.UnusedRegions = item.NextUnused; else previous.NextUnused = item.NextUnused;
				break;
			}
			previous = item;
		}
		region.NextUnused = null;
		if (!release) return;
		if (owner.ResidentRegions == 0 && !ReferenceEquals(owner, incoming))
		{
			owner.RenderRaster?.Dispose(); owner.RenderRaster = null; owner.RenderRasterPath = null;
			renderReaders.Remove(owner);
		}
		if (region.Pixels.NativeBacked && frameOpen && region.LegacyFrame == frame) retiredPixels.Add(region.Pixels);
		else region.Pixels.ReleaseNative();
	}
	private static void TrimDrawBudget(long incoming, Source incomingOwner = null)
	{
		for (PixelRegion region = demandTail; region != null && residentCharge > drawBudget - incoming;)
		{
			PixelRegion newer = region.DemandPrevious;
			if (!frameOpen || region.LegacyFrame != frame) RemoveResident(region.Key, release: true, incomingOwner);
			region = newer;
		}
	}

	internal static (int Count, long Bytes) ResidentPixels()
	{
		lock (gate)
		{
			long bytes = 0;
			foreach (PixelRegion region in resident.Values) bytes += region.Pixels.StorageBytes;
			return (resident.Count, bytes);
		}
	}

	internal static (int Sources, int Regions, long ManagedPixels, long NativePixels, long Palettes, long EncodedBytes, int Readers, int StagingFiles) GetMemorySnapshot()
	{
		lock (gate)
		{
			var textures = new HashSet<CpuTexture>();
			var palettes = new HashSet<uint[]>();
			var encoded = new HashSet<sbyte[]>();
			long managed = 0, native = 0, paletteBytes = 0, encodedBytes = 0;
			int liveSources = 0, staged = 0;
			foreach (var weak in sources.Values)
				if (weak.TryGetTarget(out Source owner))
				{
					liveSources++; if (owner.Staging != null) staged++;
					if (owner.PendingBytes != null) encoded.Add(owner.PendingBytes);
				}
			foreach (PixelRegion region in resident.Values) textures.Add(region.Pixels);
			foreach (CpuTexture texture in retiredPixels) textures.Add(texture);
			foreach (CpuTexture texture in textures)
			{
				managed += texture.Data?.LongLength ?? 0;
				if (texture.NativeBacked && texture.HasPixels) native += (long)texture.width * texture.height * texture.BytesPerPixel;
				if (texture.Palette != null) palettes.Add(texture.Palette);
			}
			foreach (uint[] palette in palettes) paletteBytes += palette.LongLength * sizeof(uint);
			foreach (ImageWrite job in writeJobs.Values) encoded.Add(job.Bytes);
			if (activeWrite != null) encoded.Add(activeWrite.Bytes);
			foreach (sbyte[] bytes in encoded) encodedBytes += bytes.LongLength;
			return (liveSources, resident.Count, managed, native, paletteBytes, encodedBytes, renderReaders.Count, staged);
		}
	}

	internal static void TrimUnusedMetadata()
	{
		lock (gate)
		{
			SweepDeadSources();
			if (sources.EnsureCapacity(0) > 256 && sources.Count * 4 < sources.EnsureCapacity(0)) sources.TrimExcess();
			if (resident.EnsureCapacity(0) > 256 && resident.Count * 4 < resident.EnsureCapacity(0)) resident.TrimExcess();
			if (expired.Capacity > 256 && expired.Count == 0) expired.Capacity = 0;
			if (expiredSources.Capacity > 256 && expiredSources.Count == 0) expiredSources.Capacity = 0;
			if (renderReaders.EnsureCapacity(0) > 256 && renderReaders.Count == 0) renderReaders.TrimExcess();
		}
		lock (resourceTextures)
		{
			int count = resourceOrder.Count;
			for (int i = 0; i < count; i++)
			{
				string key = resourceOrder.Dequeue();
				if (!resourceTextures.TryGetValue(key, out var weak)) continue;
				if (!weak.TryGetTarget(out _)) resourceTextures.Remove(key);
				else resourceOrder.Enqueue(key);
			}
			if (resourceTextures.EnsureCapacity(0) > 256 && resourceTextures.Count * 4 < resourceTextures.EnsureCapacity(0)) resourceTextures.TrimExcess();
			if (resourceOrder.EnsureCapacity(0) > 256 && resourceOrder.Count * 4 < resourceOrder.EnsureCapacity(0)) resourceOrder.TrimExcess();
		}
	}

	private static CpuTexture ReadRaster(string path, RegionKey region, CpuTexture reusable, int writeRevision, out int top, out int bottom)
	{
		top = bottom = 0;
		FileStream stream = null;
		bool borrowed = frameOpen && Environment.CurrentManagedThreadId == renderThread;
		try
		{
			Source owner = region.Owner;
			if (borrowed)
			{
				if (owner.RenderRasterPath != path || owner.RenderRevision != writeRevision)
				{
					owner.RenderRaster?.Dispose(); owner.RenderRaster = null;
					owner.RenderRasterPath = null;
				}
				stream = owner.RenderRaster;
			}
			stream ??= new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 1);
			PixelRaster.Header header;
			if (owner.HeaderPath == path && owner.HeaderRevision == writeRevision) header = owner.Header;
			else
			{
				if (!PixelRaster.TryReadHeader(stream, out header, owner.Offset) || header.Width != owner.Width || header.Height != owner.Height)
				{ borrowed = false; return null; }
				owner.Header = header; owner.HeaderPath = path; owner.HeaderRevision = writeRevision;
			}
			if (borrowed)
			{
				owner.RenderRaster = stream; owner.RenderRasterPath = path;
				owner.RenderRevision = writeRevision; owner.RenderSeen = frame;
				lock (gate) renderReaders.Add(owner);
			}
			top = header.Top; bottom = header.Bottom;
			uint[] palette = null;
			if (header.Colors != 0)
			{
				if (owner.PalettePath == path && owner.PaletteRevision == writeRevision) owner.RasterPalette?.TryGetTarget(out palette);
				if (palette == null)
				{
					palette = PixelRaster.ReadPalette(stream, header);
					owner.RasterPalette = new(palette); owner.PalettePath = path; owner.PaletteRevision = writeRevision;
				}
			}
			return region.ScaledWidth == 0 ? PixelRaster.ReadRegion(stream, header, palette, region.X, region.Y, region.Width, region.Height, reusable, nativePixels: NativePixels) :
				PixelRaster.ReadSampledRegion(stream, header, palette, region.ScaledWidth, region.ScaledHeight, region.X, region.Y, region.Width, region.Height, region.Mirrored, reusable, nativePixels: NativePixels);
		}
		catch (InvalidDataException) { borrowed = false; return null; }
		catch (IOException) { borrowed = false; return null; }
		catch (UnauthorizedAccessException) { borrowed = false; return null; }
		catch (ObjectDisposedException) { borrowed = false; return null; }
		finally
		{
			if (!borrowed)
			{
				if (ReferenceEquals(region.Owner.RenderRaster, stream))
				{ region.Owner.RenderRaster = null; region.Owner.RenderRasterPath = null; }
				stream?.Dispose();
			}
		}
	}

	private static int ReadPrefix(string path)
	{
		using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1); return stream.ReadByte();
	}

	private static string CompilePending(Source owner, sbyte[] bytes, int inputOffset, int prefix, int revision)
	{
		if (!PresentationState.Active) return null;
		if (owner.StagingRevision == revision && owner.Raster == owner.Path) return owner.Path;
		if (owner.StagingRevision == revision && owner.Staging != null && File.Exists(owner.Staging)) return owner.Staging;
		string temporary = null;
		try
		{
			temporary = Rms.ImageStagingPath();
			using var encoded = new MemoryStream((byte[])(object)bytes, writable: false); encoded.Position = inputOffset;
			PixelRaster.Compile(encoded, temporary, bytes.Length - inputOffset, prefix, PresentationState.Generation);
			string obsolete;
			StagedFile obsoleteLifetime;
			lock (gate)
			{
				if (owner.WriteRevision != revision) return null;
				obsolete = owner.Staging;
				obsoleteLifetime = owner.StagingLifetime;
				owner.Staging = temporary; owner.StagingRevision = revision; owner.Raster = temporary;
				owner.StagingLifetime = new StagedFile(temporary);
			}
			obsoleteLifetime?.Dispose();
			if (obsolete != null && obsolete != temporary && File.Exists(obsolete)) File.Delete(obsolete);
			return temporary;
		}
		catch (OperationCanceledException) { }
		catch (InvalidDataException ex) { Cout.LogError("Raster write: " + ex.Message); }
		catch (IOException ex) { Cout.LogError("Raster write: " + ex.Message); }
		catch (UnauthorizedAccessException ex) { Cout.LogError("Raster write: " + ex.Message); }
		finally { if (temporary != null && owner.Staging != temporary && File.Exists(temporary)) File.Delete(temporary); }
		return null;
	}

	private static void ReleaseRegions(Source backing)
	{
		backing.UnusedRegions = null;
		expired.Clear();
		foreach (RegionKey key in resident.Keys) if (ReferenceEquals(key.Owner, backing)) expired.Add(key);
		foreach (RegionKey key in expired) RemoveResident(key, release: true);
		expired.Clear();
	}

	private static void Remember(string key, Source backing)
	{
		if (sources.Count >= nextSourceSweep) SweepDeadSources();
		sources[key] = new WeakReference<Source>(backing);
	}
	private static void SweepDeadSources()
	{
		expiredSources.Clear();
		foreach (var pair in sources) if (!pair.Value.TryGetTarget(out _)) expiredSources.Add(pair.Key);
		foreach (string key in expiredSources) sources.Remove(key);
		expiredSources.Clear();
		nextSourceSweep = System.Math.Max(MaxSourceHints, sources.Count + 512);
	}

	internal static Image FromFile(string path, int offset = 0)
	{
		if (path == null) return null;
		string key = path + "|" + offset;
		if (Streaming)
			lock (gate)
				if (sources.TryGetValue(key, out var weak) && weak.TryGetTarget(out Source known) && (known.Available || !PresentationState.Active)) return new Image(known);
		if (!PresentationState.Active) return null;
		int width, height; bool compact = false; PixelRaster.Header compactHeader = default;
		try
		{
			using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1); stream.Position = offset;
			Span<byte> header = stackalloc byte[33]; stream.ReadExactly(header);
			if (header[..4].SequenceEqual("CPX3"u8))
			{
				if (!PixelRaster.TryReadHeader(stream, out compactHeader, offset)) return null;
				width = compactHeader.Width; height = compactHeader.Height; compact = true;
			}
			else if (!PngCodec.TryGetSize(header, out width, out height)) return null;
		}
		catch (IOException) { return null; }
		catch (UnauthorizedAccessException) { return null; }
		if (!Streaming)
		{
			byte[] bytes = File.ReadAllBytes(path);
			return FromBytes(offset == 0 ? bytes : bytes.AsSpan(offset).ToArray());
		}
		lock (gate)
		{
			if (sources.TryGetValue(key, out var weak) && weak.TryGetTarget(out Source known))
			{
				if (!known.Available)
				{
					known.Width = width; known.Height = height; known.Available = true; known.Revision++;
					known.Raster = compact ? path : null; known.HeaderPath = null; known.PalettePath = null;
				}
				return new Image(known);
			}
			var backing = new Source { Path = path, Offset = offset, Width = width, Height = height };
			if (compact)
			{
				backing.Raster = path; backing.HeaderPath = path; backing.Header = compactHeader;
				backing.Top = compactHeader.Top; backing.Bottom = compactHeader.Bottom; backing.EdgesKnown = true;
			}
			else if (offset == 0) backing.Raster = CompiledRaster(path, width, height);
			Remember(key, backing); return new Image(backing);
		}
	}

	private static string CompiledRaster(string path, int width, int height)
	{
		string compiled = path + ".cpx";
		if (!File.Exists(compiled)) return null;
		try
		{
			using var stream = new FileStream(compiled, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
			var info = new FileInfo(path);
			return PixelRaster.TryReadHeader(stream, out var header) && header.Width == width && header.Height == height &&
				header.OriginalBytes == info.Length && header.OriginalTime == info.LastWriteTimeUtc.Ticks ? compiled : null;
		}
		catch (IOException) { return null; }
		catch (UnauthorizedAccessException) { return null; }
	}

	internal static Image FromRms(string name, int offset = 0) => FromFile(Path.Combine(Rms.GetCachePath(), name), offset);

	internal static Image Persist(string name, sbyte[] bytes, int offset = 0, int prefix = -1, bool forceSynchronous = false)
	{
		if (!PresentationState.Active) return null;
		int presentationGeneration = PresentationState.Generation;
		if (bytes == null || (uint)offset > (uint)bytes.Length) return null;
		if (!Streaming) return createImage(bytes, offset, bytes.Length - offset);
		if (!PngCodec.ValidateEncoded(MemoryMarshal.AsBytes(bytes.AsSpan(offset)), out int width, out int height) ||
			(width == 1 && height == 1)) return null;
		if (offset == 1 && prefix < 0) prefix = unchecked((byte)bytes[0]);
		int fileOffset = prefix < 0 ? 0 : 1;
		string path = Path.Combine(Rms.GetCachePath(), name), key = path + "|" + fileOffset;
		Source backing;
		ImageWrite job;
		bool synchronous;
		lock (gate)
		{
			if (!PresentationState.Active || presentationGeneration != PresentationState.Generation) return null;
			if (!sources.TryGetValue(key, out var weak) || !weak.TryGetTarget(out backing))
			{
				backing = new Source { Path = path, Offset = fileOffset }; Remember(key, backing);
			}
			backing.Revision++; backing.WriteRevision++; backing.Width = width; backing.Height = height;
			backing.PendingBytes = bytes; backing.Available = true; backing.RetryAt = 0; backing.EdgesKnown = false;
			backing.PendingOffset = offset; backing.PendingPrefix = prefix;
			backing.Raster = null; ReleaseRegions(backing);
			job = new ImageWrite(name, backing, bytes, backing.WriteRevision, Rms.ImageGeneration, offset, prefix);
			bool queued = writeJobs.TryGetValue(backing, out ImageWrite previous);
			long oldCharge = queued ? previous.Bytes.Length : 0;
			synchronous = forceSynchronous || writeBytes - oldCharge + bytes.Length > WriteBudget || (!queued && writeQueue.Count >= 128);
			if (queued) { writeJobs.Remove(backing); writeBytes -= oldCharge; }
			if (!synchronous)
			{
				writeJobs[backing] = job; writeBytes += bytes.Length;
				if (!queued) writeQueue.Enqueue(backing);
				if (!writerRunning) { writerRunning = true; ThreadPool.QueueUserWorkItem(_ => SavePending()); }
			}
		}
		if (synchronous) Save(job);
		return new Image(backing);
	}

	private static void SavePending()
	{
		while (true)
		{
			ImageWrite job;
			lock (gate)
			{
				if (writeQueue.Count == 0) { writerRunning = false; Monitor.PulseAll(gate); return; }
				Source backing = writeQueue.Dequeue();
				if (!writeJobs.Remove(backing, out job)) continue;
				activeWrite = job;
			}
			try { Save(job); }
			finally { lock (gate) { writeBytes -= job.Bytes.Length; activeWrite = null; } }
		}
	}

	private static void Save(ImageWrite job)
	{
		lock (job.Owner.SaveGate) SaveLocked(job);
	}

	private static void SaveLocked(ImageWrite job)
	{
		bool saved = false;
		try
		{
			lock (gate) if (job.Owner.WriteRevision != job.Revision) return;
			string staging;
			lock (job.Owner.DecodeGate)
			{
				lock (gate) if (job.Owner.WriteRevision != job.Revision) return;
				staging = CompilePending(job.Owner, job.Bytes, job.InputOffset, job.Prefix, job.Revision);
				if (staging != null && staging != job.Owner.Path && job.Owner.RenderRasterPath == job.Owner.Path)
				{
					job.Owner.RenderRaster?.Dispose(); job.Owner.RenderRaster = null;
					job.Owner.RenderRasterPath = null;
				}
			}
			lock (gate) if (!PresentationState.Active || job.Owner.WriteRevision != job.Revision) return;
			if (staging != null) saved = staging == job.Owner.Path || Rms.CommitImageFile(staging, job.Name, job.StorageGeneration);
			lock (gate)
				if (job.Owner.WriteRevision == job.Revision && saved)
				{
					job.Owner.Raster = job.Owner.Path;
					job.Owner.Staging = null;
					job.Owner.StagingLifetime?.Dispose(); job.Owner.StagingLifetime = null;
				}
		}
		catch (IOException ex) { Cout.LogError("Cannot persist image " + job.Name + ": " + ex.Message); }
		catch (UnauthorizedAccessException ex) { Cout.LogError("Cannot persist image " + job.Name + ": " + ex.Message); }
		finally
		{
			lock (gate)
				if (job.Owner.WriteRevision == job.Revision)
				{
					bool staged = job.Owner.Staging != null && job.Owner.StagingRevision == job.Revision;
					if (saved || staged || job.StorageGeneration != Rms.ImageGeneration) job.Owner.PendingBytes = null;
					job.Owner.Available = saved || staged || job.Owner.PendingBytes != null;
				}
		}
	}

	internal static bool WaitForWrites(int milliseconds)
	{
		lock (gate)
		{
			long end = Environment.TickCount64 + milliseconds;
			while (writerRunning)
			{
				int remaining = (int)System.Math.Max(0, end - Environment.TickCount64);
				if (remaining == 0) return false;
				Monitor.Wait(gate, remaining);
			}
			return true;
		}
	}

	internal void InvalidatePixels()
	{
		if (source == null) { Volatile.Write(ref pixels, null); return; }
		lock (gate)
		{
			source.Revision++; ReleaseRegions(source);
			source.RetryAt = 0;
		}
	}

	internal static void RmsChanged(string name, bool deleted = false)
	{
		if (!Streaming) return;
		string path = Path.Combine(Rms.GetCachePath(), name);
		Span<byte> header = stackalloc byte[33];
		for (int offset = 0; offset <= 1; offset++)
		{
			Source backing;
			lock (gate)
				if (!sources.TryGetValue(path + "|" + offset, out var weak) || !weak.TryGetTarget(out backing)) continue;
			int width = 0, height = 0;
			bool available = false;
			if (!deleted && PresentationState.Active)
				try
				{
					using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1); stream.Position = offset;
					stream.ReadExactly(header);
					if (header[..4].SequenceEqual("CPX3"u8))
					{
						available = PixelRaster.TryReadHeader(stream, out var compact, offset);
						width = compact.Width; height = compact.Height;
					}
					else available = PngCodec.TryGetSize(header, out width, out height);
				}
				catch (IOException) { }
				catch (UnauthorizedAccessException) { }
			lock (gate)
			{
				backing.Revision++; backing.WriteRevision++; backing.Available = available; backing.EdgesKnown = false;
				backing.PendingBytes = null; backing.RetryAt = 0;
				backing.Raster = available && header[..4].SequenceEqual("CPX3"u8) ? path : null;
				if (available) { backing.Width = width; backing.Height = height; }
				ReleaseRegions(backing);
			}
		}
	}

	internal static void StorageCleared()
	{
		var staging = new List<string>();
		lock (gate)
		{
			foreach (var weak in sources.Values)
				if (weak.TryGetTarget(out Source owner) && Rms.IsCacheFile(owner.Path))
				{
					owner.Revision++; owner.WriteRevision++; owner.Available = false; owner.EdgesKnown = false;
					owner.PendingBytes = null; owner.Raster = null; owner.RetryAt = 0;
					if (owner.Staging != null) staging.Add(owner.Staging);
					owner.Staging = null; ReleaseRegions(owner);
					owner.StagingLifetime?.Dispose(); owner.StagingLifetime = null;
				}
			foreach (ImageWrite job in writeJobs.Values) writeBytes -= job.Bytes.Length;
			writeJobs.Clear(); writeQueue.Clear();
		}
		foreach (string path in staging)
			try { File.Delete(path); }
			catch (IOException) { }
			catch (UnauthorizedAccessException) { }
	}

	internal static void SuspendPresentation()
	{
		var staging = new List<string>();
		lock (gate)
		{
			foreach (var weak in sources.Values)
				if (weak.TryGetTarget(out Source owner)) SuspendSource(owner, staging);
			foreach (ImageWrite job in writeJobs.Values) { SuspendSource(job.Owner, staging); writeBytes -= job.Bytes.Length; }
			if (activeWrite != null) SuspendSource(activeWrite.Owner, staging);
			writeJobs.Clear(); writeQueue.Clear();
			foreach (Source owner in renderReaders)
			{
				owner.RenderRaster?.Dispose(); owner.RenderRaster = null; owner.RenderRasterPath = null;
			}
			foreach (var pair in resident)
			{
				pair.Key.Owner.UnusedRegions = null; pair.Key.Owner.ResidentRegions = 0;
				pair.Value.NextUnused = pair.Value.DemandPrevious = pair.Value.DemandNext = null;
				pair.Value.Pixels.ReleaseNative();
			}
			residentCharge = 0; demandHead = demandTail = null; drawBudget = long.MaxValue;
			foreach (CpuTexture pixels in retiredPixels) pixels.ReleaseNative();
			retiredPixels.Clear(); retiredPixels.TrimExcess();
			renderReaders.Clear(); resident.Clear(); resident.TrimExcess(); expired.Clear(); expired.TrimExcess(); frameOpen = false;
		}
		foreach (string path in staging)
			try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		TrimUnusedMetadata();
	}
	private static void SuspendSource(Source owner, List<string> staging)
	{
		if ((owner.PendingBytes != null || owner.Staging != null) && owner.Raster != owner.Path && string.IsNullOrEmpty(owner.Path)) owner.Available = false;
		owner.Revision++; owner.WriteRevision++; owner.PendingBytes = null; owner.RetryAt = 0;
		if (owner.Staging != null) { staging.Add(owner.Staging); owner.Staging = null; owner.Raster = null; }
		owner.StagingLifetime?.Dispose(); owner.StagingLifetime = null;
		owner.RasterPalette = null; owner.PalettePath = null; owner.HeaderPath = null;
	}

	internal bool TryGetEdgeColors(out int top, out int bottom)
	{
		lock (gate)
		{
			top = source?.Top ?? 0; bottom = source?.Bottom ?? 0;
			return source?.EdgesKnown ?? false;
		}
	}
	private static int ReadPixel(CpuTexture texture, int x, int y)
	{
		uint pixel = texture.GetPixel(y * texture.width + x);
		return (int)((pixel & 0xff00ff00) | ((pixel & 255) << 16) | ((pixel >> 16) & 255));
	}

	public CpuTexture texture
	{
		get => GetTextureSnapshot();
		set
		{
			if (source == null) Volatile.Write(ref pixels, value);
			else lock (gate)
			{
				ReleaseRegions(source);
				if (value != null) resident[new(source, 0, 0, source.Width, source.Height)] = new PixelRegion { Pixels = value, Seen = frame };
			}
		}
	}
	public int w => source?.Width ?? Volatile.Read(ref pixels)?.width ?? 0;
	public int h => source?.Height ?? Volatile.Read(ref pixels)?.height ?? 0;
	internal CpuTexture GetTextureSnapshot()
	{
		if (source == null) return Volatile.Read(ref pixels);
		lock (gate) return resident.TryGetValue(new(source, 0, 0, source.Width, source.Height), out PixelRegion full) ? full.Pixels : null;
	}
	internal bool HasUsablePixels => source == null ? IsUsableTexture(GetTextureSnapshot()) :
		source.Available && source.Width > 0 && source.Height > 0 && (source.Width != 1 || source.Height != 1);
	internal static bool IsUsableTexture(CpuTexture snapshot, bool allowSinglePixel = false) => snapshot != null && snapshot.HasPixels &&
		(snapshot.BytesPerPixel == 4 || snapshot.BytesPerPixel == 3 || snapshot.BytesPerPixel == 1 && snapshot.Palette?.Length > 0) &&
		snapshot.width > 0 && snapshot.height > 0 && (long)snapshot.width * snapshot.height * snapshot.BytesPerPixel <= snapshot.PixelBytes.Length &&
		(allowSinglePixel || snapshot.width != 1 || snapshot.height != 1);
	internal bool ReplacePixelsFrom(Image replacement)
	{
		if (replacement == null || !replacement.HasUsablePixels) return false;
		source = replacement.source; Volatile.Write(ref pixels, source == null ? replacement.GetTextureSnapshot() : null);
		colorBlend = replacement.colorBlend; TintAmount = replacement.TintAmount; TintColor = replacement.TintColor; return true;
	}

	internal Image WithTint(float amount, int color)
	{
		Image result = source == null ? new Image(GetTextureSnapshot()) : new Image(source);
		result.TintAmount = amount; result.TintColor = color; return result;
	}

	public static Image createEmptyImage() => new Image(1, 1);
	public static Image createImage(string filename)
	{
		if (filename == null) return null;
		if (!PresentationState.Active) return null;
		if (Streaming) return FromFile(AssetCatalog.ImageFilePath(filename));
		string key = AssetCatalog.Zoom + ":" + filename.Trim().TrimStart('/');
		lock (resourceTextures)
			if (resourceTextures.TryGetValue(key, out var weak) && weak.TryGetTarget(out var shared)) return new Image(shared);
		Image loaded = FromBytes(AssetCatalog.LoadImageBytes(filename));
		if (loaded == null) return null;
		lock (resourceTextures)
		{
			if (resourceTextures.TryGetValue(key, out var weak) && weak.TryGetTarget(out var shared)) return new Image(shared);
			if (!resourceTextures.ContainsKey(key))
			{
				if (resourceOrder.Count == MaxSourceHints) resourceTextures.Remove(resourceOrder.Dequeue());
				resourceOrder.Enqueue(key);
			}
			resourceTextures[key] = new WeakReference<CpuTexture>(loaded.texture); return loaded;
		}
	}
	public static Image createImage(byte[] imageData) => FromBytes(imageData);
	public static Image createImage(sbyte[] imageData, int offset, int length)
	{
		if (imageData == null || offset < 0 || length < 0 || offset > imageData.Length - length) return null;
		using var stream = new MemoryStream((byte[])(object)imageData, offset, length, writable: false);
		return FromStream(stream);
	}
	public static Image createImage(int width, int height) => new Image(width, height);
	public static Image createImage(Image image)
	{
		CpuTexture original = image?.GetTextureSnapshot();
		if (original?.HasPixels != true) return null;
		using var bytes = original.Acquire();
		return new Image(new CpuTexture(original.width, original.height, bytes.Bytes.ToArray(), original.BytesPerPixel, original.Palette));
	}
	public static Image createImage(Image image, int x, int y, int width, int height, int transform)
	{
		CpuTexture original = image?.GetTextureSnapshot();
		if (original?.HasPixels != true || width <= 0 || height <= 0) return null;
		Image result = new Image(transform >= 4 ? height : width, transform >= 4 ? width : height);
		for (int dy = 0; dy < result.h; dy++) for (int dx = 0; dx < result.w; dx++)
		{
			(int ox, int oy) = transform switch
			{
				1 => (dx, height - 1 - dy), 2 => (width - 1 - dx, dy), 3 => (width - 1 - dx, height - 1 - dy),
				4 => (dy, dx), 5 => (dy, height - 1 - dx), 6 => (width - 1 - dy, dx), 7 => (width - 1 - dy, height - 1 - dx),
				_ => (dx, dy)
			};
			if ((uint)(x + ox) < original.width && (uint)(y + oy) < original.height)
				System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.texture.Data.AsSpan((dy * result.w + dx) * 4, 4), original.GetPixel((y + oy) * original.width + x + ox));
		}
		return result;
	}
	public static Image createRGBImage(int[] rgb, int width, int height, bool bl)
	{
		if (rgb == null || rgb.Length < width * height) return null;
		Image result = new Image(width, height); byte[] rgba = result.texture.Data;
		for (int i = 0; i < rgb.Length && i < width * height; i++)
		{
			int value = rgb[i], p = i * 4;
			rgba[p] = (byte)(value >> 16); rgba[p + 1] = (byte)(value >> 8); rgba[p + 2] = (byte)value;
			rgba[p + 3] = bl ? (byte)(value >> 24) : (byte)255;
		}
		return result;
	}
	private static Image FromBytes(byte[] bytes)
	{
		if (bytes == null) return null;
		using var stream = new MemoryStream(bytes, writable: false); return FromStream(stream);
	}
	private static Image FromStream(Stream stream)
	{
		if (!PresentationState.Active) return null;
		try
		{
			Span<byte> magic = stackalloc byte[4]; stream.ReadExactly(magic); stream.Position = 0;
			if (magic.SequenceEqual("CPX3"u8))
			{
				if (!PixelRaster.TryReadHeader(stream, out var header)) return null;
				uint[] palette = PixelRaster.ReadPalette(stream, header);
				return new Image(PixelRaster.ReadRegion(stream, header, palette, 0, 0, header.Width, header.Height, null));
			}
			byte[] rgba = PngCodec.DecodeStream(stream, out int width, out int height);
			return rgba == null ? null : new Image(new CpuTexture(width, height, rgba));
		}
		catch (InvalidDataException) { return null; }
		catch (IOException) { return null; }
	}
	public static byte convertSbyteToByte(sbyte value) => unchecked((byte)value);
	public static byte[] convertArrSbyteToArrByte(sbyte[] value) => value == null ? null : MemoryMarshal.AsBytes(value.AsSpan()).ToArray();
	public static int setColorFromRBG(int rgb) => rgb;
	public static byte[] loadData(string filename) => AssetCatalog.LoadDataBytes(filename);
	public static Image __createImage(int width, int height) => createImage(width, height);
	public static int getImageWidth(Image image) => image?.getWidth() ?? 0;
	public static int getImageHeight(Image image) => image?.getHeight() ?? 0;
	public int getWidth() => w / mGraphics.zoomLevel;
	public int getHeight() => h / mGraphics.zoomLevel;
	public int getRealImageWidth() => w;
	public int getRealImageHeight() => h;
	public static void setTextureQuality(CpuTexture texture) { }
	public int[] getColor()
	{
		CpuTexture snapshot = GetTextureSnapshot();
		if (snapshot?.HasPixels != true) return null;
		int[] result = new int[snapshot.width * snapshot.height];
		for (int i = 0; i < result.Length; i++) result[i] = ReadPixel(snapshot, i % snapshot.width, i / snapshot.width);
		return result;
	}
	public void getRGB(ref int[] data, int offset, int scanlength, int x, int y, int width, int height)
	{
		CpuTexture snapshot = GetTextureSnapshot();
		if (data == null || snapshot?.HasPixels != true) return;
		for (int row = 0; row < height; row++) for (int column = 0; column < width; column++)
		{
			int target = offset + row * scanlength + column;
			if ((uint)(x + column) < (uint)snapshot.width && (uint)(y + row) < (uint)snapshot.height && (uint)target < (uint)data.Length)
				data[target] = ReadPixel(snapshot, x + column, y + row);
		}
	}
}
