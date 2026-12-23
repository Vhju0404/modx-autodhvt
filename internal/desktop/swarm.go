//go:build windows

package desktop

import (
	"bufio"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"syscall"
	"time"

	"auto-dhvt/internal/model"
)

// SwarmStartReq payload NDJSON gửi vào STDIN của nro-swarm.exe --daemon.
type SwarmStartReq struct {
	Op           string         `json:"op"`
	AccountID    string         `json:"account_id"`
	Username     string         `json:"username"`
	Password     string         `json:"password"`
	Server       string         `json:"server"`
	Host         string         `json:"host"`
	Port         int            `json:"port"`
	Proxy        string         `json:"proxy,omitempty"`
	HubPort        int               `json:"hub_port"`
	DhvtRole       string            `json:"dhvt_role"`
	ChampionDays   map[string]string `json:"champion_days,omitempty"`
	RegisteredSlot string            `json:"registered_slot,omitempty"`
	Settings       model.Settings    `json:"settings"`
}

type swarmEvent struct {
	Ev        string `json:"ev"`
	PID       int    `json:"pid"`
	AccountID string `json:"account_id"`
	Reason    string `json:"reason"`
}

// SwarmDaemon quản lý tiến trình Rust Win32 IOCP duy nhất (game\nro-swarm.exe) cho chế độ chạy ẩn siêu nhẹ.
type SwarmDaemon struct {
	mu      sync.Mutex
	cmd     *exec.Cmd
	stdin   io.WriteCloser
	pid     int
	running bool
	exePath string
	resDir  string
	onExit   func(accountID, reason string)
	onCrash  func(reason string)
	onStderr func(line string)
}

func NewSwarmDaemon(onExit func(accountID, reason string), onCrash func(reason string)) *SwarmDaemon {
	return &SwarmDaemon{onExit: onExit, onCrash: onCrash}
}

func (d *SwarmDaemon) SetStderrHandler(fn func(line string)) {
	d.mu.Lock()
	d.onStderr = fn
	d.mu.Unlock()
}

func (d *SwarmDaemon) PID() int {
	d.mu.Lock()
	defer d.mu.Unlock()
	if !d.running {
		return 0
	}
	return d.pid
}

func (d *SwarmDaemon) IsAlive() bool {
	d.mu.Lock()
	defer d.mu.Unlock()
	return d.running && d.pid > 0 && IsProcessAlive(d.pid)
}

func (d *SwarmDaemon) ResolveBinary(gameExePath string) (string, string, error) {
	baseDir := filepath.Dir(gameExePath)
	if !filepath.IsAbs(baseDir) {
		if wd, err := os.Getwd(); err == nil {
			baseDir = filepath.Join(wd, baseDir)
		}
	}
	exe := filepath.Join(baseDir, "nro-swarm.exe")
	if _, err := os.Stat(exe); err != nil {
		return "", "", fmt.Errorf("không tìm thấy %s", exe)
	}
	res := filepath.Join(baseDir, "assets", "files", "res")
	return exe, res, nil
}

func (d *SwarmDaemon) EnsureStarted(gameExePath string) (int, error) {
	d.mu.Lock()
	defer d.mu.Unlock()

	if d.running && d.pid > 0 && IsProcessAlive(d.pid) && d.stdin != nil {
		return d.pid, nil
	}
	exe, res, err := d.ResolveBinary(gameExePath)
	if err != nil {
		return 0, err
	}
	cmd := exec.Command(exe, "--daemon", "--assets", res)
	cmd.Dir = filepath.Dir(exe)
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}

	stdin, err := cmd.StdinPipe()
	if err != nil {
		return 0, fmt.Errorf("không mở được STDIN nro-swarm: %w", err)
	}
	stdout, err := cmd.StdoutPipe()
	if err != nil {
		_ = stdin.Close()
		return 0, fmt.Errorf("không mở được STDOUT nro-swarm: %w", err)
	}
	stderr, err := cmd.StderrPipe()
	if err != nil {
		_ = stdin.Close()
		return 0, fmt.Errorf("không mở được STDERR nro-swarm: %w", err)
	}
	if err := cmd.Start(); err != nil {
		_ = stdin.Close()
		return 0, fmt.Errorf("lỗi khởi chạy nro-swarm.exe: %w", err)
	}

	d.cmd = cmd
	d.stdin = stdin
	d.pid = cmd.Process.Pid
	d.running = true
	d.exePath = exe
	d.resDir = res

	readyCh := make(chan struct{}, 1)
	go d.readLoop(stdout, readyCh)
	go d.readStderrLoop(stderr)
	go func(c *exec.Cmd, myPID int) {
		waitErr := c.Wait()
		d.mu.Lock()
		wasMine := d.pid == myPID && d.running
		if d.pid == myPID {
			d.running = false
			d.pid = 0
			d.stdin = nil
		}
		d.mu.Unlock()
		if wasMine && d.onCrash != nil {
			reason := "nro-swarm kết thúc bất thường"
			if waitErr != nil {
				reason = fmt.Sprintf("nro-swarm thoát (%v)", waitErr)
			}
			d.onCrash(reason)
		}
	}(cmd, d.pid)

	select {
	case <-readyCh:
	case <-time.After(3 * time.Second):
	}
	return d.pid, nil
}

func (d *SwarmDaemon) readLoop(r io.Reader, readyCh chan<- struct{}) {
	sc := bufio.NewScanner(r)
	sc.Buffer(make([]byte, 0, 16*1024), 256*1024)
	sentReady := false
	for sc.Scan() {
		line := strings.TrimSpace(sc.Text())
		if line == "" {
			continue
		}
		var ev swarmEvent
		if err := json.Unmarshal([]byte(line), &ev); err != nil {
			continue
		}
		if ev.Ev == "ready" && !sentReady {
			sentReady = true
			select {
			case readyCh <- struct{}{}:
			default:
			}
		} else if ev.Ev == "stopped" && ev.AccountID != "" && d.onExit != nil {
			d.onExit(ev.AccountID, ev.Reason)
		}
	}
}

func (d *SwarmDaemon) readStderrLoop(r io.Reader) {
	sc := bufio.NewScanner(r)
	sc.Buffer(make([]byte, 0, 8*1024), 64*1024)
	var lastEmit time.Time
	burst := 0
	for sc.Scan() {
		line := strings.TrimSpace(sc.Text())
		if line == "" {
			continue
		}
		if time.Since(lastEmit) >= 1500*time.Millisecond {
			burst = 0
		}
		if burst >= 5 {
			continue
		}
		burst++
		lastEmit = time.Now()
		d.mu.Lock()
		fn := d.onStderr
		d.mu.Unlock()
		if fn != nil {
			fn(line)
		}
	}
}

func (d *SwarmDaemon) StartSession(gameExePath string, req SwarmStartReq) (int, error) {
	pid, err := d.EnsureStarted(gameExePath)
	if err != nil {
		return 0, err
	}
	req.Op = "start"
	b, err := json.Marshal(req)
	if err != nil {
		return 0, err
	}
	b = append(b, '\n')

	d.mu.Lock()
	defer d.mu.Unlock()
	if !d.running || d.stdin == nil {
		return 0, fmt.Errorf("tiến trình nro-swarm chưa sẵn sàng")
	}
	if _, err := d.stdin.Write(b); err != nil {
		return 0, err
	}
	return pid, nil
}

func (d *SwarmDaemon) StopSession(accountID string) {
	d.mu.Lock()
	defer d.mu.Unlock()
	if !d.running || d.stdin == nil {
		return
	}
	b, _ := json.Marshal(map[string]string{"op": "stop", "account_id": accountID})
	_, _ = d.stdin.Write(append(b, '\n'))
}

func (d *SwarmDaemon) Shutdown() {
	d.mu.Lock()
	stdin := d.stdin
	pid := d.pid
	d.running = false
	d.stdin = nil
	d.pid = 0
	d.mu.Unlock()

	if stdin != nil {
		_, _ = stdin.Write([]byte("{\"op\":\"shutdown\"}\n"))
		_ = stdin.Close()
	}
	if pid > 0 {
		for i := 0; i < 20 && IsProcessAlive(pid); i++ {
			time.Sleep(50 * time.Millisecond)
		}
		if IsProcessAlive(pid) {
			_ = KillProcess(pid)
		}
	}
}

// FormatProxyURI chuyển đổi "home" hoặc "host:port:user:pass" sang chuẩn URI (http:// hoặc socks5://).
func FormatProxyURI(raw, proxyType string) string {
	s := strings.TrimSpace(raw)
	if s == "" || strings.EqualFold(s, "home") || strings.EqualFold(s, "direct") {
		return ""
	}
	low := strings.ToLower(s)
	if strings.HasPrefix(low, "http://") || strings.HasPrefix(low, "https://") || strings.HasPrefix(low, "socks5://") {
		return s
	}
	scheme := "http"
	if strings.EqualFold(strings.TrimSpace(proxyType), "socks5") {
		scheme = "socks5"
	}
	parts := strings.Split(s, ":")
	if len(parts) == 2 {
		return fmt.Sprintf("%s://%s:%s", scheme, parts[0], parts[1])
	}
	if len(parts) >= 4 {
		pass := strings.Join(parts[3:], ":")
		return fmt.Sprintf("%s://%s:%s@%s:%s", scheme, parts[2], pass, parts[0], parts[1])
	}
	return fmt.Sprintf("%s://%s", scheme, s)
}
