using System.Threading;

internal static class PresentationState
{
    private static int hidden, generation;
    internal static bool Active => Volatile.Read(ref hidden) == 0;
    internal static int Generation => Volatile.Read(ref generation);
    internal static volatile bool ResourcesNeedRefresh;
    internal static volatile bool ResourceBatchIncomplete;
    internal static volatile bool ImageSourcesNeedRefresh, ClanImagesNeedRefresh;
    private static bool resumePending;
    internal static int DeferredBackground = -1;
    internal static bool DeferredTiles, DeferredGameplayAssets;
    internal static void CheckGeneration(int token)
    {
        if (token >= 0 && (!Active || token != Generation)) throw new System.OperationCanceledException();
    }
    internal static bool IsVisualReply(sbyte command) => command is -66 or -67 or -32 or 66;
    internal static void ResourcesSkipped() { ResourcesNeedRefresh = true; ResourceBatchIncomplete = true; }
    internal static bool ShouldDiscardReply(Message message)
    {
        if (message == null) return false;
        if (message.command is -66 or -67) return false;
        if (IsVisualReply(message.command)) return true;
        if (message.command == 11) { MessagePayloadReader.StripHiddenMob(message); return false; }
        if (message.command == -85) { MessagePayloadReader.StripHiddenCaptcha(message); return false; }
        if (message.command != -74) return false;
        var bytes = message.reader().RemainingBytes;
        if (bytes.Length < 3 || bytes[0] != 2) return false;
        int nameLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes[1..]);
        if (nameLength > bytes.Length - 7) return false;
        string name = System.Text.Encoding.UTF8.GetString(bytes.Slice(3, nameLength));
        if (!MessagePayloadReader.IsPresentationResource(name, bytes[(7 + nameLength)..])) return false;
        ResourcesSkipped(); return true;
    }
    internal static bool BlockRequest(sbyte command)
    {
        if (Active) return false;
        if (command == -74) ResourcesNeedRefresh = true;
        if (command == -111) ImageSourcesNeedRefresh = true;
        if (command is -62 or -63) ClanImagesNeedRefresh = true;
        return IsVisualReply(command) || command is 11 or -62 or -63 or -74 or -111;
    }
    internal static bool BlockRequest(Message message) =>
        (message.command == 11 && message.LogicTemplateRequest) ||
        (message.command == -111 && message.IsDummyAck) ? false : BlockRequest(message.command);
    internal static void SetVisible(bool visible)
    {
        if (Interlocked.Exchange(ref hidden, visible ? 0 : 1) == (visible ? 0 : 1)) return;
        Interlocked.Increment(ref generation);
		if (visible) HiddenMemoryCleanup.Cancel();
        resumePending = visible;
        if (!visible)
        {
			Session_ME.DropVisualReplies(); Session_ME2.DropVisualReplies();
			Session_ME.OutgoingSender.DropVisualRequests(); Session_ME2.OutgoingSender.DropVisualRequests();
            Image.SuspendPresentation();
            BackgroundImages.Clear();
            SmallImage.SuspendPresentation();
            ImgByName.SuspendPresentation();
            Effect.SuspendPresentation();
            Mob.SuspendPresentation();
            ServerEffect.SuspendPresentation();
            EffectManager.SuspendPresentation();

            Assets.src.g.Mabu.ReleaseSharedVisuals();
            BackgroudEffect.SuspendPresentation();
            TtfFont.SuspendPresentation();
            WaveAudioEngine.Current?.SuspendPresentation();
            TileMap.freeTilemap();
        }
    }
    internal static void ResumeDownloads()
    {
        if (!Active) return;
        if (resumePending)
        {
            resumePending = false;
            DeferredTiles = false;
            if (GameCanvas.currentScreen == GameScr.instance)
            {
                TileMap.loadMainTile();
                TileMap.loadTileImage();
                GameScr.loadBg();
                Panel.loadHintImage();
                if (GameScr.vMob != null)
                {
                    for (int i = 0; i < GameScr.vMob.size(); i++)
                        if (GameScr.vMob.elementAt(i) is Mob mob)
                            Mob.EnsureTemplateData(mob.templateId);
                }
            }
            else if (GameCanvas.currentScreen == GameCanvas.serverScreen || GameCanvas.currentScreen is ServerListScreen || GameCanvas.currentScreen is ServerScr)
            {
                if (LoginScr.imgTitle == null) mResources.loadLanguague(mResources.language);
                GameScr.loadSharedScreenAssets();
                GameScr.ensureDownloadProgressAssets();
                TileMap.lastBgID = -1;
                GameCanvas.loadBG(0);
            }
            else if (GameCanvas.currentScreen == GameCanvas.loginScr || GameCanvas.currentScreen is LoginScr)
            {
                if (LoginScr.imgTitle == null) mResources.loadLanguague(mResources.language);
                GameScr.loadSharedScreenAssets();
                TileMap.lastBgID = -1;
                GameCanvas.loadBG(0);
            }
            else if (GameCanvas.currentScreen is Assets.src.g.RegisterScreen)
            {
                if (Assets.src.g.RegisterScreen.imgTitle == null) Assets.src.g.RegisterScreen.imgTitle = GameCanvas.loadImage("/mainImage/logo1.png");
                GameScr.loadSharedScreenAssets();
                TileMap.lastBgID = -1;
                GameCanvas.loadBG(0);
            }
            else if (GameCanvas.currentScreen == CreateCharScr.instance || GameCanvas.currentScreen is CreateCharScr)
            {
                GameScr.loadSharedScreenAssets();
                CreateCharScr.PrepareAssets();
                CreateCharScr.instance?.doChangeMap();
            }
            else if (GameCanvas.currentScreen == SelectCharScr.instance || GameCanvas.currentScreen is SelectCharScr)
            {
                GameScr.loadSharedScreenAssets();
                SelectCharScr.instance?.PrepareMycharAssets();
                SelectCharScr.instance?.doChangeMap();
            }
            else if (GameCanvas.currentScreen == GameCanvas.chooseCharScr || GameCanvas.currentScreen is ChooseCharScr)
            {
                GameScr.loadSharedScreenAssets();
                ChooseCharScr.PrepareAssets();
            }
            DeferredGameplayAssets = false;
            BackgroudEffect.ResumePresentation();
        }
        if (Active && DeferredBackground >= 0)
        {
            int background = DeferredBackground; DeferredBackground = -1;
            TileMap.lastBgID = -1; GameCanvas.loadBG(background);
        }
        if (!Active || !Session_ME.gI().isConnected()) return;
        if (ImageSourcesNeedRefresh) { ImageSourcesNeedRefresh = false; Assets.src.g.ImageSource.checkRMS(); }
        if (ClanImagesNeedRefresh) { ClanImagesNeedRefresh = false; ClanImage.RefreshPending(); }
        if (ResourcesNeedRefresh) { ResourcesNeedRefresh = false; Service.gI().getResource(0, null); }
    }
}
