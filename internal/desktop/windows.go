//go:build windows

package desktop

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"syscall"
	"time"
	"unsafe"

	"auto-dhvt/internal/model"
)

var (
	kernel32                  = syscall.NewLazyDLL("kernel32.dll")
	procCreateMutexW          = kernel32.NewProc("CreateMutexW")
	psapi                     = syscall.NewLazyDLL("psapi.dll")
	procGetProcessMemoryInfo  = psapi.NewProc("GetProcessMemoryInfo")
	procEmptyWorkingSet       = psapi.NewProc("EmptyWorkingSet")
	user32                    = syscall.NewLazyDLL("user32.dll")
	procEnumWindows           = user32.NewProc("EnumWindows")
	procGetWindowThreadProcID = user32.NewProc("GetWindowThreadProcessId")
	procIsWindowVisible       = user32.NewProc("IsWindowVisible")
	procGetWindowTextW        = user32.NewProc("GetWindowTextW")
	procGetClassNameW         = user32.NewProc("GetClassNameW")
	procSetWindowTextW        = user32.NewProc("SetWindowTextW")
	procMoveWindow            = user32.NewProc("MoveWindow")
	procGetWindowRect         = user32.NewProc("GetWindowRect")
	procGetClientRect         = user32.NewProc("GetClientRect")
	procSetForegroundWindow   = user32.NewProc("SetForegroundWindow")
	procShowWindow            = user32.NewProc("ShowWindow")
	procSystemParametersInfoW = user32.NewProc("SystemParametersInfoW")
	procIsHungAppWindow       = user32.NewProc("IsHungAppWindow")
	procPostMessageW          = user32.NewProc("PostMessageW")
)

const (
	swRestore               = 9
	spiGetWorkArea          = 0x0030
	wmClose                 = 0x0010
	processQueryLimitedInfo = 0x1000
	processQueryInformation = 0x0400
	processVMRead           = 0x0010
	processSetQuota         = 0x0100
	processTerminate        = 0x0001
	errorAlreadyExists      = 183
)

type rect struct {
	Left, Top, Right, Bottom int32
}

type processMemoryCounters struct {
	CB                         uint32
	PageFaultCount             uint32
	PeakWorkingSetSize         uintptr
	WorkingSetSize             uintptr
	QuotaPeakPagedPoolUsage    uintptr
	QuotaPagedPoolUsage        uintptr
	QuotaPeakNonPagedPoolUsage uintptr
	QuotaNonPagedPoolUsage     uintptr
	PagefileUsage              uintptr
	PeakPagefileUsage          uintptr
}

// LaunchSpec tham số đầy đủ để khởi chạy 1 tab game Auto Đại Hội Võ Thuật (.NET 10 Win32).
type LaunchSpec struct {
	GameExePath      string
	RuntimeDir       string
	Account          model.Account
	Server           model.ServerConfig
	DhvtRole         string
	Settings         model.Settings
	ProxyStr         string
	ProxyType        string
	SocketPort       int
	WindowWidth      int
	WindowHeight     int
	Headless         bool
	PrivacyMode      bool
	DisplayAlias     string
	TitlePrefix      string
	OnProcessStarted func(pid int)
}

// LaunchResult thÃ´ng tin tiáº¿n trÃ¬nh vá»«a má»Ÿ.
type LaunchResult struct {
	PID   int
	HWND  uintptr
	Title string
}

// AcquireSingleInstance giá»¯ mutex Ä‘áº·t tÃªn Ä‘á»ƒ trÃ¡nh má»Ÿ trÃ¹ng 2 báº£n QLTK Ä‘á»¥ng cá»•ng.
func AcquireSingleInstance(name string) (uintptr, bool) {
	p, err := syscall.UTF16PtrFromString(name)
	if err != nil {
		return 0, true
	}
	h, _, lastErr := procCreateMutexW.Call(0, 0, uintptr(unsafe.Pointer(p)))
	if h == 0 {
		return 0, true
	}
	if errno, ok := lastErr.(syscall.Errno); ok && errno == errorAlreadyExists {
		_ = syscall.CloseHandle(syscall.Handle(h))
		return 0, false
	}
	return h, true
}

// ReleaseSingleInstance giáº£i phÃ³ng mutex khi thoÃ¡t hoÃ n toÃ n.
func ReleaseSingleInstance(h uintptr) {
	if h != 0 {
		_ = syscall.CloseHandle(syscall.Handle(h))
	}
}

// OpenAppWindow má»Ÿ giao diá»‡n QLTK dáº¡ng cá»­a sá»• app gá»n gÃ ng (Edge/Chrome --app) hoáº·c trÃ¬nh duyá»‡t máº·c Ä‘á»‹nh.
func OpenAppWindow(url string) {
	if strings.TrimSpace(url) == "" {
		url = DefaultWebURL
	}
	pf := os.Getenv("ProgramFiles")
	pf86 := os.Getenv("ProgramFiles(x86)")
	localApp := os.Getenv("LOCALAPPDATA")

	candidates := []string{
		filepath.Join(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
		filepath.Join(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
		filepath.Join(pf, "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(pf86, "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(localApp, "Google", "Chrome", "Application", "chrome.exe"),
		filepath.Join(pf, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
	}
	for _, exe := range candidates {
		if exe == "" {
			continue
		}
		if _, err := os.Stat(exe); err == nil {
			cmd := exec.Command(exe,
				"--app="+url,
				"--window-size=1360,840",
				"--disable-extensions",
			)
			if err := cmd.Start(); err == nil {
				go func() { _ = cmd.Wait() }()
				return
			}
		}
	}
	cmd := exec.Command("rundll32.exe", "url.dll,FileProtocolHandler", url)
	if err := cmd.Start(); err == nil {
		go func() { _ = cmd.Wait() }()
	}
}

// StartGame má»Ÿ tiáº¿n trÃ¬nh NroClient250.exe qua --stdin-launch JSON (khÃ´ng lá»™ máº­t kháº©u trÃªn command line).
func StartGame(spec LaunchSpec) (LaunchResult, error) {
	exePath := spec.GameExePath
	if !filepath.IsAbs(exePath) {
		if wd, err := os.Getwd(); err == nil {
			exePath = filepath.Join(wd, exePath)
		}
	}
	if _, err := os.Stat(exePath); err != nil {
		return LaunchResult{}, fmt.Errorf("khÃ´ng tÃ¬m tháº¥y file game: %s", exePath)
	}

	if spec.RuntimeDir != "" {
		_ = os.MkdirAll(spec.RuntimeDir, 0o700)
	}

	profilePath := filepath.Join(spec.RuntimeDir, fmt.Sprintf("profile_%s.json", sanitizeFile(spec.Account.ID)))
	profileWrap := map[string]interface{}{
		"server":          spec.Account.Server,
		"dhvt_role":       model.NormalizeRole(spec.DhvtRole),
		"champion_days":   model.ChampionDaysStringMap(spec.Account, spec.Settings.TournamentType),
		"registered_slot": spec.Account.RegisteredSlot,
		"settings":        spec.Settings,
	}
	if b, err := json.Marshal(profileWrap); err == nil {
		_ = os.WriteFile(profilePath, b, 0o600)
	}

	socketPort := spec.SocketPort
	if socketPort <= 0 {
		socketPort = model.DefaultSocketPort
	}
	w := spec.WindowWidth
	if w <= 0 {
		w = 380
	}
	ht := spec.WindowHeight
	if ht <= 0 {
		ht = 240
	}
	titleName := spec.Account.Username
	if spec.PrivacyMode {
		if strings.TrimSpace(spec.DisplayAlias) != "" {
			titleName = spec.DisplayAlias
		} else {
			titleName = "Acc ***"
		}
	}
	pfx := strings.TrimSpace(spec.TitlePrefix)
	if pfx == "" {
		pfx = "MODX-DHVT"
	}
	title := fmt.Sprintf("%s | %s | %s", pfx, titleName, spec.Server.Name)

	ecoMode := strings.ToLower(strings.TrimSpace(spec.Settings.EcoMode))
	switch ecoMode {
	case "maponly", "lite", "full", "blackout":
	default:
		ecoMode = "maponly"
	}
	if spec.Headless || spec.Settings.BlackScreen {
		ecoMode = "blackout"
	}
	fps := spec.Settings.FpsLimit
	if fps <= 0 {
		fps = 20
	}

	launchPayload := map[string]interface{}{
		"accountId":  spec.Account.ID,
		"username":   spec.Account.Username,
		"password":   spec.Account.Password,
		"serverHost": spec.Server.Host,
		"serverPort": spec.Server.Port,
		"ipcPort":    socketPort,
		"proxy":      FormatProxyURI(spec.ProxyStr, spec.ProxyType),
		"windowW":    w,
		"windowH":    ht,
		"title":      title,
		"ecoMode":    ecoMode,
		"fps":        fps,
		"maskCreds":  spec.PrivacyMode,
		"extra": map[string]string{
			"customIpc":   "1",
			"profileFile": profilePath,
			"server":      spec.Account.Server,
		},
	}
	payloadBytes, err := json.Marshal(launchPayload)
	if err != nil {
		return LaunchResult{}, fmt.Errorf("lá»—i táº¡o launch json: %w", err)
	}
	payloadBytes = append(payloadBytes, '\n')

	args := []string{"--stdin-launch"}
	if spec.Headless {
		args = append(args, "--hidden")
	}

	cmd := exec.Command(exePath, args...)
	cmd.Dir = filepath.Dir(exePath)
	cmd.Stdin = bytes.NewReader(payloadBytes)
	if spec.Headless {
		cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
	}
	if err := cmd.Start(); err != nil {
		return LaunchResult{}, fmt.Errorf("lá»—i má»Ÿ game: %w", err)
	}
	pid := cmd.Process.Pid
	if spec.OnProcessStarted != nil {
		spec.OnProcessStarted(pid)
	}
	go func() {
		_ = cmd.Wait()
	}()

	if spec.Headless {
		return LaunchResult{PID: pid, HWND: 0, Title: title}, nil
	}
	var hwnd uintptr
	deadline := time.Now().Add(1500 * time.Millisecond)
	for time.Now().Before(deadline) {
		hwnd = FindMainWindowByPID(pid)
		if hwnd != 0 {
			SetWindowTitle(hwnd, title)
			break
		}
		time.Sleep(120 * time.Millisecond)
	}
	if hwnd == 0 {
		go func(targetPID int, targetTitle string) {
			bgDeadline := time.Now().Add(8500 * time.Millisecond)
			for time.Now().Before(bgDeadline) {
				if !IsProcessAlive(targetPID) {
					return
				}
				if h := FindMainWindowByPID(targetPID); h != 0 {
					SetWindowTitle(h, targetTitle)
					return
				}
				time.Sleep(250 * time.Millisecond)
			}
		}(pid, title)
	}

	return LaunchResult{PID: pid, HWND: hwnd, Title: title}, nil
}

// IsProcessAlive kiá»ƒm tra PID cÃ²n Ä‘ang sá»‘ng hay Ä‘Ã£ thoÃ¡t.
func IsProcessAlive(pid int) bool {
	if pid <= 0 {
		return false
	}
	h, err := syscall.OpenProcess(processQueryLimitedInfo, false, uint32(pid))
	if err != nil {
		return false
	}
	defer syscall.CloseHandle(h)
	var code uint32
	if err := syscall.GetExitCodeProcess(h, &code); err != nil {
		return false
	}
	return code == 259 // STILL_ACTIVE
}

// GetProcessMemoryMB Ä‘á»c WorkingSet RAM tháº­t (MB) cá»§a 1 tiáº¿n trÃ¬nh game qua psapi.dll.
func GetProcessMemoryMB(pid int) int {
	if pid <= 0 {
		return 0
	}
	h, err := syscall.OpenProcess(processQueryInformation|processVMRead, false, uint32(pid))
	if err != nil {
		h, err = syscall.OpenProcess(processQueryLimitedInfo, false, uint32(pid))
		if err != nil {
			return 0
		}
	}
	defer syscall.CloseHandle(h)
	var pmc processMemoryCounters
	pmc.CB = uint32(unsafe.Sizeof(pmc))
	r, _, _ := procGetProcessMemoryInfo.Call(uintptr(h), uintptr(unsafe.Pointer(&pmc)), uintptr(pmc.CB))
	if r == 0 {
		return 0
	}
	return int(pmc.WorkingSetSize / (1024 * 1024))
}

// TrimProcessWorkingSet gá»i EmptyWorkingSet (psapi.dll) thu gá»n pháº§n RAM ráº£nh cá»§a tab game.
func TrimProcessWorkingSet(pid int) {
	if pid <= 0 {
		return
	}
	h, err := syscall.OpenProcess(processQueryInformation|processSetQuota, false, uint32(pid))
	if err != nil {
		return
	}
	defer syscall.CloseHandle(h)
	_, _, _ = procEmptyWorkingSet.Call(uintptr(h))
}

// KillProcess diá»‡t tiáº¿n trÃ¬nh game an toÃ n.
func KillProcess(pid int) error {
	if pid <= 0 {
		return nil
	}
	h, err := syscall.OpenProcess(processTerminate, false, uint32(pid))
	if err != nil {
		return nil
	}
	defer syscall.CloseHandle(h)
	return syscall.TerminateProcess(h, 1)
}

// IsWindowHung kiá»ƒm tra cá»­a sá»• game cÃ³ bá»‹ treo (Not Responding) khÃ´ng.
func IsWindowHung(hwnd uintptr) bool {
	if hwnd == 0 {
		return false
	}
	r, _, _ := procIsHungAppWindow.Call(hwnd)
	return r != 0
}

func sanitizeFile(s string) string {
	var b strings.Builder
	for _, r := range s {
		if (r >= 'a' && r <= 'z') || (r >= 'A' && r <= 'Z') || (r >= '0' && r <= '9') || r == '_' || r == '-' {
			b.WriteRune(r)
		} else {
			b.WriteByte('_')
		}
	}
	return b.String()
}
