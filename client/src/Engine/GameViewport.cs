public static class GameViewport
{
    public static int Width { get; private set; }
    public static int Height { get; private set; }

    public static void Configure(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public static int LogicalWidth => Width / mGraphics.zoomLevel + Width % mGraphics.zoomLevel;
    public static int LogicalHeight => Height / mGraphics.zoomLevel + Height % mGraphics.zoomLevel;
}
