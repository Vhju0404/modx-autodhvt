package main

import (
	"embed"
	"encoding/json"
	"fmt"
	"io/fs"
	"net/http"
	"strings"
	"time"

	"auto-dhvt/internal/model"
)

//go:embed all:frontend
var frontendFS embed.FS

func writeJSON(w http.ResponseWriter, status int, v interface{}) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.Header().Set("Cache-Control", "no-store")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}

func writeErr(w http.ResponseWriter, status int, msg string) {
	writeJSON(w, status, map[string]interface{}{"ok": false, "error": msg})
}

func (a *App) BuildHandler() http.Handler {
	mux := http.NewServeMux()

	mux.HandleFunc("/api/bootstrap", func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, http.StatusOK, a.Bootstrap())
	})

	mux.HandleFunc("/api/events", a.handleSSE)

	// --- Accounts ---
	mux.HandleFunc("/api/accounts/upsert", func(w http.ResponseWriter, r *http.Request) {
		var acc model.Account
		if err := json.NewDecoder(r.Body).Decode(&acc); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		saved, err := a.store.UpsertAccount(acc)
		if err != nil {
			writeErr(w, 400, err.Error())
			return
		}
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "account": saved})
	})

	mux.HandleFunc("/api/accounts/import", func(w http.ResponseWriter, r *http.Request) {
		var req ImportAccountsRequest
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		n, err := a.ImportAccounts(req)
		if err != nil {
			writeErr(w, 400, err.Error())
			return
		}
		writeJSON(w, 200, map[string]interface{}{"ok": true, "added": n})
	})

	mux.HandleFunc("/api/accounts/delete", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			IDs []string `json:"ids"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		for _, id := range req.IDs {
			a.mgr.StopAccount(id, "Đã xóa tài khoản")
		}
		n, err := a.store.DeleteAccounts(req.IDs)
		if err != nil {
			writeErr(w, 500, err.Error())
			return
		}
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "deleted": n})
	})

	mux.HandleFunc("/api/accounts/reset_progress", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			IDs []string `json:"ids"`
			All bool     `json:"all"`
		}
		_ = json.NewDecoder(r.Body).Decode(&req)
		n, err := a.store.ResetAccountProgress(req.IDs, req.All)
		if err != nil {
			writeErr(w, 500, err.Error())
			return
		}
		a.mgr.NotifyResetProgress(req.IDs, req.All)
		a.mgr.BroadcastConfig()
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "reset": n})
	})

	mux.HandleFunc("/api/accounts/set_role", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			IDs  []string `json:"ids"`
			Role string   `json:"role"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		n, err := a.store.SetAccountsRole(req.IDs, req.Role)
		if err != nil {
			writeErr(w, 500, err.Error())
			return
		}
		a.mgr.BroadcastConfig()
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "updated": n})
	})

	mux.HandleFunc("/api/accounts/start", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			IDs      []string `json:"ids"`
			Headless *bool    `json:"headless"`
			ForceNow bool     `json:"force_now"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		started := 0
		sleeping := 0
		var nextWakeLabel string
		var lastErr string
		if len(req.IDs) == 1 {
			stNow, slNow, lbl, err := a.mgr.ArmAccountOrStart(req.IDs[0], req.Headless, req.ForceNow)
			if err != nil {
				lastErr = err.Error()
			} else {
				if stNow {
					started = 1
				}
				if slNow {
					sleeping = 1
					nextWakeLabel = lbl
				}
			}
		} else if len(req.IDs) > 1 {
			// Mở/hẹn acc đầu ngay để kiểm tra lỗi tức thì, các acc kế giãn theo StaggerMs nếu cần mở ngay
			firstIdx := -1
			for idx, id := range req.IDs {
				stNow, slNow, lbl, err := a.mgr.ArmAccountOrStart(id, req.Headless, req.ForceNow)
				if err != nil {
					lastErr = err.Error()
				} else {
					if stNow {
						started++
					}
					if slNow {
						sleeping++
						if nextWakeLabel == "" {
							nextWakeLabel = lbl
						}
					}
					firstIdx = idx
					break
				}
			}
			if firstIdx >= 0 && firstIdx+1 < len(req.IDs) {
				rest := append([]string(nil), req.IDs[firstIdx+1:]...)
				stagger := a.store.GetSettings().StaggerMs
				if stagger < 800 {
					stagger = 800
				}
				hl := req.Headless
				force := req.ForceNow
				if sleeping > 0 && started == 0 {
					// Tất cả đang ngoài khung giờ -> hẹn giờ đồng bộ tức thì, không cần sleep stagger
					for _, id := range rest {
						stNow, slNow, lbl, err := a.mgr.ArmAccountOrStart(id, hl, force)
						if err != nil {
							lastErr = err.Error()
						} else {
							if stNow {
								started++
							}
							if slNow {
								sleeping++
								if nextWakeLabel == "" {
									nextWakeLabel = lbl
								}
							}
						}
					}
				} else {
					go func() {
						for _, id := range rest {
							time.Sleep(time.Duration(stagger) * time.Millisecond)
							_, _, _, _ = a.mgr.ArmAccountOrStart(id, hl, force)
						}
					}()
					started += len(rest)
				}
			}
		}
		if started == 0 && sleeping == 0 && lastErr != "" {
			writeErr(w, 400, lastErr)
			return
		}
		writeJSON(w, 200, map[string]interface{}{
			"ok": true, "started": started, "sleeping": sleeping, "next_wake_label": nextWakeLabel, "warning": lastErr,
		})
	})

	mux.HandleFunc("/api/accounts/stop", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			IDs []string `json:"ids"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		for _, id := range req.IDs {
			a.mgr.StopAccount(id, "Dừng thủ công")
		}
		writeJSON(w, 200, map[string]interface{}{"ok": true})
	})

	// --- Batch & Windows ---
	mux.HandleFunc("/api/batch/start", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			Headless bool `json:"headless"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		if err := a.mgr.StartBatch(req.Headless); err != nil {
			writeErr(w, 400, err.Error())
			return
		}
		writeJSON(w, 200, map[string]interface{}{"ok": true})
	})

	mux.HandleFunc("/api/batch/stop", func(w http.ResponseWriter, r *http.Request) {
		a.mgr.StopBatch()
		writeJSON(w, 200, map[string]interface{}{"ok": true})
	})

	mux.HandleFunc("/api/stop_all", func(w http.ResponseWriter, r *http.Request) {
		a.mgr.StopAll()
		writeJSON(w, 200, map[string]interface{}{"ok": true})
	})

	mux.HandleFunc("/api/windows/arrange", func(w http.ResponseWriter, r *http.Request) {
		n := a.mgr.ArrangeWindows()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "arranged": n})
	})

	// --- Settings ---
	mux.HandleFunc("/api/settings/save", func(w http.ResponseWriter, r *http.Request) {
		var cfg model.Settings
		if err := json.NewDecoder(r.Body).Decode(&cfg); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		saved, err := a.store.SaveSettings(cfg)
		if err != nil {
			writeErr(w, 500, err.Error())
			return
		}
		a.mgr.ApplyPrivacyMode(saved.PrivacyMode)
		a.mgr.ApplyWindowSize(saved.WindowWidth, saved.WindowHeight, saved.AutoArrangeWindows)
		a.mgr.BroadcastConfig()
		a.mgr.WakeBatch()
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "settings": saved})
	})

	// Đổi nhanh số luồng chạy song song trực tiếp trên Topbar (1-1 reg-up-vao-pt)
	mux.HandleFunc("/api/settings/max_tabs", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			MaxTabs int `json:"max_tabs"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		if req.MaxTabs < 1 {
			req.MaxTabs = 1
		}
		if req.MaxTabs > 2000 {
			req.MaxTabs = 2000
		}
		cfg := a.store.GetSettings()
		cfg.MaxTabs = req.MaxTabs
		saved, err := a.store.SaveSettings(cfg)
		if err != nil {
			writeErr(w, 500, err.Error())
			return
		}
		a.mgr.WakeBatch()
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "max_tabs": saved.MaxTabs, "settings": saved})
	})

	// Đổi nhanh kích thước cửa sổ C# trực tiếp trên Topbar và ép resize + xếp lưới ngay lập tức
	mux.HandleFunc("/api/settings/window_size", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			Width  int `json:"width"`
			Height int `json:"height"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		if req.Width < 160 {
			req.Width = 160
		}
		if req.Width > 1920 {
			req.Width = 1920
		}
		if req.Height < 120 {
			req.Height = 120
		}
		if req.Height > 1080 {
			req.Height = 1080
		}
		cfg := a.store.GetSettings()
		cfg.WindowWidth = req.Width
		cfg.WindowHeight = req.Height
		saved, err := a.store.SaveSettings(cfg)
		if err != nil {
			writeErr(w, 500, err.Error())
			return
		}
		resized := a.mgr.ApplyWindowSize(saved.WindowWidth, saved.WindowHeight, true)
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{
			"ok": true, "width": saved.WindowWidth, "height": saved.WindowHeight,
			"resized": resized, "settings": saved,
		})
	})

	// --- Proxies & Servers ---
	mux.HandleFunc("/api/proxies/import", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			RawText     string `json:"raw_text"`
			DefaultType string `json:"default_type"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		n, err := a.ImportProxies(req.RawText, req.DefaultType)
		if err != nil {
			writeErr(w, 400, err.Error())
			return
		}
		writeJSON(w, 200, map[string]interface{}{"ok": true, "added": n})
	})

	mux.HandleFunc("/api/proxies/check", func(w http.ResponseWriter, r *http.Request) {
		live, total, target := a.CheckAllProxies()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "live": live, "total": total, "target": target})
	})

	mux.HandleFunc("/api/proxies/delete", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			IDs []string `json:"ids"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		n, err := a.store.DeleteProxies(req.IDs)
		if err != nil {
			writeErr(w, 500, err.Error())
			return
		}
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "deleted": n})
	})

	mux.HandleFunc("/api/proxies/assign", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			AccountIDs  []string `json:"account_ids"`
			MaxPerProxy int      `json:"max_per_proxy"`
		}
		_ = json.NewDecoder(r.Body).Decode(&req)
		n, err := a.store.AssignProxiesRoundRobin(req.AccountIDs, req.MaxPerProxy)
		if err != nil {
			writeErr(w, 400, err.Error())
			return
		}
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "updated": n})
	})

	mux.HandleFunc("/api/servers/upsert", func(w http.ResponseWriter, r *http.Request) {
		var sv model.ServerConfig
		if err := json.NewDecoder(r.Body).Decode(&sv); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		saved, err := a.store.UpsertServer(sv)
		if err != nil {
			writeErr(w, 400, err.Error())
			return
		}
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true, "server": saved})
	})

	// --- History, Logs, Captcha, Telegram ---
	mux.HandleFunc("/api/history/clear", func(w http.ResponseWriter, r *http.Request) {
		if err := a.store.ClearHistory(); err != nil {
			writeErr(w, 500, err.Error())
			return
		}
		a.BroadcastStateChange()
		writeJSON(w, 200, map[string]interface{}{"ok": true})
	})

	mux.HandleFunc("/api/history/export.csv", func(w http.ResponseWriter, r *http.Request) {
		csvData := a.store.ExportHistoryCSV()
		w.Header().Set("Content-Type", "text/csv; charset=utf-8")
		w.Header().Set("Content-Disposition", `attachment; filename="lich_su_dhvt.csv"`)
		_, _ = w.Write(csvData)
	})

	mux.HandleFunc("/api/logs/clear", func(w http.ResponseWriter, r *http.Request) {
		a.mgr.ClearLogs()
		writeJSON(w, 200, map[string]interface{}{"ok": true})
	})

	mux.HandleFunc("/api/captcha/check", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			URL    string `json:"url"`
			APIKey string `json:"api_key"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		res := a.CheckCaptchaKey(req.URL, req.APIKey)
		writeJSON(w, 200, res)
	})

	mux.HandleFunc("/api/telegram/test", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			Token  string `json:"token"`
			ChatID string `json:"chat_id"`
		}
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeErr(w, 400, "JSON không hợp lệ")
			return
		}
		if err := a.TestTelegram(req.Token, req.ChatID); err != nil {
			writeErr(w, 400, err.Error())
			return
		}
		writeJSON(w, 200, map[string]interface{}{"ok": true})
	})

	mux.HandleFunc("/api/app/quit", func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, 200, map[string]interface{}{"ok": true})
		if a.onQuit != nil {
			go func() {
				time.Sleep(150 * time.Millisecond)
				a.onQuit()
			}()
		}
	})

	sub, err := fs.Sub(frontendFS, "frontend")
	if err == nil {
		fileSrv := http.FileServer(http.FS(sub))
		mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
			if strings.HasPrefix(r.URL.Path, "/api/") {
				writeErr(w, 404, "API không tồn tại")
				return
			}
			w.Header().Set("Cache-Control", "no-cache")
			fileSrv.ServeHTTP(w, r)
		})
	}
	return mux
}

func (a *App) handleSSE(w http.ResponseWriter, r *http.Request) {
	flusher, ok := w.(http.Flusher)
	if !ok {
		http.Error(w, "streaming unsupported", http.StatusInternalServerError)
		return
	}
	w.Header().Set("Content-Type", "text/event-stream; charset=utf-8")
	w.Header().Set("Cache-Control", "no-cache")
	w.Header().Set("Connection", "keep-alive")

	ch := a.SubscribeSSE()
	defer a.UnsubscribeSSE(ch)

	push := func() bool {
		b, err := json.Marshal(a.Bootstrap())
		if err != nil {
			return false
		}
		if _, err := fmt.Fprintf(w, "event: state\ndata: %s\n\n", b); err != nil {
			return false
		}
		flusher.Flush()
		return true
	}

	if !push() {
		return
	}
	tk := time.NewTicker(4 * time.Second)
	defer tk.Stop()
	for {
		select {
		case <-r.Context().Done():
			return
		case <-ch:
			if !push() {
				return
			}
		case <-tk.C:
			if _, err := fmt.Fprint(w, ": ping\n\n"); err != nil {
				return
			}
			flusher.Flush()
		}
	}
}
