using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

internal static class BackgroundImages
{
    private sealed class Entry
    {
        internal short Id;
        internal int Layers, Tile;
        internal long Seen, Wanted, RequestAt;
        internal bool HeaderRead, Refresh;
        internal string Rms, Key;
        internal Image Source;
    }

    private static readonly object gate = new();
    private static readonly Dictionary<short, Entry> entries = new();
    private static readonly List<short> departed = new();
    private static long frame;
    private static int zoom;

    internal static void BeginFrame()
    {
        lock (gate)
        {
            if (zoom != mGraphics.zoomLevel) { ClearLocked(); zoom = mGraphics.zoomLevel; }
            frame++;
        }
    }

    private static Entry Get(short id)
    {
        if (!entries.TryGetValue(id, out Entry entry))
        {
            entry = new Entry { Id = id, Key = id.ToString(), Rms = zoom + "bgItem" + id };
            entries.Add(id, entry);
        }
        entry.Seen = frame;
        if (!entry.HeaderRead)
        {
            entry.Source = Image.createImage(GameApplication.res + "/x" + zoom + "/mapBackGround/" + id);
            bool package = !BgItem.IsMissing(entry.Source);
            if (!package) entry.Source = Image.FromRms(entry.Rms);
            entry.Refresh = !package && Rms.TryReadInfo(entry.Rms, out long length, out _) &&
                BgItem.newSmallVersion != null && (uint)id < (uint)BgItem.newSmallVersion.Length &&
                length % 127 != BgItem.newSmallVersion[id];
            entry.HeaderRead = true;
        }
        return entry;
    }

    private static bool Request(Entry entry)
    {
        if ((!BgItem.IsMissing(entry.Source) && !entry.Refresh) || Environment.TickCount64 - entry.RequestAt < 5000) return false;
        entry.RequestAt = Environment.TickCount64;
        return true;
    }

    internal static bool TryGetSize(short id, out int width, out int height)
    {
        if (!PresentationState.Active) { width = height = 0; return false; }
        bool request;
        lock (gate)
        {
            Entry entry = Get(id);
            width = BgItem.IsMissing(entry.Source) ? 0 : entry.Source.getWidth();
            height = BgItem.IsMissing(entry.Source) ? 0 : entry.Source.getHeight();
            request = Request(entry);
        }
        if (request) Service.gI().getBgTemplate(id);
        return width > 0 && height > 0;
    }

    internal static Image GetVisible(short id, int layer, int tile)
    {
        if (!PresentationState.Active) return null;
        lock (gate)
        {
            Entry entry = Get(id);
            if (entry.Wanted != frame) entry.Layers = 0;
            entry.Wanted = frame;
            entry.Layers |= 1 << layer;
            if (BgItem.IsMissing(entry.Source)) return null;
            if (entry.Tile != tile)
            {
                for (int tintedLayer = 1; tintedLayer <= 3; tintedLayer++) BgItem.imgNew.Remove(entry.Key + "blend" + tintedLayer);
                entry.Tile = tile;
            }
            string key = layer == 0 ? entry.Key : entry.Key + "blend" + layer;
            Image image = BgItem.imgNew.Get(key);
            if (image == null)
            {
                image = layer == 0 ? entry.Source : BgItemMn.Blend(entry.Source, tile, layer);
                BgItem.imgNew.Set(key, image);
            }
            return image;
        }
    }

    internal static void EndFrame()
    {
        lock (gate)
        {
            departed.Clear();
            foreach (Entry entry in entries.Values)
            {
                int wanted = entry.Wanted == frame ? entry.Layers : 0;
                for (int layer = 0; layer <= 3; layer++)
                    if ((wanted & (1 << layer)) == 0)
                        BgItem.imgNew.Remove(layer == 0 ? entry.Key : entry.Key + "blend" + layer);
                if (entry.Seen != frame) departed.Add(entry.Id);
            }
            foreach (short id in departed) entries.Remove(id);
            departed.Clear();
        }
    }

    internal static bool AcceptServerImage(short id, sbyte[] bytes)
    {
        if (!PresentationState.Active) return false;
        if (bytes == null || !PngCodec.ValidateEncoded(MemoryMarshal.AsBytes(bytes.AsSpan()), out int width, out int height) ||
            (width == 1 && height == 1)) return false;
        Image source;
        if (Image.Streaming) source = Image.Persist(mGraphics.zoomLevel + "bgItem" + id, bytes);
        else
        {
            Rms.SaveResource(mGraphics.zoomLevel + "bgItem" + id, bytes);
            source = null;
        }
        if (Image.Streaming && source == null) return false;
        lock (gate)
        {
            if (entries.TryGetValue(id, out Entry entry))
            {
                entry.Source = source; entry.HeaderRead = source != null; entry.Refresh = false;
            }
            string key = id.ToString();
            BgItem.imgNew.Remove(key);
            for (int layer = 1; layer <= 3; layer++) BgItem.imgNew.Remove(key + "blend" + layer);
        }
        return true;
    }

    internal static void Clear() { lock (gate) ClearLocked(); }
    private static void ClearLocked() { entries.Clear(); BgItem.imgNew.Clear(); }
}
