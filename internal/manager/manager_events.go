package manager

import (
	"fmt"
	"strings"
	"time"

	"auto-dhvt/internal/desktop"
	"auto-dhvt/internal/model"
	"auto-dhvt/internal/notify"
	"auto-dhvt/internal/socket"
)

func (m *Manager) canAcceptHello(accountID, _ string, _ int, sig string) bool {
	if sig != "" && sig != ComputeSessionSig(accountID) {
		return false
	}
	m.mu.RLock()
	desired := m.desiredRun[accountID]
	m.mu.RUnlock()
	return desired
}

func (m *Manager) onHello(accountID, username string, pid int, _ string) {
	m.mu.Lock()
	if !m.desiredRun[accountID] {
		m.mu.Unlock()
		_ = m.hub.Send(accountID, socket.ServerCmd{Cmd: "exit", Data: map[string]string{"reason": "not_desired"}})
		return
	}
	rt := m.runtimes[accountID]
	if rt == nil {
		rt = &model.AccountRuntime{AccountID: accountID}
		m.runtimes[accountID] = rt
	}
	rt.Running = true
	rt.Connected = true
	if pid > 0 && !rt.Headless {
		rt.PID = pid
		if rt.HWND == 0 {
			rt.HWND = desktop.FindMainWindowByPID(pid)
		}
	}
	hwndForTitle := rt.HWND
	titleForWindow := rt.WindowTitle
	isVisibleTab := !rt.Headless
	rt.LastHeartbeat = model.NowMs()
	rt.StatusText = "Đã kết nối IPC"
	m.restarts[accountID] = 0
	m.mu.Unlock()

	if isVisibleTab && hwndForTitle != 0 && titleForWindow != "" {
		desktop.SetWindowTitle(hwndForTitle, titleForWindow)
	}

	// Đẩy ngay config + vai trò ĐHVT cho acc
	if acc, ok := m.store.GetAccountWithPassword(accountID); ok {
		cfg := m.store.GetSettings()
		_ = m.hub.Send(accountID, socket.ServerCmd{
			Cmd: "config_sync",
			Data: map[string]interface{}{
				"server":    acc.Server,
				"dhvt_role": model.NormalizeRole(acc.DhvtRole),
				"settings":  cfg,
			},
		})
	}
	m.addLog("info", accountID, username, "Client đã kết nối IPC")
	m.notifyUI()
}

func (m *Manager) onTelemetry(accountID string, t socket.TelemetryPayload) {
	m.mu.Lock()
	if !m.desiredRun[accountID] {
		m.mu.Unlock()
		return
	}
	rt := m.runtimes[accountID]
	if rt == nil || !rt.Running {
		m.mu.Unlock()
		return
	}
	rt.Connected = true
	rt.CharID = t.CharID
	rt.CharName = t.CharName
	rt.Gender = t.Gender
	rt.Power = t.Power
	rt.Gold = t.Gold
	rt.MapID = t.MapID
	rt.MapName = t.MapName
	rt.ZoneID = t.ZoneID
	rt.CX = t.CX
	rt.CY = t.CY
	rt.HP = t.HP
	rt.HPMax = t.HPMax
	rt.MP = t.MP
	rt.MPMax = t.MPMax
	rt.TaskID = t.TaskID
	rt.TaskIndex = t.TaskIndex
	rt.TaskCount = t.TaskCount
	rt.TaskSub = t.TaskSub
	if strings.TrimSpace(t.DhvtRole) != "" {
		rt.DhvtRole = model.NormalizeRole(t.DhvtRole)
	}
	rt.TournamentType = t.TournamentType
	rt.RegisteredSlot = t.RegisteredSlot
	rt.Round = t.Round
	rt.Wins = t.Wins
	rt.Losses = t.Losses
	rt.ChampionToday = t.ChampionToday
	rt.InRing = t.InRing
	rt.FSMState = t.FSMState
	if strings.TrimSpace(t.StatusText) != "" {
		rt.StatusText = t.StatusText
	}
	rt.Paused = t.Paused
	rt.BlackScreen = t.BlackScreen
	if strings.TrimSpace(t.ActiveProxy) != "" {
		rt.ActiveProxy = t.ActiveProxy
	}
	rt.LastHeartbeat = model.NowMs()
	m.mu.Unlock()
	if t.CharID > 0 || t.Power > 0 || t.TaskID > 0 {
		m.store.UpdateAccountCharStats(accountID, t.CharID, t.CharName, t.Power, t.TaskID, t.TaskIndex, t.TaskCount)
	}
	m.notifyUI()
}

func (m *Manager) onDhvtEvent(accountID string, r socket.DhvtEventPayload) {
	acc, ok := m.store.RecordDhvtEvent(
		accountID, r.CharID, r.CharName,
		r.Kind, r.Slot, r.TournamentType, r.Round, r.Wins, r.Losses, r.Message,
	)
	username := acc.Username
	if !ok {
		username = accountID
	}
	lvl := "info"
	switch r.Kind {
	case "registered", "round_win", "champion", "task20_done":
		lvl = "ok"
	case "register_failed", "round_loss":
		lvl = "warn"
	}
	msg := strings.TrimSpace(r.Message)
	if msg == "" {
		msg = fmt.Sprintf("ĐHVT [%s] vòng %d (%dW/%dL)", r.Kind, r.Round, r.Wins, r.Losses)
	}
	m.addLog(lvl, accountID, username, msg)
	m.notifyUI()
}

func (m *Manager) onAccountDone(accountID string, d socket.AccountDonePayload) {
	note := strings.TrimSpace(d.Message)
	if note == "" {
		note = fmt.Sprintf("Hoàn tất ĐHVT (%d thắng · %d thua · %s)", d.Wins, d.Losses, d.Reason)
	}
	m.store.MarkAccountDone(accountID, d.CharID, d.CharName, d.Reason, note)

	acc, _ := m.store.GetAccountWithPassword(accountID)
	cfg := m.store.GetSettings()
	m.addLog("ok", accountID, acc.Username, "Hoàn tất ĐHVT — "+note)

	if cfg.AutoStopWhenDone {
		go func(aid, doneNote string) {
			time.Sleep(450 * time.Millisecond)
			m.StopAccount(aid, doneNote)
		}(accountID, note)
	} else {
		m.mu.Lock()
		if rt := m.runtimes[accountID]; rt != nil {
			rt.FSMState = "Done"
			rt.StatusText = note
		}
		m.mu.Unlock()
		m.notifyUI()
	}
}

func (m *Manager) onEvent(accountID string, e socket.EventPayload) {
	acc, _ := m.store.GetAccountWithPassword(accountID)
	m.mu.Lock()
	if rt := m.runtimes[accountID]; rt != nil && m.desiredRun[accountID] {
		rt.LastHeartbeat = model.NowMs()
		if strings.TrimSpace(e.Message) != "" {
			rt.StatusText = e.Message
		}
		if e.Kind == "fatal_error" {
			rt.LastError = e.Message
		}
	}
	m.mu.Unlock()

	switch e.Kind {
	case "fatal_error":
		m.mu.Lock()
		m.batchFailRounds[accountID] = maxBatchFailRounds
		m.mu.Unlock()
		m.store.SetAccountStatusNote(accountID, "Lỗi đăng nhập: "+e.Message)
		m.addLog("err", accountID, acc.Username, "Lỗi dừng acc: "+e.Message)
		go m.StopAccount(accountID, "Lỗi: "+e.Message)
	case "stuck", "server_maintenance":
		m.addLog("warn", accountID, acc.Username, e.Message)
	default:
		if strings.TrimSpace(e.Message) != "" && e.Kind != "login_heartbeat" {
			m.addLog("info", accountID, acc.Username, e.Message)
		}
	}
	m.notifyUI()
}

func (m *Manager) onCaptcha(accountID string, req socket.CaptchaPayload) {
	m.handleCaptcha(accountID, req)
}

func (m *Manager) onDisconnect(accountID string) {
	m.mu.Lock()
	if rt := m.runtimes[accountID]; rt != nil {
		rt.Connected = false
		if !m.desiredRun[accountID] {
			rt.Running = false
		}
	}
	m.mu.Unlock()
	m.notifyUI()
}

func (m *Manager) onSwarmSessionStopped(accountID, reason string) {
	m.mu.Lock()
	wasDesired := m.desiredRun[accountID]
	m.desiredRun[accountID] = false
	if rt := m.runtimes[accountID]; rt != nil && rt.Headless {
		rt.Running = false
		rt.Connected = false
		rt.PID = 0
		if strings.TrimSpace(reason) != "" {
			rt.StatusText = reason
		}
	}
	completedCleanly := strings.HasPrefix(strings.TrimSpace(reason), "Completed(")
	fatalAuth := strings.HasPrefix(strings.TrimSpace(reason), "FatalAuth(")
	if fatalAuth {
		m.batchFailRounds[accountID] = maxBatchFailRounds
	} else if wasDesired && !completedCleanly {
		m.batchFailRounds[accountID]++
		cd := model.NowMs() + 15_000
		if cd > m.batchCooldownUntil[accountID] {
			m.batchCooldownUntil[accountID] = cd
		}
	}
	m.mu.Unlock()
	if fatalAuth && strings.TrimSpace(reason) != "" {
		m.store.SetAccountStatusNote(accountID, "Lỗi đăng nhập: "+reason)
	}
	if wasDesired && strings.TrimSpace(reason) != "" {
		acc, _ := m.store.GetAccountWithPassword(accountID)
		m.addLog("warn", accountID, acc.Username, "Phiên ẩn dừng: "+reason)
	}
	m.wakeBatch()
	m.notifyUI()
}

func (m *Manager) onSwarmCrash(reason string) {
	m.mu.Lock()
	var affected []string
	for id, rt := range m.runtimes {
		if rt.Running && rt.Headless {
			rt.Running = false
			rt.Connected = false
			rt.PID = 0
			rt.StatusText = reason
			m.desiredRun[id] = false
			affected = append(affected, id)
		}
	}
	m.mu.Unlock()
	if len(affected) > 0 {
		m.addLog("err", "", "", fmt.Sprintf("%s (ảnh hưởng %d acc ẩn)", reason, len(affected)))
		m.wakeBatch()
		m.notifyUI()
	}
}

func (m *Manager) supervisorLoop() {
	tk := time.NewTicker(3 * time.Second)
	defer tk.Stop()
	for {
		select {
		case <-m.ctx.Done():
			return
		case <-tk.C:
			m.sweepRuntimes()
		}
	}
}

func (m *Manager) sweepRuntimes() {
	cfg := m.store.GetSettings()
	lagMs := int64(cfg.CheckLagSec) * 1000
	now := model.NowMs()

	var deadIDs []string
	var stuckIDs []string
	changed := false

	m.mu.Lock()
	for id, rt := range m.runtimes {
		if !rt.Running {
			continue
		}
		if rt.Headless {
			if !m.swarm.IsAlive() {
				deadIDs = append(deadIDs, id)
				continue
			}
			if !rt.Connected && now-rt.StartedAt > 25_000 {
				stuckIDs = append(stuckIDs, id)
				continue
			}
		} else {
			if rt.PID > 0 && !desktop.IsProcessAlive(rt.PID) {
				deadIDs = append(deadIDs, id)
				continue
			}
			if rt.PID > 0 {
				ram := desktop.GetProcessMemoryMB(rt.PID)
				if ram != rt.RamMB {
					rt.RamMB = ram
					changed = true
				}
				if rt.HWND == 0 {
					rt.HWND = desktop.FindMainWindowByPID(rt.PID)
					if rt.HWND != 0 && rt.WindowTitle != "" {
						desktop.SetWindowTitle(rt.HWND, rt.WindowTitle)
					}
				}
			}
		}
		if lagMs > 0 && rt.LastHeartbeat > 0 && now-rt.LastHeartbeat > lagMs {
			stuckIDs = append(stuckIDs, id)
		}
	}
	m.mu.Unlock()

	for _, id := range deadIDs {
		m.rotateStickySessionForAccount(id)
		m.StopAccount(id, "Tiến trình đã thoát")
	}
	for _, id := range stuckIDs {
		m.rotateStickySessionForAccount(id)
		acc, _ := m.store.GetAccountWithPassword(id)
		m.addLog("warn", id, acc.Username, fmt.Sprintf("Không có nhịp phản hồi quá %ds — tự tắt & xoay phiên proxy", cfg.CheckLagSec))
		m.StopAccount(id, "Timeout không phản hồi")
	}
	if changed {
		m.notifyUI()
	}
}

func (m *Manager) batchLoop() {
	tk := time.NewTicker(1500 * time.Millisecond)
	defer tk.Stop()
	for {
		select {
		case <-m.ctx.Done():
			return
		case <-m.batchWake:
			m.tickBatch()
		case <-tk.C:
			m.tickBatch()
		}
	}
}

func (m *Manager) tickBatch() {
	now := model.NowMs()
	cfg := m.store.GetSettings()
	accs := m.store.GetAccounts()
	accByID := make(map[string]model.Account, len(accs))
	for _, a := range accs {
		accByID[a.ID] = a
	}

	m.mu.RLock()
	running := m.batchRunning
	headless := m.batchHeadless
	activeCount := 0
	runningByIP := make(map[string]int)
	runningMap := make(map[string]bool, len(m.runtimes))
	for id, rt := range m.runtimes {
		if rt.Running {
			activeCount++
			runningMap[id] = true
			if a, ok := accByID[id]; ok {
				bkt := m.ipBucketForBatch(a, cfg)
				runningByIP[bkt]++
			}
		}
	}
	cooldownSnap := make(map[string]int64, len(m.batchCooldownUntil))
	for id, until := range m.batchCooldownUntil {
		cooldownSnap[id] = until
	}
	failRoundsSnap := make(map[string]int, len(m.batchFailRounds))
	for id, cnt := range m.batchFailRounds {
		failRoundsSnap[id] = cnt
	}
	m.mu.RUnlock()
	if !running {
		return
	}

	maxPerIP := cfg.MaxAccPerProxy
	if maxPerIP <= 0 {
		maxPerIP = 5
	}
	homeCap := maxHomeConcurrent
	if maxPerIP < homeCap {
		homeCap = maxPerIP
	}

	var nextIDs []string
	pendingTotal := 0
	queuedByIP := make(map[string]int)
	for _, a := range accs {
		if !a.Enabled || a.DhvtDone {
			continue
		}
		if failRoundsSnap[a.ID] >= maxBatchFailRounds {
			continue
		}
		pendingTotal++
		if runningMap[a.ID] {
			continue
		}
		if until := cooldownSnap[a.ID]; until > now {
			continue
		}
		if activeCount+len(nextIDs) >= cfg.MaxTabs {
			continue
		}
		bkt := m.ipBucketForBatch(a, cfg)
		if bkt == "home" {
			if runningByIP[bkt]+queuedByIP[bkt] >= homeCap {
				continue
			}
		} else if !strings.HasPrefix(bkt, "sticky:") {
			if runningByIP[bkt]+queuedByIP[bkt] >= maxPerIP {
				continue
			}
		}
		queuedByIP[bkt]++
		nextIDs = append(nextIDs, a.ID)
	}

	if pendingTotal == 0 && activeCount == 0 {
		m.mu.Lock()
		m.batchRunning = false
		m.mu.Unlock()
		sum := m.GetSummary()
		doneMsg := fmt.Sprintf("Hoàn tất Batch ĐHVT (%s): %d thắng · %d thua (%d/%d acc xong)",
			model.TournamentNamesText(cfg.SelectedTournamentTypes()), sum.TotalWins, sum.TotalLosses, sum.DoneAccounts, sum.TotalAccounts)
		m.addLog("ok", "", "", doneMsg)
		if cfg.TelegramEnabled && cfg.TelegramToken != "" && cfg.TelegramChatID != "" {
			go func(tok, chat, txt string) {
				_ = m.telegram.Send(tok, chat, "", 0, notify.FormatAlert("DONE", "Auto ĐHVT hoàn tất", txt))
			}(cfg.TelegramToken, cfg.TelegramChatID, doneMsg)
		}
		m.notifyUI()
		return
	}

	for i, id := range nextIDs {
		m.mu.RLock()
		still := m.batchRunning
		m.mu.RUnlock()
		if !still {
			return
		}
		h := headless
		if err := m.StartAccount(id, &h); err != nil {
			m.mu.Lock()
			m.batchCooldownUntil[id] = model.NowMs() + 15_000
			m.mu.Unlock()
			m.addLog("warn", id, "", "Bỏ qua trong batch: "+err.Error())
		}
		if i+1 < len(nextIDs) {
			select {
			case <-m.ctx.Done():
				return
			case <-time.After(time.Duration(cfg.StaggerMs) * time.Millisecond):
			}
		}
	}
}
