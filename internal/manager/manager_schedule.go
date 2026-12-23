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

const (
	lossSleepGraceMs = int64(3500)
	slotSleepGraceMs = int64(1500)
)

func (m *Manager) currentTimeVN() time.Time {
	if m.nowFn != nil {
		return m.nowFn().In(model.VietnamZone)
	}
	return model.NowVietnam()
}

// ForceStartAccount bật acc ngay lập tức bất kể ngoài khung lịch (dùng khi bấm "Bật ngay" hoặc tắt hẹn giờ).
func (m *Manager) ForceStartAccount(accountID string, headlessOverride *bool) error {
	m.mu.Lock()
	m.manualOverride[accountID] = true
	delete(m.batchSkipped, accountID)
	delete(m.fatalBlocked, accountID)
	delete(m.sleepGraceUntil, accountID)
	delete(m.sleepGraceReason, accountID)
	m.mu.Unlock()
	return m.StartAccount(accountID, headlessOverride)
}

// ArmAccountOrStart hẹn giờ ON/OFF cho 1 tài khoản (hoặc bật ngay nếu đang trong khung đăng ký / đã tắt AutoSchedule).
// Trả về (startedNow, sleepingNow, nextWakeLabel, err).
func (m *Manager) ArmAccountOrStart(accountID string, headlessOverride *bool, forceNow bool) (bool, bool, string, error) {
	acc, ok := m.store.GetAccountWithPassword(accountID)
	if !ok {
		return false, false, "", fmt.Errorf("không tìm thấy tài khoản")
	}
	cfg := m.store.GetSettings()
	headless := cfg.Headless
	if headlessOverride != nil {
		headless = *headlessOverride
	}

	if forceNow || !cfg.AutoScheduleEnabled {
		if err := m.ForceStartAccount(accountID, &headless); err != nil {
			return false, false, "", err
		}
		return true, false, "", nil
	}

	// Kiểm tra sẵn server & proxy (fail-closed) trước khi hẹn giờ để báo lỗi ngay nếu thiếu/die proxy
	if _, ok := m.store.ResolveServer(acc.Server); !ok {
		return false, false, "", fmt.Errorf("không tìm thấy máy chủ %s", acc.Server)
	}
	if _, _, _, _, err := m.resolveProxyForAccount(acc); err != nil {
		return false, false, "", err
	}

	now := m.currentTimeVN()
	m.mu.Lock()
	m.scheduled[accountID] = true
	m.scheduledHeadless[accountID] = headless
	delete(m.manualOverride, accountID)
	delete(m.batchSkipped, accountID)
	delete(m.fatalBlocked, accountID)
	delete(m.sleepGraceUntil, accountID)
	delete(m.sleepGraceReason, accountID)
	m.batchFailRounds[accountID] = 0
	m.batchCooldownUntil[accountID] = 0
	rt := m.runtimes[accountID]
	liveReg := ""
	inRing := false
	isRun := false
	if rt != nil {
		liveReg = rt.RegisteredSlot
		inRing = rt.InRing
		isRun = rt.Running
	}
	m.mu.Unlock()

	dec := model.EvaluateAccountSchedule(cfg, acc, liveReg, inRing, isRun, now)
	if dec.ShouldBeOnline {
		if isRun {
			return true, false, "", nil
		}
		if err := m.launchScheduledAccount(accountID, headless); err != nil {
			return false, false, "", err
		}
		return true, false, "", nil
	}

	// Ngoài khung đăng ký -> đưa ngay về trạng thái ngủ hẹn giờ (OFF, không tốn time on)
	m.setAccountSleeping(accountID, acc, headless, dec, false)
	m.addLog("info", accountID, acc.Username, "Đã hẹn giờ ON/OFF — "+dec.Reason)
	m.notifyUI()
	return false, true, dec.NextWakeLabel, nil
}

// stopSessionKeepSchedule tắt tiến trình lỗi/treo nhưng GIỮ nguyên trạng thái hẹn giờ để tự mở lại trong khung.
func (m *Manager) stopSessionKeepSchedule(accountID, reason string) {
	m.mu.Lock()
	m.desiredRun[accountID] = false
	m.sessionGen[accountID]++
	rt := m.runtimes[accountID]
	var pid int
	var headless bool
	if rt != nil {
		pid = rt.PID
		headless = rt.Headless
		rt.Running = false
		rt.Connected = false
		rt.Paused = false
		rt.PID = 0
		rt.HWND = 0
		rt.FSMState = "Reconnect"
		if strings.TrimSpace(reason) != "" {
			rt.StatusText = reason
		}
	}
	m.mu.Unlock()

	_ = m.hub.Send(accountID, socket.ServerCmd{Cmd: "exit", Data: map[string]string{"reason": reason}})
	if headless {
		m.swarm.StopSession(accountID)
	} else if pid > 0 {
		go func(targetPID int) {
			time.Sleep(350 * time.Millisecond)
			if desktop.IsProcessAlive(targetPID) {
				_ = desktop.KillProcess(targetPID)
			}
		}(pid)
	}
	m.wakeBatch()
	m.notifyUI()
}

// StopAccountForSleep tắt tiến trình game nhưng GIỮ nguyên trạng thái hẹn giờ để tự bật lại đúng khung tiếp theo.
func (m *Manager) StopAccountForSleep(accountID string, dec model.SlotDecision, logReason string) {
	acc, _ := m.store.GetAccountWithPassword(accountID)

	m.mu.Lock()
	m.desiredRun[accountID] = false
	m.sessionGen[accountID]++
	delete(m.sleepGraceUntil, accountID)
	delete(m.sleepGraceReason, accountID)
	rt := m.runtimes[accountID]
	var pid int
	var headless bool
	if rt != nil {
		pid = rt.PID
		headless = rt.Headless
		rt.Running = false
		rt.Connected = false
		rt.Paused = false
		rt.InRing = false
		rt.PID = 0
		rt.HWND = 0
		rt.Scheduled = true
		rt.Sleeping = true
		rt.FSMState = "Sleeping"
		rt.StatusText = dec.Reason
		if !dec.NextWakeAt.IsZero() {
			rt.NextWakeAt = dec.NextWakeAt.UnixMilli()
			rt.NextWakeSlot = dec.NextWakeLabel
		} else {
			rt.NextWakeAt = 0
			rt.NextWakeSlot = ""
		}
	}
	m.mu.Unlock()

	_ = m.hub.Send(accountID, socket.ServerCmd{Cmd: "exit", Data: map[string]string{"reason": "schedule_sleep"}})
	if headless {
		m.swarm.StopSession(accountID)
	} else if pid > 0 {
		go func(targetPID int) {
			time.Sleep(350 * time.Millisecond)
			if desktop.IsProcessAlive(targetPID) {
				_ = desktop.KillProcess(targetPID)
			}
		}(pid)
	}

	prefix := "Tự tắt acc (tiết kiệm time on)"
	if strings.TrimSpace(logReason) != "" {
		prefix = logReason + " → tự tắt acc"
	}
	m.addLog("ok", accountID, acc.Username, prefix+" · "+dec.Reason)
	m.notifyUI()
}

func (m *Manager) setAccountSleeping(accountID string, acc model.Account, headless bool, dec model.SlotDecision, onlyIfChanged bool) bool {
	nextAt := int64(0)
	if !dec.NextWakeAt.IsZero() {
		nextAt = dec.NextWakeAt.UnixMilli()
	}
	m.mu.Lock()
	defer m.mu.Unlock()
	rt := m.runtimes[accountID]
	if rt == nil {
		rt = &model.AccountRuntime{
			AccountID:      accountID,
			Headless:       headless,
			CharID:         acc.CharID,
			CharName:       acc.CharName,
			Power:          acc.Power,
			TaskID:         acc.TaskID,
			TaskIndex:      acc.TaskIndex,
			TaskCount:      acc.TaskCount,
			DhvtRole:       model.NormalizeRole(acc.DhvtRole),
			RegisteredSlot: acc.RegisteredSlot,
			Wins:           acc.TotalWins,
			Losses:         acc.TotalLosses,
			Round:          acc.TotalRounds,
		}
		m.runtimes[accountID] = rt
	}
	if onlyIfChanged && rt.Sleeping && rt.Scheduled && rt.NextWakeAt == nextAt && rt.NextWakeSlot == dec.NextWakeLabel && rt.StatusText == dec.Reason {
		return false
	}
	rt.Running = false
	rt.Connected = false
	rt.Headless = headless
	rt.Scheduled = true
	rt.Sleeping = true
	rt.FSMState = "Sleeping"
	rt.NextWakeAt = nextAt
	rt.NextWakeSlot = dec.NextWakeLabel
	rt.StatusText = dec.Reason
	return true
}

// onSlotTerminalEvent đặt grace ngắn sau khi acc thua / vô địch / lỗi ĐK / hết khung rồi tự tắt acc đi ngủ hẹn khung sau.
func (m *Manager) onSlotTerminalEvent(accountID, kind, slot string, tType int) {
	switch kind {
	case "round_loss", "champion", "register_failed", "slot_closed":
	default:
		return
	}
	cfg := m.store.GetSettings()
	if !cfg.AutoScheduleEnabled {
		return
	}
	if kind == "round_loss" && cfg.AfterLossMode == model.AfterLossStop {
		// Chờ client bắn account_done(lost_stop) để dừng hẳn, không ngủ hẹn khung sau
		return
	}

	nowMs := m.currentTimeVN().UnixMilli()
	grace := slotSleepGraceMs
	reason := "Hết khung " + model.TournamentName(tType)
	switch kind {
	case "round_loss":
		grace = lossSleepGraceMs
		reason = "Đã thua khung " + model.TournamentName(tType)
	case "champion":
		grace = lossSleepGraceMs
		reason = "Đã vô địch " + model.TournamentName(tType)
	case "register_failed":
		grace = slotSleepGraceMs
		reason = "Không ghi danh được " + model.TournamentName(tType)
	}

	m.mu.Lock()
	managed := (m.batchRunning && !m.batchSkipped[accountID]) || m.scheduled[accountID]
	if !managed || m.manualOverride[accountID] {
		m.mu.Unlock()
		return
	}
	// Luôn đánh dấu đã quản lý lịch để kể cả sau khi đổi chế độ vẫn rõ lý do
	if _, exists := m.sleepGraceUntil[accountID]; !exists {
		m.sleepGraceUntil[accountID] = nowMs + grace
		m.sleepGraceReason[accountID] = reason
	}
	m.mu.Unlock()

	if slot != "" {
		time.AfterFunc(time.Duration(grace+150)*time.Millisecond, m.wakeBatch)
	}
}

func (m *Manager) launchScheduledAccount(accountID string, headless bool) error {
	if m.launchOverride != nil {
		return m.launchOverride(accountID, headless)
	}
	h := headless
	return m.StartAccount(accountID, &h)
}

func (m *Manager) tickBatch() {
	nowVN := m.currentTimeVN()
	nowMs := nowVN.UnixMilli()
	cfg := m.store.GetSettings()
	accs := m.store.GetAccounts()
	accByID := make(map[string]model.Account, len(accs))
	for _, a := range accs {
		accByID[a.ID] = a
	}

	m.mu.Lock()
	batchRunning := m.batchRunning
	batchHeadless := m.batchHeadless
	hasAnyScheduled := len(m.scheduled) > 0
	if !batchRunning && !hasAnyScheduled {
		// Nếu người dùng vừa tắt AutoSchedule, dọn sạch cờ sleeping còn sót
		cleared := false
		for _, rt := range m.runtimes {
			if rt != nil && rt.Sleeping {
				rt.Sleeping = false
				rt.Scheduled = false
				rt.NextWakeAt = 0
				rt.NextWakeSlot = ""
				rt.FSMState = "Idle"
				cleared = true
			}
		}
		m.mu.Unlock()
		if cleared {
			m.notifyUI()
		}
		return
	}

	type runtimeSnap struct {
		running    bool
		headless   bool
		inRing     bool
		regSlot    string
		sleeping   bool
		graceUntil int64
		graceWhy   string
		manual     bool
		fatal      bool
		failRounds int
		cooldown   int64
		lastSlot   string
		indivArm   bool
		indivHL    bool
		skipped    bool
	}
	snaps := make(map[string]runtimeSnap, len(accs))
	activeCount := 0
	runningByIP := make(map[string]int)
	for _, a := range accs {
		rt := m.runtimes[a.ID]
		s := runtimeSnap{
			graceUntil: m.sleepGraceUntil[a.ID],
			graceWhy:   m.sleepGraceReason[a.ID],
			manual:     m.manualOverride[a.ID],
			fatal:      m.fatalBlocked[a.ID],
			failRounds: m.batchFailRounds[a.ID],
			cooldown:   m.batchCooldownUntil[a.ID],
			lastSlot:   m.lastAttemptSlot[a.ID],
			indivArm:   m.scheduled[a.ID],
			indivHL:    m.scheduledHeadless[a.ID],
			skipped:    m.batchSkipped[a.ID],
		}
		if rt != nil {
			s.running = rt.Running
			s.headless = rt.Headless
			s.inRing = rt.InRing
			s.regSlot = rt.RegisteredSlot
			s.sleeping = rt.Sleeping
			if rt.Running {
				activeCount++
				bkt := m.ipBucketForBatch(a, cfg)
				runningByIP[bkt]++
			}
		}
		snaps[a.ID] = s
	}
	m.mu.Unlock()

	maxPerIP := cfg.MaxAccPerProxy
	if maxPerIP <= 0 {
		maxPerIP = 5
	}
	homeCap := maxHomeConcurrent
	if maxPerIP < homeCap {
		homeCap = maxPerIP
	}

	type launchTask struct {
		id       string
		headless bool
		slotKey  string
	}
	type sleepTask struct {
		id  string
		dec model.SlotDecision
		why string
	}

	var nextLaunches []launchTask
	var toSleep []sleepTask
	pendingBatch := 0
	uiDirty := false
	queuedByIP := make(map[string]int)

	for _, a := range accs {
		sn := snaps[a.ID]
		inBatch := batchRunning && a.Enabled && !a.DhvtDone && !sn.skipped
		inIndiv := sn.indivArm && !a.DhvtDone
		if !inBatch && !inIndiv {
			continue
		}
		if sn.fatal {
			continue
		}
		if inBatch {
			pendingBatch++
		}
		useHeadless := batchHeadless
		if inIndiv && !inBatch {
			useHeadless = sn.indivHL
		}

		// --- Chế độ Hẹn giờ Bật/Tắt theo khung ---
		if cfg.AutoScheduleEnabled && !sn.manual {
			dec := model.EvaluateAccountSchedule(cfg, a, sn.regSlot, sn.inRing, sn.running, nowVN)
			if sn.running {
				if !dec.ShouldBeOnline {
					if sn.graceUntil > nowMs {
						continue
					}
					toSleep = append(toSleep, sleepTask{id: a.ID, dec: dec, why: sn.graceWhy})
				}
				continue
			}

			// Đang OFF / Sleeping
			if !dec.ShouldBeOnline {
				if m.setAccountSleeping(a.ID, a, useHeadless, dec, true) {
					uiDirty = true
				}
				continue
			}

			// Đến giờ bật cho khung mới -> reset transient failRounds của khung cũ
			if dec.ActiveSlotKey != "" && sn.lastSlot != dec.ActiveSlotKey {
				m.mu.Lock()
				m.batchFailRounds[a.ID] = 0
				m.batchCooldownUntil[a.ID] = 0
				m.lastAttemptSlot[a.ID] = dec.ActiveSlotKey
				m.mu.Unlock()
				sn.failRounds = 0
				sn.cooldown = 0
			}
			if sn.failRounds >= maxBatchFailRounds || sn.cooldown > nowMs {
				continue
			}
			if activeCount+len(nextLaunches) >= cfg.MaxTabs {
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
			nextLaunches = append(nextLaunches, launchTask{id: a.ID, headless: useHeadless, slotKey: dec.ActiveSlotKey})
			continue
		}

		// --- Chế độ cổ điển treo 24/7 (AutoScheduleEnabled == false) ---
		if sn.sleeping {
			m.mu.Lock()
			if rt := m.runtimes[a.ID]; rt != nil && rt.Sleeping {
				rt.Sleeping = false
				rt.NextWakeAt = 0
				rt.NextWakeSlot = ""
				rt.FSMState = "Idle"
				rt.StatusText = "Đang chờ luồng mở..."
				uiDirty = true
			}
			m.mu.Unlock()
		}
		if sn.failRounds >= maxBatchFailRounds || sn.running || sn.cooldown > nowMs {
			continue
		}
		if activeCount+len(nextLaunches) >= cfg.MaxTabs {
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
		nextLaunches = append(nextLaunches, launchTask{id: a.ID, headless: useHeadless})
	}

	// 1. Tắt trước các acc hết khung / vừa thua để nhả slot & IP
	for _, st := range toSleep {
		m.StopAccountForSleep(st.id, st.dec, st.why)
	}

	// 2. Nếu Batch đã xong toàn bộ acc (không còn acc nào chạy hay chờ hẹn giờ)
	if batchRunning && pendingBatch == 0 && activeCount == 0 && len(toSleep) == 0 {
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

	if uiDirty {
		m.notifyUI()
	}

	// 3. Bật lần lượt các acc đến giờ theo StaggerMs
	for i, lt := range nextLaunches {
		m.mu.RLock()
		still := m.batchRunning || m.scheduled[lt.id]
		m.mu.RUnlock()
		if !still {
			continue
		}
		if err := m.launchScheduledAccount(lt.id, lt.headless); err != nil {
			m.mu.Lock()
			m.batchCooldownUntil[lt.id] = m.currentTimeVN().UnixMilli() + 15_000
			m.mu.Unlock()
			m.addLog("warn", lt.id, "", "Bỏ qua lượt mở: "+err.Error())
		}
		if i+1 < len(nextLaunches) {
			select {
			case <-m.ctx.Done():
				return
			case <-time.After(time.Duration(cfg.StaggerMs) * time.Millisecond):
			}
		}
	}
}
