package main

import (
	"context"
	"fmt"
	"sync"
	"time"

	"auto-dhvt/internal/captcha"
	"auto-dhvt/internal/manager"
	"auto-dhvt/internal/model"
	"auto-dhvt/internal/notify"
	"auto-dhvt/internal/store"
)

const AppVersion = "v1.0.1-beta"

// App nối tầng Store, Manager đa tab và tầng Web HTTP/SSE QLTK.
type App struct {
	store    *store.Store
	mgr      *manager.Manager
	telegram *notify.TelegramClient
	onQuit   func()

	sseMu   sync.Mutex
	sseSubs map[chan struct{}]struct{}
}

// BootstrapPayload toàn bộ dữ liệu giao diện Web QLTK cần lúc tải trang và khi SSE đẩy cập nhật.
type BootstrapPayload struct {
	AppVersion string                    `json:"app_version"`
	Summary    model.DashboardSummary    `json:"summary"`
	Rows       []model.AccountRow        `json:"rows"`
	Settings   model.Settings            `json:"settings"`
	Servers    []model.ServerConfig      `json:"servers"`
	Proxies    []model.ProxyItem         `json:"proxies"`
	History    []model.DhvtHistoryRecord `json:"history"`
	Logs       []model.LogEntry          `json:"logs"`
}

func NewApp(st *store.Store, dataDir string, onQuit func()) *App {
	a := &App{
		store:    st,
		telegram: notify.NewTelegramClient(),
		onQuit:   onQuit,
		sseSubs:  make(map[chan struct{}]struct{}),
	}
	a.mgr = manager.New(st, dataDir, a.BroadcastStateChange)
	return a
}

func (a *App) Start() error {
	return a.mgr.Start()
}

func (a *App) Shutdown() {
	a.mgr.Shutdown()
}

func (a *App) Bootstrap() BootstrapPayload {
	return BootstrapPayload{
		AppVersion: AppVersion,
		Summary:    a.mgr.GetSummary(),
		Rows:       a.mgr.GetRows(),
		Settings:   a.store.GetSettings(),
		Servers:    a.store.GetServers(),
		Proxies:    a.store.GetProxies(),
		History:    a.store.GetHistory(300),
		Logs:       a.mgr.GetLogs(250),
	}
}

func (a *App) SubscribeSSE() chan struct{} {
	ch := make(chan struct{}, 1)
	a.sseMu.Lock()
	a.sseSubs[ch] = struct{}{}
	a.sseMu.Unlock()
	return ch
}

func (a *App) UnsubscribeSSE(ch chan struct{}) {
	a.sseMu.Lock()
	delete(a.sseSubs, ch)
	a.sseMu.Unlock()
}

func (a *App) BroadcastStateChange() {
	a.sseMu.Lock()
	for ch := range a.sseSubs {
		select {
		case ch <- struct{}{}:
		default:
		}
	}
	a.sseMu.Unlock()
}

func (a *App) TestTelegram(token, chatID string) error {
	msg := notify.FormatAlert("TEST", "Kiểm tra kết nối Telegram", fmt.Sprintf("MOD X · Auto ĐHVT %s kết nối thành công!", AppVersion))
	return a.telegram.Send(token, chatID, "", 0, msg)
}

func (a *App) CheckCaptchaKey(rawURL, apiKey string) captcha.CheckResult {
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	return captcha.CheckKey(ctx, rawURL, apiKey)
}
