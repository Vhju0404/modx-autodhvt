using System;
using System.Collections.Generic;
using Assets.src.e;

public class SmallImage
{
	internal static void SuspendPresentation()
	{
		lock (waitingDownloadSync) { waitingDownloadQueue.Clear(); waitingDownloadIds.Clear(); }
		InvalidateBigRmsPreload();
		lock (CacheSyncRoot)
			if (imgNew != null) foreach (Small image in imgNew) image?.ResetRequests();
	}
	internal static readonly object CacheSyncRoot = new object();

	public readonly record struct AtlasRegion(short Atlas, short X, short Y, short Width, short Height);
	public static AtlasRegion[] smallImg;

	public static SmallImage instance;

	public static Image[] imgbig;
	private static System.Threading.Tasks.Task<Image>[] bigImagePreloads = new System.Threading.Tasks.Task<Image>[5];
	private static bool[] bigImageAttempted = new bool[5];
	private static readonly object bigImageSync = new object();
	private static int bigImageGeneration;
	private static readonly long[] bigImageLastUsed = new long[5];
	private static readonly int[] bigImageWidths = new int[5];
	private static readonly int[] bigImageHeights = new int[5];
	internal const long IdleMilliseconds = 30000;
	internal const long IconBudgetBytes = 1536L * 1024;

	public static Small[] imgNew;

	public static Image imgEmpty = null;

	public static sbyte[] newSmallVersion;
	private static bool versionsKnown;

	private static readonly object waitingDownloadSync = new object();
	private static readonly Queue<int> waitingDownloadQueue = new Queue<int>();
	private static readonly HashSet<int> waitingDownloadIds = new HashSet<int>();

	private static readonly Dictionary<long, int> knownIconSizes = new Dictionary<long, int>();
	private static readonly Queue<long> knownIconOrder = new Queue<long>();
	internal const int MaxKnownIconSizes = 1024;

	private static long IconSizeKey(int id) { return ((long)mGraphics.zoomLevel << 32) | (uint)id; }

	internal static void RecordIconSize(int id, Image image)
	{
		if (image == null || !image.HasUsablePixels) return;
		int zoom = mGraphics.zoomLevel;
		if (zoom < 1) return;
		int w = image.getRealImageWidth() / zoom, h = image.getRealImageHeight() / zoom;
		if (w <= 0 || h <= 0 || w > 0xFFFF || h > 0xFFFF) return;
		lock (CacheSyncRoot)
		{
			long key = IconSizeKey(id);
			if (!knownIconSizes.ContainsKey(key))
			{
				if (knownIconOrder.Count == MaxKnownIconSizes)
					knownIconSizes.Remove(knownIconOrder.Dequeue());
				knownIconOrder.Enqueue(key);
			}
			knownIconSizes[key] = (w << 16) | h;
		}
	}

	internal static int KnownIconSizeCount
	{
		get { lock (CacheSyncRoot) return knownIconSizes.Count; }
	}

	private static bool IsKnownOffscreen(mGraphics g, int id, int x, int y, int transform, int anchor)
	{
		int packed;
		lock (CacheSyncRoot)
		{
			if (!knownIconSizes.TryGetValue(IconSizeKey(id), out packed)) return false;
		}
		return !g.IsRegionVisible(packed >> 16, packed & 0xFFFF, transform, x, y, anchor);
	}

	public static int smallCount;

	public static short maxSmall;

	public SmallImage()
	{
		readImage();
	}

	public static void InvalidateBigRmsPreload()
	{
		lock (bigImageSync)
		{
			bigImageGeneration++;
			bigImagePreloads = new System.Threading.Tasks.Task<Image>[5];
			bigImageAttempted = new bool[5];
			Array.Clear(bigImageWidths);
			Array.Clear(bigImageHeights);
			System.Threading.Volatile.Write(ref imgbig, (Image[])null);
		}
	}

	private static Image EnsureBigAtlas(int index)
	{
		if ((uint)index >= 5) return null;
		if (Image.Streaming)
		{
			lock (bigImageSync)
			{
				imgbig ??= new Image[5];
				if (imgbig[index] == null && !bigImageAttempted[index])
				{
					imgbig[index] = LoadBigImage(index); bigImageAttempted[index] = true;
				}
				return imgbig[index];
			}
		}
		while (true)
		{
			System.Threading.Tasks.Task<Image> preload;
			int generation;
			Image[] images;
			lock (bigImageSync)
			{
				images = System.Threading.Volatile.Read(ref imgbig);
				if (images != null && System.Threading.Volatile.Read(ref images[index]) != null)
				{
					bigImageWidths[index] = images[index].getWidth();
					bigImageHeights[index] = images[index].getHeight();
					return images[index];
				}
				if (bigImageAttempted[index]) return null;
				if (images == null)
				{
					images = new Image[5];
					System.Threading.Volatile.Write(ref imgbig, images);
				}
				generation = bigImageGeneration;
				preload = bigImagePreloads[index];
				if (preload == null)
				{
					preload = System.Threading.Tasks.Task.Run(() => LoadBigImage(index));
					bigImagePreloads[index] = preload;
				}
			}

			Image loaded;
			try { loaded = preload.GetAwaiter().GetResult(); }
			catch (Exception) { loaded = LoadBigImage(index); }

			lock (bigImageSync)
			{
				if (generation != bigImageGeneration) continue;
				images = System.Threading.Volatile.Read(ref imgbig);
				if (images == null) continue;
				bigImageAttempted[index] = true;
				bigImageLastUsed[index] = Environment.TickCount64;
				if (System.Threading.Volatile.Read(ref images[index]) == null)
					System.Threading.Volatile.Write(ref images[index], loaded);
				bigImageWidths[index] = images[index]?.getWidth() ?? 0;
				bigImageHeights[index] = images[index]?.getHeight() ?? 0;
				if (ReferenceEquals(bigImagePreloads[index], preload)) bigImagePreloads[index] = null;
				return System.Threading.Volatile.Read(ref images[index]);
			}
		}
	}

	private static Image LoadBigImage(int index)
	{
		long start = Session_ME.Diagnostics == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
		Image image = GameCanvas.loadImageRMS("/img/Big" + index + ".png");
		if (Session_ME.Diagnostics != null)
			Session_ME.Diagnostics.AddOperation("Big" + index,
				System.Diagnostics.Stopwatch.GetTimestamp() - start);
		return image;
	}

	public static void freeBig()
	{
		InvalidateBigRmsPreload();
	}

	public static void loadBigImage()
	{
		imgEmpty = Image.createRGBImage(new int[1], 1, 1, bl: true);
	}

	public static void init()
	{
		instance = null;
		instance = new SmallImage();
	}

	public void readData(byte[] data)
	{
	}

	public void readImage()
	{
		int num = 0;
		try
		{
			DataInputStream dataInputStream = new DataInputStream(Rms.loadRMS("NR_image"));
			short num2 = dataInputStream.readShort();
			AtlasRegion[] regions = new AtlasRegion[num2];
			for (int j = 0; j < num2; j++)
			{
				num++;
				regions[j] = new AtlasRegion((short)dataInputStream.readUnsignedByte(), dataInputStream.readShort(),
					dataInputStream.readShort(), dataInputStream.readShort(), dataInputStream.readShort());
			}
			System.Threading.Volatile.Write(ref smallImg, regions);
		}
		catch (Exception ex)
		{
			Cout.LogError3("Loi readImage: " + ex.ToString() + "i= " + num);
		}
	}

	public static void clearHastable()
	{
	}

	public static void SetVersions(sbyte[] versions)
	{
		lock (CacheSyncRoot)
		{
			Small[] old = imgNew;
			Small[] current = new Small[System.Math.Max(versions.Length, old == null ? 0 : old.Length)];
			if (old != null) Array.Copy(old, current, System.Math.Min(old.Length, current.Length));
			newSmallVersion = versions;
			versionsKnown = true;
			maxSmall = (short)versions.Length;
			imgNew = current;
			knownIconSizes.Clear();
			knownIconOrder.Clear();
			for (int i = 0; i < current.Length && i < versions.Length; i++)
				if (current[i] != null)
					current[i].NeedsRefresh = current[i].Version >= 0 && current[i].Version != versions[i];
		}
	}

	public static void PrepareCharacterSelection(short capacity)
	{
		lock (CacheSyncRoot)
		{
			if (imgNew == null) imgNew = new Small[capacity];
			else if (imgNew.Length < capacity) Array.Resize(ref imgNew, capacity);
			newSmallVersion = new sbyte[capacity];
			versionsKnown = false;
			maxSmall = capacity;
			knownIconSizes.Clear();
			knownIconOrder.Clear();
			foreach (Small small in imgNew)
				if (small != null) small.NeedsRefresh = false;
		}
	}

	public static bool ShouldDownload(Small small)
	{
		if (!PresentationState.Active) return false;
		lock (CacheSyncRoot)
			return small != null && imgNew != null && (uint)small.id < (uint)imgNew.Length &&
				ReferenceEquals(imgNew[small.id], small) && (small.IsPlaceholder || small.NeedsRefresh);
	}

	public static bool TryDequeueWaitingDownload(out int id, out Small small)
	{
		lock (waitingDownloadSync)
		{
			if (waitingDownloadQueue.Count == 0)
			{
				id = -1;
				small = null;
				return false;
			}

			id = waitingDownloadQueue.Dequeue();
			waitingDownloadIds.Remove(id);
		}

		lock (CacheSyncRoot)
			small = imgNew != null && (uint)id < (uint)imgNew.Length ? imgNew[id] : null;
		return true;
	}

	private static void EnqueueWaitingDownload(int id)
	{
		if (!PresentationState.Active) return;
		lock (waitingDownloadSync)
			if (waitingDownloadIds.Add(id)) waitingDownloadQueue.Enqueue(id);
	}

	public static bool AcceptServerImage(int id, sbyte[] data)
	{
		if (data == null || data.Length < 8)
			return false;

		try
		{
			Rms.saveRMS(mGraphics.zoomLevel + "Small" + id, data);
			if (!Image.Streaming) Rms.SaveResource(mGraphics.zoomLevel + "Small" + id, data);
		}
		catch (Exception ex) { Cout.LogError("Cannot cache icon " + id + ": " + ex.Message); }

		if (!PresentationState.Active || !IsIconInUse(id))
		{
			return true;
		}

		lock (CacheSyncRoot)
			if (imgNew == null || (uint)id >= (uint)imgNew.Length) return false;
		Image image = Image.Persist(mGraphics.zoomLevel + "Small" + id, data);
		if (image == null || (image.getRealImageWidth() == 1 && image.getRealImageHeight() == 1))
			return false;
		int version = data.Length % 127;
		lock (CacheSyncRoot)
		{
			if (imgNew == null || (uint)id >= (uint)imgNew.Length) return false;
			Small small = imgNew[id];
			if (small == null) imgNew[id] = new Small(image, id, version);
			else small.SetImage(image, version);
		}
		return true;
	}

	private static Image LoadLocalImage(int id, out bool needsRefresh, out int version)
	{
		needsRefresh = false;
		version = -1;
		Image image = GameCanvas.loadImage("/SmallImage/Small" + id + ".png");
		if (image != null && image.HasUsablePixels) return image;
		if (Image.Streaming)
		{
			string key = mGraphics.zoomLevel + "Small" + id;
			if (!Rms.TryReadInfo(key, out long length, out _)) return null;
			image = Image.FromRms(key);
			if (image == null || !image.HasUsablePixels) return null;
			version = (int)(length % 127);
			needsRefresh = versionsKnown && newSmallVersion != null && id < newSmallVersion.Length && version != newSmallVersion[id];
			return image;
		}
		sbyte[] bytes = Rms.loadRMS(mGraphics.zoomLevel + "Small" + id);
		if (bytes == null) return null;
		image = Image.createImage(bytes, 0, bytes.Length);
		if (image == null || !image.HasUsablePixels) return null;
		version = Rms.TryReadInfo(mGraphics.zoomLevel + "Small" + id, out long originalLength, out _) ? (int)(originalLength % 127) : bytes.Length % 127;
		needsRefresh = versionsKnown && newSmallVersion != null && id < newSmallVersion.Length &&
			version != newSmallVersion[id];
		return image;
	}

	private static void RequestIfNeeded(Small small)
	{
		if (!PresentationState.Active) return;
		bool loadLocal;
		lock (CacheSyncRoot)
		{
			if (!IsCurrent(small)) return;
			bool isPlaceholder = small.IsPlaceholder;
			if (!isPlaceholder && !small.NeedsRefresh) return;
			loadLocal = isPlaceholder && small.ReserveLocalLoad();
		}
		if (loadLocal)
		{
			Image local = LoadLocalImage(small.id, out bool refresh, out int version);
			if (local != null)
			{
				ApplyLocalIfPlaceholder(small, local, refresh, version);
			}
		}
		lock (CacheSyncRoot)
		{
			if (!IsCurrent(small) || (!small.IsPlaceholder && !small.NeedsRefresh) || !small.ReserveRequest()) return;
		}
		if (GameCanvas.currentScreen is SelectCharScr || GameCanvas.currentScreen is CreateCharScr || GameCanvas.currentScreen is ChooseCharScr || GameCanvas.currentScreen == GameCanvas._SelectCharScr)
			Service.gI().requestIcon(small.id);
		else
			EnqueueWaitingDownload(small.id);
	}

	public static void createImage(int id)
	{
		if (!PresentationState.Active) return;
		Small current;
		lock (CacheSyncRoot)
		{
			if (imgNew == null || (uint)id >= (uint)imgNew.Length) return;
			current = imgNew[id];
		}
		if (current != null) { RequestIfNeeded(current); return; }
		Image image = LoadLocalImage(id, out bool refresh, out int version);
		Small small = InstallLocalIfMissing(id, image, refresh, version);
		if (small == null) return;
		RequestIfNeeded(small);
	}

	private static bool IsCurrent(Small small)
	{
		return small != null && imgNew != null && (uint)small.id < (uint)imgNew.Length &&
			ReferenceEquals(imgNew[small.id], small);
	}

	internal static Small InstallLocalIfMissing(int id, Image image, bool refresh, int version)
	{
		lock (CacheSyncRoot)
		{
			if (imgNew == null || (uint)id >= (uint)imgNew.Length) return null;
			if (imgNew[id] == null)
				imgNew[id] = new Small(image ?? imgEmpty, id, version) { NeedsRefresh = refresh };
			return imgNew[id];
		}
	}

	internal static bool ApplyLocalIfPlaceholder(Small small, Image image, bool refresh, int version)
	{
		lock (CacheSyncRoot)
		{
			if (!IsCurrent(small) || !small.IsPlaceholder || image == null || !image.HasUsablePixels) return false;
			small.SetImage(image, version);
			small.NeedsRefresh = refresh;
			return true;
		}
	}

	public static void drawSmallImage(mGraphics g, int id, int x, int y, int transform, int anchor)
	{
		if (!PresentationState.Active) return;
		if (TryDrawAtlas(g, id, x, y, transform, anchor)) return;
		if (IsKnownOffscreen(g, id, x, y, transform, anchor)) return;
		Small small = GetStandalone(id);
		if (small != null) small.paint(g, transform, x, y, anchor);
	}

	public static void drawSmallImage(mGraphics g, int id, int f, int x, int y, int w, int h, int transform, int anchor)
	{
		if (!PresentationState.Active) return;
		if (!g.IsRegionVisible(w, h, transform, x, y, anchor)) return;
		if (TryDrawAtlasFrame(g, id, f, x, y, w, h, transform, anchor)) return;
		Small small = GetStandalone(id);
		if (small != null) small.paint(g, transform, f, x, y, w, h, anchor);
	}

	private static Small GetStandalone(int id)
	{
		if (!PresentationState.Active) return null;
		Small small;
		lock (CacheSyncRoot)
		{
			if (imgNew == null || (uint)id >= (uint)imgNew.Length) return null;
			small = imgNew[id];
		}
		if (small == null) { createImage(id); lock (CacheSyncRoot) small = imgNew != null && (uint)id < (uint)imgNew.Length ? imgNew[id] : null; }
		else RequestIfNeeded(small);
		return small;
	}

	public static Image GetRenderableImage(int id)
	{
		if (!PresentationState.Active) return null;
		Small small = GetStandalone(id);
		if (small == null) return null;
		lock (CacheSyncRoot)
		{
			if (!IsCurrent(small) || small.IsPlaceholder) return null;
			small.MarkUsed();
			return small.img;
		}
	}

	private static bool TryDrawAtlas(mGraphics g, int id, int x, int y, int transform, int anchor)
	{
		AtlasRegion[] regions = System.Threading.Volatile.Read(ref smallImg);
		if (regions == null || (uint)id >= (uint)regions.Length) return false;
		AtlasRegion region = regions[id];
		if (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0 ||
			region.X >= 256 || region.Y >= 256 || region.Width >= 256 || region.Height >= 256 || (uint)region.Atlas >= 5)
			return false;
		if (!g.IsRegionVisible(region.Width, region.Height, transform, x, y, anchor))
		{
			if (Image.Streaming) return true;
			lock (bigImageSync)
				if (region.X + region.Width <= bigImageWidths[region.Atlas] &&
					region.Y + region.Height <= bigImageHeights[region.Atlas]) return true;
		}
		Image atlas = EnsureBigAtlas(region.Atlas);
		if (atlas == null || !atlas.HasUsablePixels || region.X + region.Width > atlas.getWidth() || region.Y + region.Height > atlas.getHeight()) return false;
		if (!g.IsRegionVisible(region.Width, region.Height, transform, x, y, anchor)) return true;
		lock (bigImageSync) bigImageLastUsed[region.Atlas] = Environment.TickCount64;
		g.drawRegion(atlas, region.X, region.Y, region.Width, region.Height, transform, x, y, anchor);
		return true;
	}

	private static bool TryDrawAtlasFrame(mGraphics g, int id, int f, int x, int y,
		int w, int h, int transform, int anchor)
	{
		AtlasRegion[] regions = System.Threading.Volatile.Read(ref smallImg);
		if (regions == null || (uint)id >= (uint)regions.Length) return false;
		AtlasRegion region = regions[id];
		if (region.Atlas == 4 || region.Width <= 0 || region.Height <= 0 || region.X >= 256 ||
			region.Y >= 256 || region.Width >= 256 || region.Height >= 256 || (uint)region.Atlas >= 5) return false;
		Image atlas = EnsureBigAtlas(region.Atlas);
		if (atlas == null || !atlas.HasUsablePixels || w <= 0 || h <= 0 || f < 0 ||
			w > atlas.getWidth() || (f + 1) * h > atlas.getHeight()) return false;
		lock (bigImageSync) bigImageLastUsed[region.Atlas] = Environment.TickCount64;
		g.drawRegion(atlas, 0, f * w, w, h, transform, x, y, anchor);
		return true;
	}

	private static void EnforceIconBudget()
	{
		if (imgNew == null) return;

		long total = 0;
		for (int i = 0; i < imgNew.Length; i++)
		{
			Small small = imgNew[i];
			if (small == null) continue;
			total += small.img?.GetTextureSnapshot()?.StorageBytes ?? 0;
		}
		if (total <= IconBudgetBytes) return;
		var victims = new List<(long Used, int Index, long Bytes)>();
		for (int i = 0; i < imgNew.Length; i++)
		{
			Small small = imgNew[i];
			if (small == null || small.IsPlaceholder) continue;
			if (Char.CurrentPlayer?.isCharBodyImageID(small.id) == true) continue;
			long bytes = small.img?.GetTextureSnapshot()?.StorageBytes ?? 0;
			if (bytes > 0) victims.Add((small.LastUsedAt, i, bytes));
		}
		victims.Sort((a, b) => a.Used != b.Used ? a.Used.CompareTo(b.Used) : a.Index.CompareTo(b.Index));
		foreach (var victim in victims)
		{
			if (total <= IconBudgetBytes) break;
			total -= victim.Bytes;
			imgNew[victim.Index] = null;
			smallCount--;
		}
	}

	internal static (int Count, long Bytes, int AtlasCount, long AtlasBytes) GetMemorySnapshot()
	{
		int count = 0, atlasCount = 0;
		long bytes = 0, atlasBytes = 0;
		lock (CacheSyncRoot)
			if (imgNew != null)
				foreach (Small small in imgNew)
					if (small != null) { count++; bytes += small.img?.GetTextureSnapshot()?.StorageBytes ?? 0; }
		lock (bigImageSync)
			if (imgbig != null)
				foreach (Image image in imgbig)
					if (image != null) { atlasCount++; atlasBytes += image.GetTextureSnapshot()?.StorageBytes ?? 0; }
		return (count, bytes, atlasCount, atlasBytes);
	}

	public static bool IsIconInUse(int id)
	{
		Char my = Char.myCharz();
		if (my != null)
		{
			if (my.isCharBodyImageID(id)) return true;
			if (my.arrItemBody != null)
			{
				for (int i = 0; i < my.arrItemBody.Length; i++)
				{
					Item it = my.arrItemBody[i];
					if (it != null && it.template != null && it.template.iconID == id) return true;
				}
			}
			if (my.arrItemBag != null && GameCanvas.panel != null && GameCanvas.panel.isShow && (GameCanvas.panel.type == 0 || GameCanvas.panel.type == 12 || GameCanvas.panel.type == 2 || GameCanvas.panel.type == 3))
			{
				for (int i = 0; i < my.arrItemBag.Length; i++)
				{
					Item it = my.arrItemBag[i];
					if (it != null && it.template != null && it.template.iconID == id) return true;
				}
			}
			if (my.arrItemBox != null && GameCanvas.panel != null && GameCanvas.panel.isShow && GameCanvas.panel.type == 0)
			{
				for (int i = 0; i < my.arrItemBox.Length; i++)
				{
					Item it = my.arrItemBox[i];
					if (it != null && it.template != null && it.template.iconID == id) return true;
				}
			}
			if (my.petFollow != null && my.petFollow.smallID == id) return true;
		}

		Char pet = Char.myPetz();
		if (pet != null)
		{
			if (pet.isCharBodyImageID(id)) return true;
			if (pet.arrItemBody != null)
			{
				for (int i = 0; i < pet.arrItemBody.Length; i++)
				{
					Item it = pet.arrItemBody[i];
					if (it != null && it.template != null && it.template.iconID == id) return true;
				}
			}
		}

		if (GameCanvas.currentScreen == SelectCharScr.instance || GameCanvas.currentScreen is SelectCharScr || GameCanvas.currentScreen == GameCanvas._SelectCharScr)
		{
			Char sc = SelectCharScr.instance?.mychar ?? GameCanvas._SelectCharScr?.mychar;
			if (sc != null && sc.isCharBodyImageID(id)) return true;
		}

		if (ServerListScreen.listChar != null)
		{
			for (int i = 0; i < ServerListScreen.listChar.Length; i++)
			{
				Char sc = ServerListScreen.listChar[i];
				if (sc != null && sc.isCharBodyImageID(id)) return true;
			}
		}

		if (GameCanvas.currentScreen == CreateCharScr.instance || GameCanvas.currentScreen is CreateCharScr)
		{
			for (int g = 0; g < 3; g++)
			{
				for (int h = 0; h < 3; h++)
				{
					if (PartContainsIcon(CreateCharScr.hairID[g][h], id)) return true;
				}
				if (PartContainsIcon(CreateCharScr.defaultLeg[g], id)) return true;
				if (PartContainsIcon(CreateCharScr.defaultBody[g], id)) return true;
			}
		}

		if (ChooseCharScr.playerData != null && (GameCanvas.currentScreen is ChooseCharScr || GameCanvas.currentScreen == GameCanvas.chooseCharScr))
		{
			for (int i = 0; i < ChooseCharScr.playerData.Length; i++)
			{
				PlayerData pd = ChooseCharScr.playerData[i];
				if (pd != null)
				{
					if (PartContainsIcon(pd.head, id) || PartContainsIcon(pd.leg, id) || PartContainsIcon(pd.body, id))
						return true;
				}
			}
		}

		if (GameScr.keySkill != null)
		{
			for (int i = 0; i < GameScr.keySkill.Length; i++)
			{
				Skill s = GameScr.keySkill[i];
				if (s != null && s.template != null && s.template.iconId == id) return true;
			}
		}
		if (GameScr.onScreenSkill != null)
		{
			for (int i = 0; i < GameScr.onScreenSkill.Length; i++)
			{
				Skill s = GameScr.onScreenSkill[i];
				if (s != null && s.template != null && s.template.iconId == id) return true;
			}
		}

		if (GameScr.vCharInMap != null)
		{
			for (int i = 0; i < GameScr.vCharInMap.size(); i++)
			{
				if (GameScr.vCharInMap.elementAt(i) is Char c)
				{
					if (c.isCharBodyImageID(id)) return true;
					if (c.arrItemBody != null)
					{
						for (int j = 0; j < c.arrItemBody.Length; j++)
						{
							Item it = c.arrItemBody[j];
							if (it != null && it.template != null && it.template.iconID == id) return true;
						}
					}
					if (c.petFollow != null && c.petFollow.smallID == id) return true;
				}
			}
		}

		if (GameScr.vNpc != null)
		{
			for (int i = 0; i < GameScr.vNpc.size(); i++)
			{
				if (GameScr.vNpc.elementAt(i) is Npc npc && npc.avatar == id) return true;
			}
		}

		if (GameScr.vItemMap != null)
		{
			for (int i = 0; i < GameScr.vItemMap.size(); i++)
			{
				if (GameScr.vItemMap.elementAt(i) is ItemMap itm && itm.template != null && itm.template.iconID == id) return true;
			}
		}

		if (Char.vItemTime != null)
		{
			for (int i = 0; i < Char.vItemTime.size(); i++)
			{
				if (Char.vItemTime.elementAt(i) is ItemTime it && it.idIcon == id) return true;
			}
		}
		if (GameScr.textTime != null)
		{
			for (int i = 0; i < GameScr.textTime.size(); i++)
			{
				if (GameScr.textTime.elementAt(i) is ItemTime it && it.idIcon == id) return true;
			}
		}

		if (GameCanvas.panel != null && GameCanvas.panel.isShow)
		{
			if (my?.arrItemShop != null)
			{
				for (int s = 0; s < my.arrItemShop.Length; s++)
				{
					Item[] shopTab = my.arrItemShop[s];
					if (shopTab == null) continue;
					for (int j = 0; j < shopTab.Length; j++)
					{
						Item it = shopTab[j];
						if (it?.template != null && it.template.iconID == id) return true;
					}
				}
			}
		}

		return false;
	}

	public static bool PartContainsIcon(int partId, int iconId)
	{
		if (GameScr.parts == null || (uint)partId >= (uint)GameScr.parts.Length) return false;
		Part part = GameScr.parts[partId];
		if (part?.pi == null) return false;
		for (int i = 0; i < part.pi.Length; i++)
		{
			if (part.pi[i] != null && part.pi[i].id == iconId) return true;
		}
		return false;
	}

	public static void FreeIconIfUnused(int id)
	{
		if (id < 0) return;
		lock (CacheSyncRoot)
		{
			if (imgNew == null || (uint)id >= (uint)imgNew.Length) return;
			if (imgNew[id] == null) return;
			if (!IsIconInUse(id))
			{
				imgNew[id] = null;
				if (smallCount > 0) smallCount--;
			}
		}
	}

	public static void FreeCharIconsIfUnused(Char departing)
	{
		if (departing == null) return;
		if (departing.arrItemBody != null)
		{
			for (int i = 0; i < departing.arrItemBody.Length; i++)
			{
				Item it = departing.arrItemBody[i];
				if (it?.template != null) FreeIconIfUnused(it.template.iconID);
			}
		}
		if (departing.petFollow != null) FreeIconIfUnused(departing.petFollow.smallID);
		FreePartIconsIfUnused(departing.head);
		FreePartIconsIfUnused(departing.body);
		FreePartIconsIfUnused(departing.leg);
		FreePartIconsIfUnused(departing.bag);
	}

	public static void FreePartIconsIfUnused(int partId)
	{
		if (GameScr.parts == null || (uint)partId >= (uint)GameScr.parts.Length) return;
		Part part = GameScr.parts[partId];
		if (part?.pi == null) return;
		for (int i = 0; i < part.pi.Length; i++)
		{
			FreeIconIfUnused(part.pi[i].id);
		}
	}

	public static void CleanUnusedIcons()
	{
		lock (CacheSyncRoot)
		{
			smallCount = 0;
			if (imgNew != null)
			{
				for (int i = 0; i < imgNew.Length; i++)
				{
					Small small = imgNew[i];
					if (small == null) continue;
					if (IsIconInUse(small.id))
					{
						smallCount++;
						continue;
					}
					imgNew[i] = null;
				}
			}
		}
	}

	internal static void PurgeUnused()
	{
		CleanUnusedIcons();
		lock (bigImageSync)
		{
			Image[] images = System.Threading.Volatile.Read(ref imgbig);
			if (images != null)
			{
				for (int i = 0; i < images.Length; i++)
				{
					System.Threading.Volatile.Write(ref images[i], (Image)null);
					bigImageAttempted[i] = false;
				}
			}
		}
	}

	internal static void TrimUnused(long now = 0, long maxIdleMs = 0)
	{
		if (now == 0) now = Environment.TickCount64;
		lock (CacheSyncRoot)
		{
			smallCount = 0;
			if (imgNew != null)
				for (int i = 0; i < imgNew.Length; i++)
				{
					imgNew[i]?.TrimIdle(now, maxIdleMs);
					if (imgNew[i] != null) smallCount++;
				}
			EnforceIconBudget();
		}
		long threshold = maxIdleMs > 0 ? maxIdleMs : IdleMilliseconds;
		lock (bigImageSync)
		{
			Image[] images = System.Threading.Volatile.Read(ref imgbig);
			if (images == null) return;
			for (int i = 0; i < images.Length; i++)
				if (images[i] != null && now - bigImageLastUsed[i] > threshold)
				{
					System.Threading.Volatile.Write(ref images[i], (Image)null);
					bigImageAttempted[i] = false;
				}
		}
	}
}
