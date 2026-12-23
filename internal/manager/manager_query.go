package manager

import (
	"fmt"

	"auto-dhvt/internal/desktop"
	"auto-dhvt/internal/model"
)

// ApplyWindowSize áp dụng ngay kích thước cửa sổ mới xuống toàn bộ tab C# đang mở.
func (m *Manager) ApplyWindowSize(w, h int, autoArrange bool) int {
	if w < 120 || h < 90 {
		return 0
	}
	if autoArrange {
		return m.ArrangeWindows()
	}
	m.mu.Lock()
	var hwnds []uintptr
	for _, rt := range m.runtimes {
		if !rt.Running || rt.Headless {
			continue
		}
		if rt.HWND == 0 && rt.PID > 0 {
			rt.HWND = desktop.FindMainWindowByPID(rt.PID)
		}
		if rt.HWND != 0 {
			hwnds = append(hwnds, rt.HWND)
		}
	}
	m.mu.Unlock()
	for _, hwnd := range hwnds {
		desktop.ResizeWindow(hwnd, w, h)
	}
	return len(hwnds)
}

func (m *Manager) aliasForAccount(accountID string) string {
	accs := m.store.GetAccounts()
	for i, a := range accs {
		if a.ID == accountID {
			return fmt.Sprintf("Acc #%02d", i+1)
		}
	}
	return "Acc ***"
}

func (m *Manager) windowTitleForAccount(acc model.Account, sv model.ServerConfig, privacy bool) string {
	name := acc.Username
	if privacy {
		name = m.aliasForAccount(acc.ID)
	}
	svName := sv.Name
	if svName == "" {
		svName = acc.Server
	}
	return fmt.Sprintf("MODX-DHVT | %s | %s", name, svName)
}

// ApplyPrivacyMode cập nhật ngay tiêu đề mọi cửa sổ game C# đang mở khi người dùng bật/tắt nút Che Tên.
func (m *Manager) ApplyPrivacyMode(on bool) {
	accs := m.store.GetAccounts()
	for _, a := range accs {
		sv, _ := m.store.ResolveServer(a.Server)
		newTitle := m.windowTitleForAccount(a, sv, on)

		m.mu.Lock()
		rt := m.runtimes[a.ID]
		var hwnd uintptr
		if rt != nil && rt.Running && !rt.Headless {
			rt.WindowTitle = newTitle
			if rt.HWND == 0 && rt.PID > 0 {
				rt.HWND = desktop.FindMainWindowByPID(rt.PID)
			}
			hwnd = rt.HWND
		}
		m.mu.Unlock()

		if hwnd != 0 {
			desktop.SetWindowTitle(hwnd, newTitle)
		}
	}
}

func (m *Manager) addLog(level, accountID, username, message string) {
	entry := model.LogEntry{
		Time:      model.NowVietnam().Format("15:04:05"),
		Level:     level,
		AccountID: accountID,
		Username:  username,
		Message:   message,
	}
	m.mu.Lock()
	m.logs = append(m.logs, entry)
	if len(m.logs) > maxLogs {
		m.logs = m.logs[len(m.logs)-maxLogs:]
	}
	m.mu.Unlock()
}

func (m *Manager) GetLogs(limit int) []model.LogEntry {
	m.mu.RLock()
	defer m.mu.RUnlock()
	if limit <= 0 || limit > len(m.logs) {
		limit = len(m.logs)
	}
	out := make([]model.LogEntry, limit)
	for i := 0; i < limit; i++ {
		out[i] = m.logs[len(m.logs)-1-i]
	}
	return out
}

func (m *Manager) ClearLogs() {
	m.mu.Lock()
	m.logs = nil
	m.mu.Unlock()
	m.notifyUI()
}

func (m *Manager) GetRows() []model.AccountRow {
	cfg := m.store.GetSettings()
	accs := m.store.GetAccounts()

	m.mu.RLock()
	defer m.mu.RUnlock()

	rows := make([]model.AccountRow, 0, len(accs))
	for _, a := range accs {
		var rt model.AccountRuntime
		if cur, ok := m.runtimes[a.ID]; ok && cur != nil {
			rt = *cur
		} else {
			rt = model.AccountRuntime{
				AccountID:      a.ID,
				CharID:         a.CharID,
				CharName:       a.CharName,
				Power:          a.Power,
				TaskID:         a.TaskID,
				TaskIndex:      a.TaskIndex,
				TaskCount:      a.TaskCount,
				DhvtRole:       model.NormalizeRole(a.DhvtRole),
				TournamentType: cfg.TournamentType,
				RegisteredSlot: a.RegisteredSlot,
				Wins:           a.TotalWins,
				Losses:         a.TotalLosses,
				Round:          a.TotalRounds,
				FSMState:       "Idle",
				StatusText:     a.LastStatusNote,
			}
		}
		rows = append(rows, model.AccountRow{
			Account: a,
			Runtime: rt,
		})
	}
	return rows
}

func (m *Manager) GetSummary() model.DashboardSummary {
	cfg := m.store.GetSettings()
	rows := m.GetRows()
	now := model.NowVietnam()
	selectedTypes := cfg.SelectedTournamentTypes()
	curSlot := ""
	if activeT, ok := model.ActiveTournamentForHour(selectedTypes, now.Hour()); ok {
		curSlot = model.CurrentSlotKey(now, activeT)
	}

	m.mu.RLock()
	batchRunning := m.batchRunning
	batchHeadless := m.batchHeadless
	m.mu.RUnlock()

	sum := model.DashboardSummary{
		TotalAccounts: len(rows),
		Schedule:      model.ComputeScheduleInfoMulti(selectedTypes, now),
		BatchRunning:  batchRunning,
		BatchHeadless: batchHeadless,
	}
	for _, row := range rows {
		if model.NormalizeRole(row.Account.DhvtRole) == model.RoleFeeder {
			sum.FeederCount++
		} else {
			sum.FighterCount++
		}
		if row.Runtime.Running {
			sum.RunningAccounts++
		}
		if row.Runtime.Sleeping {
			sum.SleepingAccounts++
		}
		if row.Runtime.Connected {
			sum.OnlineAccounts++
		}
		if row.Runtime.InRing {
			sum.InRingAccounts++
		}
		if curSlot != "" && (row.Runtime.RegisteredSlot == curSlot || row.Account.RegisteredSlot == curSlot) {
			sum.RegisteredNow++
		}
		if row.Account.DhvtDone {
			sum.DoneAccounts++
		}
		sum.TotalWins += row.Account.TotalWins
		sum.TotalLosses += row.Account.TotalLosses
	}
	if m.swarm != nil && m.swarm.IsAlive() {
		sum.SwarmRunning = true
		sum.SwarmPID = m.swarm.PID()
		sum.SwarmRamMB = desktop.GetProcessMemoryMB(sum.SwarmPID)
	}
	return sum
}
