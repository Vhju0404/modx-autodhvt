using System;
using System.Diagnostics;

public sealed class GameRuntime
{
    private const int NormalTickMilliseconds = 33;
    private const int HiddenTickMilliseconds = 50;

    private readonly Win32Host host;
    private readonly GameApplication application;

    public GameRuntime(Win32Host host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        application = new GameApplication();

        host.OnPointerPressed = application.PointerPressed;
        host.OnPointerReleased = application.PointerReleased;
        host.OnPointerDragged = application.PointerDragged;
        host.OnPointerMoved = application.PointerMoved;
        host.OnScroll = application.Scroll;
        host.OnKeyDown = application.KeyDown;
        host.OnKeyUp = application.KeyUp;
        host.OnTextInput = application.TextInput;
        host.OnTextEditing = application.TextEditing;
        host.OnQuit = application.Quit;
    }

    public int Run(int maxFrames, string screenshotPath, int windowWidth, int windowHeight, string frameMetricsPath = null, string memoryMetricsPath = null)
    {
        using MemoryMetrics memoryMetrics = memoryMetricsPath == null ? null : new MemoryMetrics(memoryMetricsPath);
        if (!host.Initialize(windowWidth, windowHeight))
            return 1;

        CrashDiagnostics.Mark("Win32 initialized");
        application.Init(host.Frame);
        CrashDiagnostics.Mark("game initialized");

        if (Win32Host.FontTest)
        {
            host.RenderFontTest();
            host.Complete(screenshotPath);
            return 0;
        }

        FrameMetrics metrics = frameMetricsPath == null ? null : new FrameMetrics(frameMetricsPath);
        Session_ME.Diagnostics = metrics;
        Session_ME2.Diagnostics = metrics;
        Stopwatch clock = Stopwatch.StartNew();
        long nextTick = 0;
        long lastRenderAt = 0;
        long lastFastNetAt = 0;
        int tick = 0;
		int lastPresentedTick = -4;
		bool previousStaticDataGate = false;

        try
        {
            while (!host.QuitRequested && application.IsRunning)
            {
                host.PumpEvents();
                PresentationState.ResumeDownloads();
                if (host.QuitRequested || !application.IsRunning)
                    break;

                bool active = PresentationState.Active;
                double spd = System.Math.Clamp(ModKit.ModConfig.GameSpeed, 1.0, 4.0);
                int normalTickMs = System.Math.Max(6, (int)System.Math.Round(NormalTickMilliseconds / spd));
                int hiddenTickMs = System.Math.Max(14, (int)System.Math.Round(ModKit.ModConfig.EcoHiddenTickMs / System.Math.Min(spd, 2.5)));
                int currentTickMs = active ? normalTickMs : hiddenTickMs;

                long now = clock.ElapsedMilliseconds;
                if (now < nextTick)
                {
                    bool fastNet = !Win32Host.Empty && GameCanvas.currentScreen == GameScr.instance && Session_ME.gI().isConnected();
                    int netPollMs = active ? 8 : 10;
                    if (fastNet && (Session_ME.HasIncoming || now - lastFastNetAt >= netPollMs))
                    {
                        lastFastNetAt = now;
                        Session_ME.update();
                        ModKit.ModHost.TickFast(tick);
                    }
                    int waitMs = (int)(nextTick - now);
                    if (fastNet)
                    {
                        int capMs = active ? 6 : 10;
                        if (waitMs > capMs) waitMs = capMs;
                    }
                    else if (!active && waitMs < 14) waitMs = 14;
                    host.WaitForEventOrTick(waitMs);
                    continue;
                }

                if (nextTick == 0 || now - nextTick > 100)
                    nextTick = now;

                int steps = 0;
                int maxSteps = active
                    ? System.Math.Clamp((int)System.Math.Ceiling(spd) + 1, 2, 5)
                    : System.Math.Clamp((int)System.Math.Ceiling(System.Math.Min(spd, 2.5)), 1, 3);
                long updateStart = metrics == null ? 0 : Stopwatch.GetTimestamp();
                while (nextTick <= now && steps < maxSteps && !host.QuitRequested && application.IsRunning)
                {
                    tick++;
					if (tick % 600 == 0) CrashDiagnostics.Mark("tick=" + tick);
                    host.DispatchDebugInput(tick);
                    host.DispatchPointerState();
                    if (!Win32Host.Empty)
                        application.Tick(tick, metrics);
                    ModKit.ModHost.Tick(tick);
                    nextTick += currentTickMs;
                    steps++;
                }
				if (active)
					host.AudioEngine?.Update();

				bool staticDataGate = GameCanvas.currentScreen == GameCanvas.serverScreen &&
					!ServerListScreen.loadScreen && !ServerListScreen.isGetData &&
					GameCanvas.currentDialog == null && !InfoDlg.isShow &&
					!GameCanvas.menu.showMenu && GameCanvas.panel?.isShow != true &&
					ChatPopup.currChatPopup == null && ChatPopup.serverChatPopUp == null &&
					!GameCanvas.isWait();
				int targetFps = System.Math.Clamp(ModKit.ModConfig.TargetFps, 10, 60);
				bool fpsDue = targetFps >= 60;
				if (!fpsDue)
				{
					int renderGapMs = System.Math.Max(16, 1000 / targetFps);
					fpsDue = (now - lastRenderAt >= renderGapMs) || host.HasPendingVisualEvent;
				}
				bool drawFrame = PresentationState.Active && fpsDue && (!staticDataGate || !previousStaticDataGate ||
					host.HasPendingVisualEvent || tick - lastPresentedTick >= 4);
				if (drawFrame) lastRenderAt = now;
				previousStaticDataGate = staticDataGate;
				long renderStart = metrics == null ? 0 : Stopwatch.GetTimestamp();
				if (drawFrame && !Win32Host.Empty)
				{
					TField.BeginInputFrame();
					if (host.BeginRender())
					{
						try { application.Render(host.Frame); }
						finally { host.EndRender(); }
					}
				}
				long presentStart = metrics == null ? 0 : Stopwatch.GetTimestamp();
				if (drawFrame)
				{
					host.PresentFrame();
					host.ClearVisualEvent();
					lastPresentedTick = tick;
				}
				memoryMetrics?.Sample(host, tick, drawFrame);
				if (metrics != null)
					metrics.Add(tick, steps, clock.Elapsed.TotalMilliseconds,
						renderStart - updateStart,
						presentStart - renderStart, Stopwatch.GetTimestamp() - presentStart);

                if (maxFrames > 0 && tick >= maxFrames)
                    break;
            }

            return 0;
        }
        finally
        {
            try { host.Complete(screenshotPath); }
            finally
            {
                Session_ME.Diagnostics = null;
                Session_ME2.Diagnostics = null;
                if (metrics != null) metrics.Save();
            }
        }
    }
}
