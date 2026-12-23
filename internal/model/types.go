package model

import "time"

const (
	DefaultSocketPort = 20340
	DefaultWebPort    = 20341

	MapDhvt    = 52
	MapRing    = 51
	NpcGhiDanh = 23

	RoleFighter = "fighter"
	RoleFeeder  = "feeder"

	AfterLossNextSlot = "next_slot"
	AfterLossStop     = "stop"
)

// ServerConfig lưu thông tin cụm máy chủ NRO chính hoặc server tùy chỉnh (IP:Port).
type ServerConfig struct {
	ID   string `json:"id"`
	Name string `json:"name"`
	Host string `json:"host"`
	Port int    `json:"port"`
}

// Account lưu cấu hình + thành tích ĐHVT của 1 tài khoản.
// Mật khẩu chỉ tồn tại trên RAM/UI ở Password; trên đĩa chỉ lưu PasswordEnc (AES-256-GCM).
type Account struct {
	ID          string `json:"id"`
	Tag         string `json:"tag,omitempty"`
	Username    string `json:"username"`
	Password    string `json:"password,omitempty"`
	PasswordEnc string `json:"password_enc,omitempty"`
	Server      string `json:"server"`
	ProxyID     string `json:"proxy_id,omitempty"`
	CustomProxy string `json:"custom_proxy,omitempty"`
	DhvtRole    string `json:"dhvt_role"` // "fighter" | "feeder"
	Enabled     bool   `json:"enabled"`
	Note        string `json:"note,omitempty"`
	CreatedAt   int64  `json:"created_at"`

	// Thông số & thành tích ĐHVT đồng bộ live & lưu bền
	CharID         int    `json:"char_id"`
	CharName       string `json:"char_name"`
	Power          int64  `json:"power"`
	TaskID         int    `json:"task_id"`
	TaskIndex      int    `json:"task_index"`
	TaskCount      int    `json:"task_count"`
	TotalWins        int            `json:"total_wins"`
	TotalLosses      int            `json:"total_losses"`
	TotalRounds      int            `json:"total_rounds"`
	RegisteredSlot   string         `json:"registered_slot,omitempty"`
	LastFinishedSlot string         `json:"last_finished_slot,omitempty"`
	ChampionDay      string         `json:"champion_day,omitempty"`
	ChampionDays     map[int]string `json:"champion_days,omitempty"`
	DhvtDone         bool           `json:"dhvt_done"`
	LastStatusNote   string         `json:"last_status_note,omitempty"`
	LastRunAt        int64          `json:"last_run_at"`
}

// Settings chứa toàn bộ cấu hình của MOD X Auto Đại Hội Võ Thuật (ĐHVT).
type Settings struct {
	SocketPort         int    `json:"socket_port"`
	WebPort            int    `json:"web_port"`
	GameExePath        string `json:"game_exe_path,omitempty"`
	WindowWidth        int    `json:"window_width,omitempty"`
	WindowHeight       int    `json:"window_height,omitempty"`
	AutoArrangeWindows bool   `json:"auto_arrange_windows"`
	MaxTabs            int    `json:"max_tabs,omitempty"`
	MaxAccPerProxy     int    `json:"max_acc_per_proxy,omitempty"`
	AutoRotateProxy    bool   `json:"auto_rotate_proxy"`

	// Cài đặt lõi Đại Hội Võ Thuật (Map 52 -> 51)
	TournamentType      int    `json:"tournament_type"`            // tương thích ngược (giải đầu trong TournamentTypes)
	TournamentTypes     []int  `json:"tournament_types,omitempty"` // tập giải được chọn: tập con [0..4]
	AutoScheduleEnabled bool   `json:"auto_schedule_enabled"`      // tự bật/tắt acc theo khung đăng ký, thua là tắt ngay hẹn khung sau
	WakeBeforeMin       int    `json:"wake_before_min"`            // bật sớm trước giờ mở ĐK HH:00 bao nhiêu phút (0..15, mặc định 2)
	AfterLossMode       string `json:"after_loss_mode"`            // "next_slot" | "stop"
	StopOnTask20Done  bool   `json:"stop_on_task20_done"` // tự dừng khi xong NV 20.1 ĐHVT
	GoMap52Early      bool   `json:"go_map52_early"`      // đi sẵn ra Map 52 chờ giờ
	AutoEatBean       bool   `json:"auto_eat_bean"`       // tự ăn đậu khi HP < 45% hoặc MP < 30%
	SupportSkills     []int  `json:"support_skills"`      // tập con [6,8,12,13,19,20,21,22,23]
	TimeWindowEnabled bool   `json:"time_window_enabled"`
	WindowStartH      int    `json:"window_start_h"`
	WindowStartM      int    `json:"window_start_m"`
	WindowEndH        int    `json:"window_end_h"`
	WindowEndM        int    `json:"window_end_m"`
	AutoStopWhenDone  bool   `json:"auto_stop_when_done"`

	// Tốc độ & Tối ưu VPS
	GameSpeed   float64 `json:"game_speed"`
	CharSpeed   int     `json:"char_speed"`
	EcoMode     string  `json:"eco_mode"` // "maponly" | "lite" | "full" | "blackout"
	FpsLimit    int     `json:"fps_limit"`
	BlackScreen bool    `json:"black_screen"`
	Headless    bool    `json:"headless"`
	StaggerMs   int     `json:"stagger_ms"`
	CheckLagSec int     `json:"check_lag_sec"`
	PrivacyMode bool    `json:"privacy_mode,omitempty"`

	// Tự giải Captcha NRO (mặc định https://antibug.online/api/solve-text)
	CaptchaAutoSolve bool   `json:"captcha_auto_solve"`
	CaptchaAPIKey    string `json:"captcha_api_key"`
	CaptchaURL       string `json:"captcha_url"`

	// Thông báo Telegram
	TelegramToken   string `json:"telegram_token"`
	TelegramChatID  string `json:"telegram_chat_id"`
	TelegramEnabled bool   `json:"telegram_enabled"`
}

func DefaultSettings() Settings {
	return Settings{
		SocketPort:         DefaultSocketPort,
		WebPort:            DefaultWebPort,
		GameExePath:        "game\\NroClient250.exe",
		WindowWidth:        380,
		WindowHeight:       240,
		AutoArrangeWindows: true,
		MaxTabs:            20,
		MaxAccPerProxy:     5,
		AutoRotateProxy:    true,
		TournamentType:      4,        // Ngoại hạng (12h, 17h, 22h, 23h)
		TournamentTypes:     []int{4}, // mặc định Ngoại hạng; người dùng tích chọn thêm nhiều giải tùy ý
		AutoScheduleEnabled: true,     // mặc định bật tự hẹn giờ ON/OFF theo khung (không on 24/7)
		WakeBeforeMin:       2,        // bật sớm 2 phút trước HH:00 (vd 11:58) để kịp Xmap ra Map 52
		AfterLossMode:       AfterLossNextSlot,
		StopOnTask20Done:   true,
		GoMap52Early:       true,
		AutoEatBean:        true,
		SupportSkills:      []int{6, 8, 12, 13, 19, 20, 21, 22, 23},
		TimeWindowEnabled:  false,
		WindowStartH:       0,
		WindowStartM:       0,
		WindowEndH:         23,
		WindowEndM:         59,
		AutoStopWhenDone:   true,
		GameSpeed:          1.5,
		CharSpeed:          8,
		EcoMode:            "maponly",
		FpsLimit:           20,
		BlackScreen:        false,
		Headless:           true,
		StaggerMs:          1000,
		CheckLagSec:        45,
		CaptchaAutoSolve:   true,
		TelegramEnabled:    false,
	}
}

// DhvtHistoryRecord lưu lịch sử từng sự kiện ĐHVT (đăng ký, lên đài, thắng, thua, vô địch, xong NV 20).
type DhvtHistoryRecord struct {
	ID             string `json:"id"`
	Timestamp      int64  `json:"timestamp"`
	Server         string `json:"server"`
	AccountID      string `json:"account_id"`
	Username       string `json:"username"`
	CharID         int    `json:"char_id"`
	CharName       string `json:"char_name"`
	Kind           string `json:"kind"` // registered | register_failed | ring_enter | round_win | round_loss | champion | task20_done
	TournamentName string `json:"tournament_name"`
	Slot           string `json:"slot,omitempty"`
	Round          int    `json:"round,omitempty"`
	Wins           int    `json:"wins,omitempty"`
	Losses         int    `json:"losses,omitempty"`
	Message        string `json:"message,omitempty"`
}

// ProxyItem lưu thông tin 1 proxy HTTP hoặc SOCKS5.
type ProxyItem struct {
	ID          string `json:"id"`
	Raw         string `json:"raw"`
	Type        string `json:"type"` // "http" | "socks5"
	Host        string `json:"host"`
	Port        int    `json:"port"`
	Username    string `json:"username"`
	Password    string `json:"password"`
	Status      string `json:"status"` // "unknown" | "live" | "die"
	PingMs      int64  `json:"ping_ms"`
	LastCheckAt int64  `json:"last_check_at"`
}

// AccountRuntime trạng thái live trong RAM của từng tab game ĐHVT.
type AccountRuntime struct {
	AccountID      string  `json:"account_id"`
	Running        bool    `json:"running"`
	Headless       bool    `json:"headless"`
	Connected      bool    `json:"connected"`
	Paused         bool    `json:"paused"`
	PID            int     `json:"pid"`
	HWND           uintptr `json:"-"`
	WindowTitle    string  `json:"window_title,omitempty"`
	CharID         int     `json:"char_id"`
	CharName       string  `json:"char_name"`
	Gender         int     `json:"gender"`
	Power          int64   `json:"power"`
	Gold           int64   `json:"gold"`
	MapID          int     `json:"map_id"`
	MapName        string  `json:"map_name"`
	ZoneID         int     `json:"zone_id"`
	CX             int     `json:"cx"`
	CY             int     `json:"cy"`
	HP             int64   `json:"hp"`
	HPMax          int64   `json:"hp_max"`
	MP             int64   `json:"mp"`
	MPMax          int64   `json:"mp_max"`
	TaskID         int     `json:"task_id"`
	TaskIndex      int     `json:"task_index"`
	TaskCount      int     `json:"task_count"`
	TaskSub        string  `json:"task_sub,omitempty"`
	DhvtRole       string  `json:"dhvt_role"`
	TournamentType int     `json:"tournament_type"`
	RegisteredSlot string  `json:"registered_slot,omitempty"`
	Round          int     `json:"round"`
	Wins           int     `json:"wins"`
	Losses         int     `json:"losses"`
	ChampionToday  bool    `json:"champion_today"`
	InRing         bool    `json:"in_ring"`
	FSMState       string  `json:"fsm_state"`
	StatusText     string  `json:"status_text"`
	Scheduled      bool    `json:"scheduled"`
	Sleeping       bool    `json:"sleeping"`
	NextWakeAt     int64   `json:"next_wake_at,omitempty"`
	NextWakeSlot   string  `json:"next_wake_slot,omitempty"`
	ActiveProxy    string  `json:"active_proxy"`
	RamMB          int     `json:"ram_mb"`
	LastHeartbeat  int64   `json:"last_heartbeat"`
	StartedAt      int64   `json:"started_at"`
	BlackScreen    bool    `json:"black_screen"`
	LastError      string  `json:"last_error,omitempty"`
}

// AccountRow kết hợp Account cấu hình + AccountRuntime cho bảng Web UI.
type AccountRow struct {
	Account Account        `json:"account"`
	Runtime AccountRuntime `json:"runtime"`
}

// ScheduleInfo trạng thái đồng hồ lịch ĐHVT hiện tại để hiển thị sống trên QLTK.
type ScheduleInfo struct {
	TournamentType  int    `json:"tournament_type"`
	TournamentTypes []int  `json:"tournament_types,omitempty"`
	TournamentName  string `json:"tournament_name"`
	HoursText       string `json:"hours_text"`
	Phase          string `json:"phase"` // "register" | "summon" | "fighting" | "waiting"
	PhaseLabel     string `json:"phase_label"`
	NextEventLabel string `json:"next_event_label"`
	CountdownSec   int    `json:"countdown_sec"`
	ServerClock    string `json:"server_clock"`
}

// DashboardSummary chỉ số tổng quan hiển thị trên thanh trạng thái Web QLTK.
type DashboardSummary struct {
	TotalAccounts   int          `json:"total_accounts"`
	FighterCount    int          `json:"fighter_count"`
	FeederCount     int          `json:"feeder_count"`
	RunningAccounts  int          `json:"running_accounts"`
	SleepingAccounts int          `json:"sleeping_accounts"`
	OnlineAccounts   int          `json:"online_accounts"`
	RegisteredNow   int          `json:"registered_now"`
	InRingAccounts  int          `json:"in_ring_accounts"`
	DoneAccounts    int          `json:"done_accounts"`
	TotalWins       int          `json:"total_wins"`
	TotalLosses     int          `json:"total_losses"`
	Schedule        ScheduleInfo `json:"schedule"`
	BatchRunning    bool         `json:"batch_running"`
	BatchHeadless   bool         `json:"batch_headless"`
	SwarmRunning    bool         `json:"swarm_running"`
	SwarmPID        int          `json:"swarm_pid"`
	SwarmRamMB      int          `json:"swarm_ram_mb"`
}

// LogEntry dòng nhật ký hệ thống hiển thị trên Web QLTK.
type LogEntry struct {
	Time      string `json:"time"`
	Level     string `json:"level"` // "info" | "ok" | "warn" | "err"
	AccountID string `json:"account_id,omitempty"`
	Username  string `json:"username,omitempty"`
	Message   string `json:"message"`
}

func NowMs() int64     { return time.Now().UnixMilli() }
func NowUnixMs() int64 { return time.Now().UnixMilli() }
