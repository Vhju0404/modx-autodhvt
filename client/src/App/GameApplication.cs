using System;
using System.Diagnostics;
using System.Threading;

public class GameApplication
{
	public bool IsRunning { get; private set; } = true;
	public static GameApplication main;
	public static mGraphics g;
	public static GameCanvas CurrentCanvas { get; private set; }
	public static string res="res",mainThreadName,IMEI;
	public static bool started,isIpod,isIphone4,isPC,isWindowsPhone,isIPhone,IphoneVersionApp,isResume,isMiniApp=true,isQuitApp;
	public static int versionIp,numberQuit=1,waitTick,f,a=1;
	public static bool isCompactDevice=true;
	private int count;
	private readonly ResourceMaintenance resources = new ResourceMaintenance();

	public void Init(CpuFrame frame)
	{
		IsRunning = true;
		AssetCatalog.Init();
		Image.EnableStreaming(nativePixels: true);
		main=this;
		if(Thread.CurrentThread.Name==null)Thread.CurrentThread.Name="Main";
		mainThreadName=Thread.CurrentThread.Name;
		isPC=true; started=true;
		GameCanvas.isPlaySound = SettingsStore.Load().Volume > 0;
		GameViewport.Configure(frame.W, frame.H);
		g=new mGraphics(); g.SetTarget(frame);
		Session_ME.gI().setHandler(Controller.gI());
		Session_ME2.gI().setHandler(Controller.gI());
		Session_ME2.isMainSession=false;
		CurrentCanvas=new GameCanvas();
		CurrentCanvas.start();
		SplashScr.loadImg();
		SplashScr.loadSplashScr();
		GameCanvas.currentScreen=new SplashScr();
		InfoMe.gI().loadCharId(); Key.mapKeyPC();
	}
	public void Tick(int tick, FrameMetrics metrics)
	{
		long start = metrics == null ? 0 : Stopwatch.GetTimestamp();
		count++;
		ipKeyboard.update();
		if(CurrentCanvas!=null)CurrentCanvas.update();
		long afterCanvas = metrics == null ? 0 : Stopwatch.GetTimestamp();
		SMS.update(); Net.update();
		long afterHttp = metrics == null ? 0 : Stopwatch.GetTimestamp();
		Session_ME.update();
		long afterMainSession = metrics == null ? 0 : Stopwatch.GetTimestamp();
		Session_ME2.update();
		MobCapcha.UpdateChallenge(GameScr.instance);
		if (PresentationState.Active && GameScr.instance != null && GameCanvas.currentScreen == GameScr.instance) GameScr.instance.AdvanceSceneFrames();
		if (PresentationState.Active && CurrentCanvas != null) GameCanvas.AdvanceLoadingFrame();
		resources.Tick(Environment.TickCount64);
		HiddenMemoryCleanup.Tick();
		if (metrics != null) metrics.AddTick(tick, afterCanvas - start,
			afterHttp - afterCanvas, afterMainSession - afterHttp,
			Stopwatch.GetTimestamp() - afterMainSession);
		f++;if(f>8)f=0;
	}
	public void Render(CpuFrame frame)
	{
		if (!PresentationState.Active) return;
		g.SetTarget(frame);
		BackgroundImages.BeginFrame();
		Image.BeginFrame((long)frame.W * frame.H * 4);
		TtfFont.BeginFrame();
		try { if(CurrentCanvas!=null)CurrentCanvas.paint(g); }
		finally { BackgroundImages.EndFrame(); Image.EndFrame(); TtfFont.EndFrame(); g.reset(); }
	}
	public void PointerPressed(int x,int y){if(CurrentCanvas!=null)CurrentCanvas.pointerPressed(x/mGraphics.zoomLevel,y/mGraphics.zoomLevel+mGraphics.addYWhenOpenKeyBoard);}
	public void PointerReleased(int x,int y){if(CurrentCanvas!=null)CurrentCanvas.pointerReleased(x/mGraphics.zoomLevel,y/mGraphics.zoomLevel+mGraphics.addYWhenOpenKeyBoard);}
	public void PointerDragged(int x,int y){if(CurrentCanvas!=null)CurrentCanvas.pointerDragged(x/mGraphics.zoomLevel,y/mGraphics.zoomLevel+mGraphics.addYWhenOpenKeyBoard);}
	public void PointerMoved(int x,int y){if(CurrentCanvas!=null)CurrentCanvas.pointerMouse(x/mGraphics.zoomLevel,y/mGraphics.zoomLevel);}
	public void Scroll(int amount){if(CurrentCanvas!=null)CurrentCanvas.scrollMouse(amount);}
	public void KeyDown(int key){int mapped=MyKeyMap.map(key);if(mapped!=0&&CurrentCanvas!=null)CurrentCanvas.keyPressedz(mapped);}
	public void KeyUp(int key){int mapped=MyKeyMap.map(key);if(mapped!=0&&CurrentCanvas!=null)CurrentCanvas.keyReleasedz(mapped);}
	public void TextInput(string value){TField.ActiveTextField?.InsertCommittedText(value);}
	public void TextEditing(string value){TField.ActiveTextField?.SetCompositionText(value);}
	public void Quit(){if(!IsRunning)return;IsRunning=false;HiddenMemoryCleanup.Cancel();GameCanvas.bRun=false;Net.Cancel();Session_ME.gI().close();Session_ME2.gI().close();MobCapcha.ReleaseChallengeImage();PresentationState.SetVisible(false);}
	public static void closeKeyBoard(){if(TouchScreenKeyboard.visible&&TField.kb!=null){TField.kb.active=false;TField.kb=null;}}
	public static void exit(){if(main!=null)main.Quit();else GameCanvas.bRun=false;}
	public static void OpenUrl(string url){Cout.LogWarning("PLATFORM REQUEST: " + url);mSystem.openURL(url);}
}
