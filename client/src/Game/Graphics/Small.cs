namespace Assets.src.e;

public class Small
{
	public Image img;

	public int id;

	public int timePaint;

	public int timeUpdate;

	internal long LastUsedAt;
	private long lastRequestAt;
	private long lastLocalLoadAt;
	private const long LocalLoadRetryDelayMilliseconds = 5000;
	public bool NeedsRefresh;
	public int Version = -1;

	public Small(Image img, int id, int version = -1)
	{
		this.img = img;
		this.id = id;
		Version = version;
		timePaint = 0;
		timeUpdate = 0;
		LastUsedAt = System.Environment.TickCount64;
		lastRequestAt = long.MinValue;
		lastLocalLoadAt = long.MinValue;
		SmallImage.RecordIconSize(id, img);
	}

	public bool IsPlaceholder
	{
		get { lock (SmallImage.CacheSyncRoot) return img == null || img == SmallImage.imgEmpty || !img.HasUsablePixels; }
	}

	public void MarkUsed()
	{
		lock (SmallImage.CacheSyncRoot) LastUsedAt = System.Environment.TickCount64;
	}

	public bool ReserveRequest()
	{
		lock (SmallImage.CacheSyncRoot)
		{
			long now = System.Environment.TickCount64;
			if (lastRequestAt != long.MinValue && now - lastRequestAt < 5000) return false;
			lastRequestAt = now;
			return true;
		}
	}
	internal void ResetRequests() { lastRequestAt = lastLocalLoadAt = long.MinValue; }

	public bool ReserveLocalLoad()
	{
		lock (SmallImage.CacheSyncRoot)
		{
			long now = System.Environment.TickCount64;
			if (lastLocalLoadAt != long.MinValue && now - lastLocalLoadAt < LocalLoadRetryDelayMilliseconds) return false;
			lastLocalLoadAt = now;
			return true;
		}
	}

	public void SetImage(Image image, int version)
	{
		lock (SmallImage.CacheSyncRoot)
		{
			if (image == null || !image.HasUsablePixels) return;
			if (img != null && img != SmallImage.imgEmpty)
			{
				if (!img.ReplacePixelsFrom(image)) return;
			}
			else img = image;
			Version = version;
			NeedsRefresh = false;
			LastUsedAt = System.Environment.TickCount64;
			SmallImage.RecordIconSize(id, image);
		}
	}

	public void paint(mGraphics g, int transform, int x, int y, int anchor)
	{
		Image image;
		CpuTexture texture;
		int width, height;
		lock (SmallImage.CacheSyncRoot)
		{
			image = img;
			if (image == null || image == SmallImage.imgEmpty || !image.HasUsablePixels) return;
			if (!g.IsRegionVisible(image.getWidth(), image.getHeight(), transform, x, y, anchor)) return;
			texture = image.GetTextureSnapshot();
			width = texture == null ? image.getWidth() : texture.width / mGraphics.zoomLevel;
			height = texture == null ? image.getHeight() : texture.height / mGraphics.zoomLevel;
			LastUsedAt = System.Environment.TickCount64;
		}
		int zoom = mGraphics.zoomLevel;
		g.drawRegion(image, texture, 0, 0, width, height, transform, x, y, anchor);
	}

	public void paint(mGraphics g, int transform, int f, int x, int y, int w, int h, int anchor)
	{
		paint(g, transform, f, x, y, w, h, anchor, isClip: false);
	}

	public void paint(mGraphics g, int transform, int f, int x, int y, int w, int h, int anchor, bool isClip)
	{
		Image image;
		CpuTexture texture;
		lock (SmallImage.CacheSyncRoot)
		{
			image = img;
			if (image == null || image == SmallImage.imgEmpty || !image.HasUsablePixels) return;
			if (!g.IsRegionVisible(w, h, transform, x, y, anchor)) return;
			texture = image.GetTextureSnapshot();
			LastUsedAt = System.Environment.TickCount64;
		}
		g.drawRegion(image, texture, 0, f * w, w, h, transform, x, y, anchor);
	}

	internal void TrimIdle(long now = 0, long maxIdleMs = 0)
	{
		long idleThreshold = maxIdleMs > 0 ? maxIdleMs : SmallImage.IdleMilliseconds;
		lock (SmallImage.CacheSyncRoot)
		{
			if (now - LastUsedAt <= idleThreshold) return;
			if (SmallImage.imgNew == null || (uint)id >= (uint)SmallImage.imgNew.Length || SmallImage.imgNew[id] != this) return;
			if (Char.CurrentPlayer?.isCharBodyImageID(id) == true) return;
			SmallImage.imgNew[id] = null;
		}
	}
}
