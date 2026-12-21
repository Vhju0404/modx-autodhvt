using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public sealed class Win32Host
{
    public static bool FontTest;
    public static bool Empty;
    public static string FontTestOut;

    public CpuFrame Frame;
	public WaveAudioEngine AudioEngine { get; private set; }

    public Action<int, int> OnPointerPressed;
    public Action<int, int> OnPointerReleased;
	public Action<int, int> OnPointerDragged;
	public Action<int, int> OnPointerMoved;
	public Action<int> OnScroll;
    public Action<int> OnKeyDown;
	public Action<int> OnKeyUp;
	public Action<string> OnTextInput;
	public Action<string> OnTextEditing;
    public Action OnQuit;

	private IntPtr window;
	private bool directSurface, surfaceLocked;
	private Win32DibPresenter dibPresenter;
	public bool Rgb24Presentation => dibPresenter != null;
	internal long Rgb24PresentationBytes => dibPresenter?.Bytes ?? 0;
	public bool DirectSurfaceRendering => directSurface;
	internal (long SurfaceBytes, long TexturePayloadBytes, bool Renderer) GetMemorySnapshot()
	{
		return (dibPresenter?.Bytes ?? 0, 0, false);
	}
    public bool UseWindowSurfacePresenter = true;
    public bool StartHidden;
    public string InitialTitle = "NroClient250";
    private bool quit;
	private bool textInputRectSet;
	private int textInputX, textInputY, textInputW, textInputH;
	private int clientW, clientH;
	private bool mouseDown;
	private int mouseX, mouseY;
	private bool pointerMoved = true;
	private bool pendingVisualEvent;
	public bool HasPendingVisualEvent => pendingVisualEvent;
	public void ClearVisualEvent() => pendingVisualEvent = false;
    private readonly List<int[]> clicks = new List<int[]>();
    private readonly List<int[]> keys = new List<int[]>();

    public void AddClick(int x, int y, int tick) { clicks.Add(new int[] { x, y, tick }); }
    public void AddKey(int key, int tick) { keys.Add(new int[] { key, tick }); }

    public bool QuitRequested { get { return quit; } }

    private static WndProcDelegate wndProcStatic;
    private static Win32Host activeHost;
    private const string WindowClassName = "NroClient250_HostClass";
    private const uint WindowStyle = 0x00CF0000;

    public bool Initialize(int winW, int winH)
    {
        PresentationState.SetVisible(true);
        if (!OperatingSystem.IsWindows())
            return StartupFailure("Win32 platform required.");

        timeBeginPeriod(1);

        activeHost = this;
        wndProcStatic = StaticWndProc;

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            style = 0x0023,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProcStatic),
            cbClsExtra = 0,
            cbWndExtra = 0,
            hInstance = GetModuleHandleW(IntPtr.Zero),
            hIcon = LoadIconW(IntPtr.Zero, (IntPtr)32512),
            hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)32512),
            hbrBackground = IntPtr.Zero,
            lpszMenuName = null,
            lpszClassName = WindowClassName,
            hIconSm = IntPtr.Zero
        };

        RegisterClassExW(ref wc);

        clientW = winW;
        clientH = winH;
        RECT rect = new RECT { left = 0, top = 0, right = winW, bottom = winH };
        AdjustWindowRectEx(ref rect, WindowStyle, false, 0);

        int totalW = rect.right - rect.left;
        int totalH = rect.bottom - rect.top;
        int screenW = GetSystemMetrics(0);
        int screenH = GetSystemMetrics(1);
        int posX = System.Math.Max(0, (screenW - totalW) / 2);
        int posY = System.Math.Max(0, (screenH - totalH) / 2);

        window = CreateWindowExW(0, WindowClassName, string.IsNullOrWhiteSpace(InitialTitle) ? "NroClient250" : InitialTitle, WindowStyle,
            posX, posY, totalW, totalH, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(IntPtr.Zero), IntPtr.Zero);

        if (window == IntPtr.Zero)
            return StartupFailure("CreateWindowExW failed: " + Marshal.GetLastWin32Error());

        if (StartHidden)
        {
            ShowWindow(window, 0);
            PresentationState.SetVisible(false);
        }
        else
        {
            ShowWindow(window, 1);
            ShowWindow(window, 5);
            UpdateWindow(window);
        }

        int renderW = System.Math.Max(winW, 320);
        int renderH = System.Math.Max(winH, 200);
        dibPresenter = Win32DibPresenter.TryCreate(window, renderW, renderH);
        if (dibPresenter != null)
        {
            directSurface = true;
        }

        Frame = new CpuFrame(renderW, renderH, allocatePixels: false);
        if (!directSurface) Frame.AllocatePresenterStorage();
		if (BeginRender()) { try { Frame.Clear(0); } finally { EndRender(); } }

		AudioEngine = new WaveAudioEngine();
		if (!AudioEngine.Initialize(SettingsStore.Load().Volume, openDevice: false))
		{
			AudioEngine.Dispose();
			AudioEngine = null;
		}

        return true;
    }

	private bool StartupFailure(string message)
	{
		try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), DateTime.Now + Environment.NewLine + message); }
		catch { }
		dibPresenter?.Dispose(); dibPresenter = null;
		if (window != IntPtr.Zero) { DestroyWindow(window); window = IntPtr.Zero; }
		return false;
	}

    public void DispatchDebugInput(int tick)
    {
        if (!PresentationState.Active) return;
        foreach (int[] c in clicks)
        {
            if (c[2] == tick && OnPointerPressed != null) OnPointerPressed(c[0], c[1]);
            if (c[2] + 5 == tick && OnPointerReleased != null) OnPointerReleased(c[0], c[1]);
        }
        foreach (int[] k in keys)
        {
            if (k[1] == tick && OnKeyDown != null) OnKeyDown(k[0]);
			if (k[1] + 5 == tick && OnKeyUp != null) OnKeyUp(k[0]);
        }
    }

    public void DispatchPointerState()
    {
		if (!PresentationState.Active) return;
		if (!pointerMoved) return;
		pointerMoved = false;
		if (OnPointerMoved != null) OnPointerMoved(mouseX, mouseY);
		if (mouseDown && OnPointerDragged != null) OnPointerDragged(mouseX, mouseY);
    }

    public void PumpEvents()
    {
		SyncTextInput();
        while (PeekMessageW(out MSG msg, IntPtr.Zero, 0, 0, 1))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
	}

	internal void WaitForEventOrTick(int milliseconds)
	{
		if (milliseconds <= 0) return;
        MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, (uint)milliseconds, 0x04FF, 0);
        PumpEvents();
	}

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var host = activeHost;
        if (host != null && host.window == hWnd)
        {
            return host.WndProc(hWnd, msg, wParam, lParam);
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        pendingVisualEvent = true;
        switch (msg)
        {
            case 0x0010:
                quit = true;
                OnQuit?.Invoke();
                DestroyWindow(hWnd);
                return IntPtr.Zero;

            case 0x0002:
                quit = true;
                PostQuitMessage(0);
                return IntPtr.Zero;

            case 0x000F:
                BeginPaint(hWnd, out PAINTSTRUCT ps);
                EndPaint(hWnd, ref ps);
                return IntPtr.Zero;

            case 0x0014:
                return (IntPtr)1;

            case 0x0005:
                int sizeType = (int)wParam.ToInt64();
                if (sizeType == 1)
                {
                    SetVisible(false);
                }
                else if (sizeType == 0 || sizeType == 2)
                {
                    int newClientW = (int)(lParam.ToInt64() & 0xFFFF);
                    int newClientH = (int)((lParam.ToInt64() >> 16) & 0xFFFF);
                    if (newClientW > 0 && newClientH > 0)
                    {
                        clientW = newClientW;
                        clientH = newClientH;
                    }
                    SetVisible(true);
                }
                return IntPtr.Zero;

            case 0x0201:
                MapClientToFrame((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF), out mouseX, out mouseY);
                mouseDown = true; pointerMoved = true;
                SetCapture(hWnd);
                OnPointerPressed?.Invoke(mouseX, mouseY);
                return IntPtr.Zero;

            case 0x0202:
                MapClientToFrame((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF), out mouseX, out mouseY);
                mouseDown = false; pointerMoved = true;
                ReleaseCapture();
                OnPointerReleased?.Invoke(mouseX, mouseY);
                return IntPtr.Zero;

            case 0x0200:
                MapClientToFrame((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF), out int nx, out int ny);
                if (nx != mouseX || ny != mouseY)
                {
                    mouseX = nx; mouseY = ny; pointerMoved = true;
                }
                return IntPtr.Zero;

            case 0x020A:
                short wheelDelta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                OnScroll?.Invoke((wheelDelta / 120) * 10);
                return IntPtr.Zero;

            case 0x0100:
            case 0x0104:
                int vk = (int)wParam.ToInt64();
                int gameKey = MapVirtualKeyToGameKey(vk);
                bool ctrl = (GetKeyState(0x11) & 0x8000) != 0;
                bool shift = (GetKeyState(0x10) & 0x8000) != 0;
                if (TField.ActiveTextField != null && ctrl && (vk == 'V' || vk == 'v'))
                {
                    string clip = GetClipboardText();
                    if (!string.IsNullOrEmpty(clip)) OnTextInput?.Invoke(clip);
                    return IntPtr.Zero;
                }
                if (HandleTextEditingKey(gameKey)) return IntPtr.Zero;
                if ((lParam.ToInt64() & 0x40000000) == 0 && !IsPrintableTextKey(gameKey))
                {
                    if (shift)
                    {
                        if (gameKey == '2') gameKey = '@';
                        else if (gameKey == '-') gameKey = '_';
                    }
                    OnKeyDown?.Invoke(gameKey);
                }
                return IntPtr.Zero;

            case 0x0101:
            case 0x0105:
                int vkUp = (int)wParam.ToInt64();
                int gameKeyUp = MapVirtualKeyToGameKey(vkUp);
                if (!IsPrintableTextKey(gameKeyUp) && !IsTextEditingKey(gameKeyUp))
                    OnKeyUp?.Invoke(gameKeyUp);
                return IntPtr.Zero;

            case 0x0102:
                char ch = (char)wParam.ToInt64();
                if (ch >= 32 && ch != 127 && TField.ActiveTextField != null)
                {
                    OnTextInput?.Invoke(ch.ToString());
                }
                return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static int MapVirtualKeyToGameKey(int vk)
    {
        switch (vk)
        {
            case 0x26: return 1073741906;
            case 0x28: return 1073741905;
            case 0x25: return 1073741904;
            case 0x27: return 1073741903;
            case 0x08: return 8;
            case 0x09: return 9;
            case 0x0D: return 13;
            case 0x1B: return 27;
            case 0x20: return 32;
            case 0x2E: return 127;
            case 0x24: return 1073741898;
            case 0x23: return 1073741901;
            case 0x70: return 1073741882;
            case 0x71: return 1073741883;
            case 0x72: return 1073741884;
            case 0xBD: return 45;
            case 0xBE: return 46;
            case 0xBB: return 61;
            default:
                if (vk >= 0x60 && vk <= 0x69) return 48 + (vk - 0x60);
                if (vk >= 0x30 && vk <= 0x39) return vk;
                if (vk >= 0x41 && vk <= 0x5A) return vk + 32;
                return vk;
        }
    }

	private bool IsPrintableTextKey(int key)
	{
		return TField.ActiveTextField != null && key >= 32 && key <= 126;
	}

	private static bool IsTextEditingKey(int key)
	{
		return TField.ActiveTextField != null &&
			(key == 8 || key == 127 ||
			 key == 1073741904 || key == 1073741903 ||
			 key == 1073741898 || key == 1073741901);
	}

	private static bool HandleTextEditingKey(int key)
	{
		TField field = TField.ActiveTextField;
		if (field == null) return false;
		if (key == 8) field.clear();
		else if (key == 127) field.DeleteForward();
		else if (key == 1073741904) field.MoveCaret(-1);
		else if (key == 1073741903) field.MoveCaret(1);
		else if (key == 1073741898) field.MoveCaretToEdge(false);
		else if (key == 1073741901) field.MoveCaretToEdge(true);
		else return false;
		return true;
	}

	private void SyncTextInput()
	{
		TField field = PresentationState.Active ? TField.ActiveTextField : null;
		if (field == null)
		{
			textInputRectSet = false;
			return;
		}
		(int x, int y, int w, int h) = field.GetImeRectangle(mGraphics.zoomLevel);
		if (textInputRectSet && x == textInputX && y == textInputY && w == textInputW && h == textInputH)
			return;

        IntPtr hImc = ImmGetContext(window);
        if (hImc != IntPtr.Zero)
        {
            var form = new COMPOSITIONFORM
            {
                dwStyle = 0x0002,
                ptCurrentPos = new POINT { x = x, y = y }
            };
            ImmSetCompositionWindow(hImc, ref form);
            ImmReleaseContext(window, hImc);
        }

		textInputX = x; textInputY = y; textInputW = w; textInputH = h;
		textInputRectSet = true;
	}

    private string GetClipboardText()
    {
        if (!OpenClipboard(window)) return null;
        try
        {
            IntPtr hData = GetClipboardData(13);
            if (hData == IntPtr.Zero) return null;
            IntPtr pText = GlobalLock(hData);
            if (pText == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(pText); }
            finally { GlobalUnlock(hData); }
        }
        finally { CloseClipboard(); }
    }

    public bool BeginRender()
    {
        if (!PresentationState.Active) return false;
        if (Frame == null) return false;
        if (!directSurface) return true;
        if (surfaceLocked) throw new InvalidOperationException("Render surface is already locked.");
        if (dibPresenter != null)
        {
            if (!dibPresenter.BeginCpuAccess()) return false;
            Frame.BindSurface(dibPresenter.Pixels, dibPresenter.Pitch, bgr24: true);
            surfaceLocked = true; return true;
        }
        return false;
    }

    public void EndRender()
    {
        if (!surfaceLocked) return;
        Frame.UnbindSurface();
        surfaceLocked = false;
    }

    private void MapClientToFrame(int rawX, int rawY, out int fx, out int fy)
    {
        if (Frame != null && clientW > 0 && clientH > 0 && (clientW != Frame.W || clientH != Frame.H))
        {
            fx = System.Math.Clamp(rawX * Frame.W / clientW, 0, Frame.W - 1);
            fy = System.Math.Clamp(rawY * Frame.H / clientH, 0, Frame.H - 1);
            return;
        }
        fx = rawX;
        fy = rawY;
    }

    public unsafe void PresentFrame()
    {
        if (!PresentationState.Active) return;
        if (Frame == null) return;
        if (surfaceLocked) throw new InvalidOperationException("Present cannot run with a locked render surface.");
        if (dibPresenter != null) { dibPresenter.Present(clientW, clientH); return; }
    }

    public int ClientWidth => clientW;
    public int ClientHeight => clientH;

    public void ResizeWindow(int w, int h)
    {
        w = System.Math.Clamp(w, 120, 1600);
        h = System.Math.Clamp(h, 90, 1000);
        if (window == IntPtr.Zero || (w == clientW && h == clientH)) return;
        RECT rect = new RECT { left = 0, top = 0, right = w, bottom = h };
        AdjustWindowRectEx(ref rect, WindowStyle, false, 0);
        SetWindowPos(window, IntPtr.Zero, 0, 0, rect.right - rect.left, rect.bottom - rect.top, 0x0016);
        clientW = w;
        clientH = h;
        pendingVisualEvent = true;
    }

    public void ToggleWindowVisible(bool visible)
    {
        if (window == IntPtr.Zero) return;
        ShowWindow(window, visible ? 5 : 0);
        if (visible) UpdateWindow(window);
        SetVisible(visible);
    }

    public void RequestQuit()
    {
        quit = true;
    }

    internal void SetVisible(bool visible)
    {
        if (visible == PresentationState.Active) return;
        EndRender();
        PresentationState.SetVisible(visible);
        if (!visible)
        {
            GameCanvas.clearKeyHold(); GameCanvas.clearKeyPressed(); GameCanvas.clearAllPointerEvent();
            mouseDown = false; pointerMoved = false;
            SyncTextInput();
            Frame?.ReleaseStorage();
            dibPresenter?.Dispose(); dibPresenter = null;
            directSurface = false;
			HiddenMemoryCleanup.Request(PresentationState.Generation);
            HiddenMemoryCleanup.CompactAndTrimWorkingSet();
        }
        else
        {
            if (UseWindowSurfacePresenter && window != IntPtr.Zero && Frame != null)
            {
                dibPresenter = Win32DibPresenter.TryCreate(window, Frame.W, Frame.H);
                if (dibPresenter != null) directSurface = true;
            }
            if (!directSurface && Frame != null) Frame.AllocatePresenterStorage();
            pendingVisualEvent = true;
            AudioEngine?.ResumePresentation();
        }
    }

    public void Complete(string shotPath)
    {
        if (PresentationState.Active && !string.IsNullOrEmpty(shotPath) && Frame != null) SaveShot(shotPath);
        try
        {
            if (OnQuit != null) OnQuit();
        }
        finally
        {
            timeEndPeriod(1);
			EndRender();
			Frame?.ReleaseStorage();
			dibPresenter?.Dispose(); dibPresenter = null;
			if (AudioEngine != null) { AudioEngine.Dispose(); AudioEngine = null; }
            if (window != IntPtr.Zero)
            {
                DestroyWindow(window);
                window = IntPtr.Zero;
            }
            Frame = null;
            directSurface = false;
        }
    }

    public void SaveShot(string path)
    {
        if (!PresentationState.Active || Frame == null) return;
        try
        {
            int n = Frame.W * Frame.H;
            byte[] rgba = new byte[n * 4];
            bool borrow = directSurface && !surfaceLocked;
            if (borrow && !BeginRender()) throw new InvalidOperationException("Cannot lock the screenshot surface.");
            try
            {
                for (int i = 0; i < n; i++)
                {
                    int v = Frame.ReadPixel(i % Frame.W, i / Frame.W);
                    rgba[i * 4] = (byte)((v >> 16) & 0xFF);
                    rgba[i * 4 + 1] = (byte)((v >> 8) & 0xFF);
                    rgba[i * 4 + 2] = (byte)(v & 0xFF);
                    rgba[i * 4 + 3] = 0xFF;
                }
            }
            finally { if (borrow) EndRender(); }
            byte[] png = PngCodec.Encode(rgba, Frame.W, Frame.H);
            if (png != null)
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, png);
                Console.Error.WriteLine("shot saved: " + path + " " + Frame.W + "x" + Frame.H);
            }
        }
        catch (Exception ex) { Console.Error.WriteLine("shot loi: " + ex.Message); }
    }

    public void RenderFontTest()
    {
        if (!BeginRender()) return;
        try
        {
            Frame.Clear(0x303030);
            string[] fonts = { "chelthm", "barmeneb", "staccato" };
            string sample = "Chú Bé Rồng Online 123 - Xóa dữ liệu";
            int y = 8;
            for (int zi = 1; zi <= 4; zi++)
            {
                for (int fi = 0; fi < fonts.Length; fi++)
                {
                    TtfFont.Face face = TtfFont.Get(fonts[fi], zi);
                    if (face == null) continue;
                    DrawString(Frame, face, fonts[fi] + " x" + zi + " px" + face.px + ": " + sample, 8, y, 0xFFFFFF);
                    y += (int)face.lineSpacing + 4;
                }
                y += 6;
            }
        }
        finally { EndRender(); }
        if (!string.IsNullOrEmpty(FontTestOut)) SaveShot(FontTestOut);
    }

    private static void DrawString(CpuFrame f, TtfFont.Face face, string s, int x, int y, int rgb)
    {
        int tr = (rgb >> 16) & 0xFF, tg = (rgb >> 8) & 0xFF, tb = rgb & 0xFF;
        float pen = x;
        float baseline = y + face.ascent;
        for (int i = 0; i < s.Length; i++)
        {
            int cp = s[i];
            TtfFont.G g = TtfFont.GetGlyph(face, cp);
            using var mask = g.AcquireMask();
            if (mask.Bytes.IsEmpty) { pen += g.adv > 0 ? g.adv : face.space.adv; continue; }
            int dx = (int)pen + g.ox;
            int dy = (int)baseline + g.oy;
            f.BlitMask(mask.Bytes, g.w, g.h, 0, 0, g.w, g.h, dx, dy, tr, tg, tb, 255);
            pen += g.adv;
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string lpszMenuName, lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left, top, right, bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x, y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public bool fErase;
        public RECT rcPaint;
        public bool fRestore, fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COMPOSITIONFORM
    {
        public uint dwStyle;
        public POINT ptCurrentPos;
        public RECT rcArea;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint dwExStyle, [MarshalAs(UnmanagedType.LPWStr)] string lpClassName, [MarshalAs(UnmanagedType.LPWStr)] string lpWindowName, uint dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustWindowRectEx(ref RECT lpRect, uint dwStyle, [MarshalAs(UnmanagedType.Bool)] bool bMenu, uint dwExStyle);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint MsgWaitForMultipleObjectsEx(uint nCount, IntPtr pHandles, uint dwMilliseconds, uint dwWakeMask, uint dwFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(IntPtr lpModuleName);

    [DllImport("imm32.dll", ExactSpelling = true)]
    private static extern IntPtr ImmGetContext(IntPtr hWnd);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetCompositionWindow(IntPtr hIMC, ref COMPOSITIONFORM lpCompForm);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint timeEndPeriod(uint uPeriod);
}
