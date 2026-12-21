using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
public class ImgByName
{
	internal static void SuspendPresentation()
	{
		lock (cacheSyncRoot)
			foreach (var list in retainedImagesByName.Values)
				foreach (var weak in list)
					if (weak.TryGetTarget(out MainImage image)) image.timeImageNull = 0;
	}
	internal const long IdleMilliseconds = 30000;
	internal const long NamedBudgetBytes = 1L * 1024 * 1024;
	public static MyHashTable hashImagePath = new MyHashTable();
	private static readonly object cacheSyncRoot = new object();
	private static readonly ConditionalWeakTable<MainImage, MainImageMetadata> mainImageMetadata = new();
	private static readonly Dictionary<string, List<WeakReference<MainImage>>> retainedImagesByName =
		new Dictionary<string, List<WeakReference<MainImage>>>(StringComparer.Ordinal);

	internal static object SyncRoot => cacheSyncRoot;

	private sealed class MainImageMetadata
	{
		public long Revision;
		public bool RmsLoadInProgress;
		public long LastUsedAt = Environment.TickCount64;
		public readonly HashSet<string> RegisteredNames = new HashSet<string>(StringComparer.Ordinal);
	}

	public static void SetImage(string name, Image img, sbyte nFrame)
	{
		if (string.IsNullOrEmpty(name) || IsMissing(img)) return;
		string key = string.Empty + name;
		lock (cacheSyncRoot)
		{
			MyHashTable hash = hashImagePath;
			MainImage current = (MainImage)hash.get(key);
			long now = GameCanvas.timeNow / 1000;
			if (current == null)
			{
				current = new MainImage(img, NormalizeFrameCount(nFrame));
				hash.put(key, current);
				RegisterMainImage(key, current);
			}
			else
			{
				RegisterMainImage(key, current);
				ApplyServerImage(current, img, NormalizeFrameCount(nFrame), now);
			}

			if (retainedImagesByName.TryGetValue(key, out List<WeakReference<MainImage>> retained))
			{
				for (int i = retained.Count - 1; i >= 0; i--)
				{
					if (!retained[i].TryGetTarget(out MainImage old))
					{
						retained.RemoveAt(i);
						continue;
					}
					if (!ReferenceEquals(old, current))
						ApplyServerImage(old, img, NormalizeFrameCount(nFrame), now);
				}
				if (retained.Count == 0) retainedImagesByName.Remove(key);
			}
		}
	}

	internal static bool AcceptServerImage(string name, sbyte frames, sbyte[] bytes)
	{
		if (bytes != null) saveRMS(name, frames, bytes);
		if (!PresentationState.Active) return true;
		if (!Image.Streaming)
		{
			Image decoded = bytes == null ? null : Image.createImage(bytes, 0, bytes.Length);
			if (IsMissing(decoded)) return false;
			SetImage(name, decoded, frames); return true;
		}
		if (bytes == null) return false;
		Image image = Image.Persist(mGraphics.zoomLevel + "ImgByName_" + name, bytes, prefix: unchecked((byte)NormalizeFrameCount(frames)));
		if (IsMissing(image)) return false;
		SetImage(name, image, frames); return true;
	}

	private static sbyte NormalizeFrameCount(sbyte nFrame) => nFrame > 0 ? nFrame : (sbyte)1;

	private static void ApplyServerImage(MainImage target, Image source, sbyte nFrame, long now)
	{
		if (target.img == null) target.img = source;
		else UpdateImageInPlace(target.img, source);
		target.nFrame = nFrame;
		target.timeImageNull = 0;
		target.count = now;
		MainImageMetadata metadata = mainImageMetadata.GetValue(target, _ => new MainImageMetadata());
		metadata.Revision++;
		metadata.LastUsedAt = Environment.TickCount64;
	}

	private static void RegisterMainImage(string key, MainImage image)
	{
		MainImageMetadata metadata = mainImageMetadata.GetValue(image, _ => new MainImageMetadata());
		if (!metadata.RegisteredNames.Add(key)) return;
		if (!retainedImagesByName.TryGetValue(key, out List<WeakReference<MainImage>> retained))
			retainedImagesByName[key] = retained = new List<WeakReference<MainImage>>();
		retained.Add(new WeakReference<MainImage>(image));
	}

	private static bool IsMissing(Image image)
	{
		return image == null || !image.HasUsablePixels;
	}

	private static void UpdateImageInPlace(Image target, Image source)
	{
		if (target == null || source == null || !source.HasUsablePixels) return;
		target.ReplacePixelsFrom(source);
	}

	public static MainImage getImagePath(string nameImg, MyHashTable hash)
	{
		if (!PresentationState.Active)
		{
			lock (cacheSyncRoot)
			{
				MainImage deferred = (MainImage)hash.get(nameImg);
				if (deferred == null) { deferred = new MainImage(); hash.put(nameImg, deferred); RegisterMainImage(nameImg, deferred); }
				return deferred;
			}
		}
		string key = string.Empty + nameImg;
		MainImage mainImage;
		long revision;
		bool readRms = false;
		MainImageMetadata metadata;
		lock (cacheSyncRoot)
		{
			mainImage = (MainImage)hash.get(key);
			if (mainImage == null)
			{
				if (retainedImagesByName.TryGetValue(key, out var retained))
					for (int i = retained.Count - 1; i >= 0; i--)
						if (retained[i].TryGetTarget(out MainImage candidate) && !IsMissing(candidate.img))
						{
							mainImage = candidate;
							break;
						}
				mainImage ??= new MainImage();
				hash.put(key, mainImage);
			}
			RegisterMainImage(key, mainImage);
			metadata = mainImageMetadata.GetValue(mainImage, _ => new MainImageMetadata());
			metadata.LastUsedAt = Environment.TickCount64;
			mainImage.count = GameCanvas.timeNow / 1000;
			if (IsMissing(mainImage.img))
			{
				mainImage.timeImageNull--;
				if (mainImage.timeImageNull <= 0 && !metadata.RmsLoadInProgress)
				{
					mainImage.timeImageNull = 200;
					metadata.RmsLoadInProgress = true;
					readRms = true;
				}
			}
			revision = metadata.Revision;
		}

		if (readRms)
		{
			MainImage cached = null;
			try { cached = getFromRms(nameImg); }
			catch (Exception) { }
			bool requestServer = false;
			lock (cacheSyncRoot)
			{
				MainImage current = (MainImage)hash.get(key);
				metadata = mainImageMetadata.GetValue(mainImage, _ => new MainImageMetadata());
				metadata.RmsLoadInProgress = false;
				if (ReferenceEquals(current, mainImage) && metadata.Revision == revision && IsMissing(mainImage.img))
				{
					if (!IsMissing(cached?.img))
					{
						UpdateImageInPlace(mainImage.img, cached.img);
						if (mainImage.img == null) mainImage.img = cached.img;
						mainImage.nFrame = NormalizeFrameCount(cached.nFrame);
						mainImage.timeImageNull = 0;
						metadata.Revision++;
					}
					requestServer = IsMissing(mainImage.img);
					if (requestServer) mainImage.timeImageNull = 200;
				}
			}
			if (requestServer) Service.gI().getImgByName(nameImg);
		}
		return mainImage;
	}

	public static MainImage getFromRms(string nameImg)
	{
		if (!PresentationState.Active) return null;
		string text = mGraphics.zoomLevel + "ImgByName_" + nameImg;
		if (Image.Streaming)
		{
			if (!Rms.TryReadInfo(text, out long length, out byte frames) || length <= 1) return null;
			Image handle = Image.FromRms(text, 1);
			return handle == null || !handle.HasUsablePixels ? null : new MainImage(handle, NormalizeFrameCount(unchecked((sbyte)frames)));
		}
		MainImage result = null;
		sbyte[] array = null;
		array = Rms.loadRMS(text);
		if (array == null || array.Length <= 1)
		{
			return result;
		}
		try
		{
			result = new MainImage();
			result.nFrame = array[0] > 0 ? array[0] : (sbyte)1;
			result.img = Image.createImage(array, 1, array.Length - 1);
			if (IsMissing(result.img)) return null;
		}
		catch (Exception)
		{
			Console.Error.WriteLine(text + ">>>>>getFromRms: nulllllllllll 2222");
			return null;
		}
		return result;
	}

	public static void saveRMS(string nameImg, sbyte nFrame, sbyte[] data)
	{
		string text = mGraphics.zoomLevel + "ImgByName_" + nameImg;
		try
		{
			if (PngCodec.TryGetSize(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan()), out _, out _))
			{
				Rms.SaveResource(text, data, prefix: unchecked((byte)NormalizeFrameCount(nFrame)));
				return;
			}
			sbyte[] bytes = new sbyte[checked(data.Length + 1)];
			bytes[0] = nFrame;
			Array.Copy(data, 0, bytes, 1, data.Length);
			Rms.saveRMS(text, bytes);
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("Errr save rms: " + text + "  " + ex);
		}
	}

	internal static void Demand(MainImage image)
	{
		if (!PresentationState.Active || image == null || !IsMissing(image.img)) return;
		string name = null;
		lock (cacheSyncRoot)
			if (mainImageMetadata.TryGetValue(image, out MainImageMetadata metadata))
				foreach (string registered in metadata.RegisteredNames) { name = registered; break; }
		if (name != null) getImagePath(name, hashImagePath);
	}

	public static void checkDelHash(MyHashTable hash, int minute, bool isTrue)
	{
		lock (cacheSyncRoot)
		{
			if (isTrue)
			{
				hash.clear();
				PruneRetainedReferences();
				return;
			}
			MyVector myVector = new MyVector("checkDelHash");
			IDictionaryEnumerator enumerator = hash.GetEnumerator();
			while (enumerator.MoveNext())
			{
				MainImage mainImage = (MainImage)enumerator.Value;
				if (GameCanvas.timeNow / 1000 - mainImage.count > minute * 60)
					myVector.addElement((string)enumerator.Key);
			}
			for (int i = 0; i < myVector.size(); i++)
				hash.remove((string)myVector.elementAt(i));
			PruneRetainedReferences();
		}
	}

	internal static (int Count, long Bytes) GetMemorySnapshot()
	{
		lock (cacheSyncRoot)
		{
			int count = 0;
			long bytes = 0;
			IDictionaryEnumerator entries = hashImagePath.GetEnumerator();
			while (entries.MoveNext())
			{
				count++;
				bytes += ((MainImage)entries.Value).img?.GetTextureSnapshot()?.StorageBytes ?? 0;
			}
			return (count, bytes);
		}
	}

	internal static void PurgeUnused()
	{
		lock (cacheSyncRoot)
		{
			PruneRetainedReferences();
			List<string> unreferenced = null;
			IDictionaryEnumerator entries = hashImagePath.GetEnumerator();
			while (entries.MoveNext())
			{
				string key = (string)entries.Key;
				if (!retainedImagesByName.TryGetValue(key, out var retained) || retained.Count == 0)
				{
					(unreferenced ??= new List<string>()).Add(key);
				}
			}
			if (unreferenced != null)
				foreach (string key in unreferenced) hashImagePath.remove(key);
			EnforceNamedBudget();
		}
	}

	internal static void TrimUnused(long now = 0, long maxIdleMs = 0)
	{
		long idleThreshold = maxIdleMs > 0 ? maxIdleMs : IdleMilliseconds;
		if (now == 0) now = Environment.TickCount64;
		lock (cacheSyncRoot)
		{
			List<string> expired = null;
			IDictionaryEnumerator entries = hashImagePath.GetEnumerator();
			while (entries.MoveNext())
			{
				MainImage image = (MainImage)entries.Value;
				MainImageMetadata metadata = mainImageMetadata.GetValue(image, _ => new MainImageMetadata());
				if (!metadata.RmsLoadInProgress && now - metadata.LastUsedAt > idleThreshold)
					(expired ??= new List<string>()).Add((string)entries.Key);
			}
			if (expired != null)
				foreach (string key in expired) hashImagePath.remove(key);
			EnforceNamedBudget();
			PruneRetainedReferences();
		}
	}

	private static void EnforceNamedBudget()
	{
		if (Image.Streaming) return;
		long total = 0;
		IDictionaryEnumerator entries = hashImagePath.GetEnumerator();
		while (entries.MoveNext())
			total += ((MainImage)entries.Value).img?.GetTextureSnapshot()?.StorageBytes ?? 0;
		if (total <= NamedBudgetBytes) return;

		var victims = new List<(string Key, long Used, long Bytes, int Order)>();
		entries = hashImagePath.GetEnumerator();
		int order = 0;
		while (entries.MoveNext())
		{
			MainImage image = (MainImage)entries.Value;
			MainImageMetadata metadata = mainImageMetadata.GetValue(image, _ => new MainImageMetadata());
			if (!metadata.RmsLoadInProgress)
				victims.Add(((string)entries.Key, metadata.LastUsedAt,
					image.img?.GetTextureSnapshot()?.StorageBytes ?? 0, order));
			order++;
		}
		victims.Sort((a, b) => a.Used != b.Used ? a.Used.CompareTo(b.Used) : a.Order.CompareTo(b.Order));
		foreach (var victim in victims)
		{
			if (total <= NamedBudgetBytes) break;
			hashImagePath.remove(victim.Key);
			total -= victim.Bytes;
		}
	}

	private static void PruneRetainedReferences()
	{
		if (retainedImagesByName.Count == 0) return;
		List<string> emptyKeys = null;
		foreach (KeyValuePair<string, List<WeakReference<MainImage>>> entry in retainedImagesByName)
		{
			List<WeakReference<MainImage>> retained = entry.Value;
			for (int i = retained.Count - 1; i >= 0; i--)
				if (!retained[i].TryGetTarget(out _)) retained.RemoveAt(i);
			if (retained.Count == 0) (emptyKeys ??= new List<string>()).Add(entry.Key);
		}
		if (emptyKeys != null)
			for (int i = 0; i < emptyKeys.Count; i++) retainedImagesByName.Remove(emptyKeys[i]);
	}
}
