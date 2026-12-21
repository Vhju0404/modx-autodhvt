using System;
using System.IO;
using System.Threading;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--selftest")
                    return ModKit.ModSelfTest.Run();
            }
        }
		CrashDiagnostics.Start(ExtractLogTag(args));
		try
		{
			int result = Run(args);
			CrashDiagnostics.Complete();
			return result;
		}
		catch (Exception ex)
		{
			CrashDiagnostics.Failure(ex);
			try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash-pid" + Environment.ProcessId + ".log"), DateTime.Now + Environment.NewLine + ex); }
			catch { }
			return 1;
		}
	}

    private static string ExtractLogTag(string[] args)
    {
        if (args == null) return null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--account-id" || args[i] == "--user")
                return args[i + 1];
        }
        return null;
    }

	private static int Run(string[] args)
	{
        int frames = 0;
        string shot = null;
        string frameMetricsPath = null;
		string memoryMetricsPath = null;
		bool useWindowSurfacePresenter = true;
		if (Thread.CurrentThread.Name == null) Thread.CurrentThread.Name = "Main";
		global::GameApplication.mainThreadName = Thread.CurrentThread.Name;
		GameSettings settings = SettingsStore.Load();
		int winW = settings.Width;
		int winH = settings.Height;
		int? requestedZoom = settings.Zoom == 0 ? (int?)null : settings.Zoom;
        Win32Host host = new Win32Host();

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--frames" && i + 1 < args.Length) frames = int.Parse(args[++i]);
            else if (a == "--shot" && i + 1 < args.Length) shot = args[++i];
            else if (a == "--frame-metrics" && i + 1 < args.Length) frameMetricsPath = args[++i];
			else if (a == "--memory-metrics" && i + 1 < args.Length) memoryMetricsPath = args[++i];
            else if (a == "--zoom" && i + 1 < args.Length) requestedZoom = int.Parse(args[++i]);
            else if (a == "--size" && i + 1 < args.Length)
            {
                string[] p = args[++i].Split('x');
                winW = int.Parse(p[0]); winH = int.Parse(p[1]);
            }
            else if (a == "--click" && i + 1 < args.Length)
            {
                string[] p = args[++i].Split(',');
                host.AddClick(int.Parse(p[0]), int.Parse(p[1]),
                    p.Length > 2 ? int.Parse(p[2]) : 100);
            }
            else if (a == "--key" && i + 1 < args.Length)
            {
                string[] p = args[++i].Split(',');
                host.AddKey(int.Parse(p[0]), p.Length > 1 ? int.Parse(p[1]) : 100);
            }
            else if (a == "--fonttest")
            {
                Win32Host.FontTest = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                    Win32Host.FontTestOut = args[++i];
            }
		else if (a == "--empty") Win32Host.Empty = true;
			else if (a == "--software-presenter") useWindowSurfacePresenter = false;
        }

		host.UseWindowSurfacePresenter = useWindowSurfacePresenter;
		ModKit.ModHost.Initialize(args, host);
		if (ModKit.ModConfig.WindowWidth > 0 && ModKit.ModConfig.WindowHeight > 0)
		{
			winW = ModKit.ModConfig.WindowWidth;
			winH = ModKit.ModConfig.WindowHeight;
		}
        int zoom = requestedZoom ?? ((long)winW * winH < 480000 ? 1 : 2);
        if (zoom < 1) zoom = 1;
        if (zoom > 4) zoom = 4;
        AssetCatalog.Zoom = zoom;
		mGraphics.zoomLevel = zoom;
		GameRuntime runtime = new GameRuntime(host);
		try { return runtime.Run(frames, shot, winW, winH, frameMetricsPath, memoryMetricsPath); }
		finally { ModKit.ModHost.Shutdown(); }
    }
}
