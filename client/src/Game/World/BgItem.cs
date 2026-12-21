public class BgItem
{
    public int id, trans;
    public short idImage;
    public int x, y, dx, dy;
    public sbyte layer;
    public int transX, transY;
    public static readonly BgImageCache imgNew = new();
    public static sbyte[] newSmallVersion;

    private static readonly int[] idNotBlend =
    {
        79, 80, 81, 82, 83, 84, 85, 86, 87, 88, 89, 90, 91, 92, 95, 144,
        99, 100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 111, 112,
        113, 114, 115, 117, 118, 119, 120, 121, 122, 123, 124, 125, 126, 127,
        132, 133, 134, 139, 140, 141, 142, 143, 144, 145, 146, 147, 171, 121,
        122, 229, 218
    };
    private static readonly int[] miniBackgrounds =
    { 79, 80, 81, 85, 86, 90, 91, 92, 99, 100, 101, 102, 103, 104, 105, 106, 107, 108 };

    public static bool IsMissing(Image image) => image == null || !image.HasUsablePixels;

    public bool isNotBlend() => mGraphics.zoomLevel == 1 || TileMap.isInAirMap() ||
        System.Array.IndexOf(idNotBlend, (int)idImage) >= 0;

    public bool isMiniBg() => System.Array.IndexOf(miniBackgrounds, (int)idImage) >= 0;

    public void paint(mGraphics g)
    {
        if (Char.isLoadingMap || idImage == 96 || idImage == -1 ||
            (idImage == 279 && GameScr.gI().MabuBackgroundTickForPaint >= 110)) return;

        int cmx = GameScr.cmx, cmy = GameScr.cmy;
        if (layer == 4) transX = -cmx / 2 + 100;
        if ((idImage == 28 || idImage is >= 67 and <= 70) && layer == 3) transX = -cmx / 3 + 200;
        if (isMiniBg() && layer < 4) { transX = -(cmx >> 4) + 50; transY = (cmy >> 5) - 15; }
        int left = x + dx + transX, top = y + dy + transY;
        if (!BackgroundImages.TryGetSize(idImage, out int width, out int height)) return;
        bool direct = g.IsRegionVisible(width, height, trans, left, top, 0);
        bool mirrored = TileMap.isDoubleMap() && idImage > 137 &&
            idImage != 156 && idImage != 159 && idImage != 157 && idImage != 165 &&
            idImage != 167 && idImage != 168 && idImage != 169 && idImage != 170 && idImage != 238 &&
            (idImage < 241 || idImage >= 266) &&
            g.IsRegionVisible(width, height, 2, TileMap.pxw - left, top, StaticObj.TOP_RIGHT);
        if (!direct && !mirrored) return;
        int blendLayer = !isNotBlend() && (layer == 1 || layer == 3) ? layer : 0;
        Image image = BackgroundImages.GetVisible(idImage, blendLayer, TileMap.tileID);
        if (IsMissing(image)) return;
        if (direct)
        {
            g.drawRegion(image, 0, 0, width, height, trans, left, top, 0);
            if (idImage == 11 && TileMap.mapID != 122)
            {
                g.setClip(left, top + 24, 48, 14);
                for (int i = 0; i < 2; i++)
                    g.drawRegion(TileMap.imgWaterflow, 0, (GameCanvas.gameTick % 8 >> 2) * 24,
                        24, 24, 0, left + i * 24, top + 24, 0);
                g.setClip(GameScr.cmx, GameScr.cmy, GameScr.gW, GameScr.gH);
            }
        }
        if (mirrored) g.drawRegion(image, 0, 0, width, height, 2, TileMap.pxw - left, top, StaticObj.TOP_RIGHT);
    }
}
