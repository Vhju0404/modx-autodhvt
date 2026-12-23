package manager

import (
	"sync"
	"testing"
	"time"

	"auto-dhvt/internal/model"
	"auto-dhvt/internal/socket"
	"auto-dhvt/internal/store"
)

func testVN(y, m, d, h, min, sec int) time.Time {
	return time.Date(y, time.Month(m), d, h, min, sec, 0, model.VietnamZone)
}

func TestFull24hAutoScheduleWakeLossSleepRewakeAndPersistence(t *testing.T) {
	dir := t.TempDir()
	st, err := store.New(dir)
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	cfg := st.GetSettings()
	cfg.TournamentTypes = []int{4} // Ngoại hạng: 12h, 17h, 22h, 23h
	cfg.AutoScheduleEnabled = true
	cfg.WakeBeforeMin = 2
	cfg.StaggerMs = 200
	cfg.AfterLossMode = model.AfterLossNextSlot
	_, _ = st.SaveSettings(cfg)

	a1, _ := st.UpsertAccount(model.Account{Username: "fighter1", Password: "pw", Server: "super3", Enabled: true})
	a2, _ := st.UpsertAccount(model.Account{Username: "fighter2", Password: "pw", Server: "super3", Enabled: true})

	var clkMu sync.Mutex
	simNow := testVN(2026, 12, 24, 11, 40, 0)
	setNow := func(tm time.Time) {
		clkMu.Lock()
		simNow = tm
		clkMu.Unlock()
	}

	mgr := New(st, dir, nil)
	mgr.nowFn = func() time.Time {
		clkMu.Lock()
		defer clkMu.Unlock()
		return simNow
	}

	var launchedMu sync.Mutex
	launchCounts := make(map[string]int)
	mgr.launchOverride = func(accountID string, headless bool) error {
		launchedMu.Lock()
		launchCounts[accountID]++
		launchedMu.Unlock()
		mgr.mu.Lock()
		mgr.desiredRun[accountID] = true
		mgr.runtimes[accountID] = &model.AccountRuntime{
			AccountID: accountID,
			Running:   true,
			Headless:  headless,
			Connected: true,
			Scheduled: true,
			Sleeping:  false,
			FSMState:  "TravelMap52",
		}
		mgr.mu.Unlock()
		return nil
	}

	// 1. 11:40 bấm Chạy Batch -> cả 2 acc ngủ OFF hẹn 11:58 (0 tab mở!)
	if err := mgr.StartBatch(true); err != nil {
		t.Fatalf("StartBatch: %v", err)
	}
	mgr.tickBatch()
	sum := mgr.GetSummary()
	if sum.RunningAccounts != 0 || sum.SleepingAccounts != 2 {
		t.Fatalf("11:40 expected 0 running / 2 sleeping, got run=%d sleep=%d", sum.RunningAccounts, sum.SleepingAccounts)
	}

	// 2. 11:58:00 -> tự bật cả 2 acc!
	setNow(testVN(2026, 12, 24, 11, 58, 0))
	mgr.tickBatch()
	sum = mgr.GetSummary()
	if sum.RunningAccounts != 2 || sum.SleepingAccounts != 0 {
		t.Fatalf("11:58 expected 2 running / 0 sleeping, got run=%d sleep=%d", sum.RunningAccounts, sum.SleepingAccounts)
	}

	// 3. 12:02 cả 2 ghi danh thành công -> 12:28 vẫn giữ ON
	setNow(testVN(2026, 12, 24, 12, 2, 0))
	mgr.onDhvtEvent(a1.ID, socket.DhvtEventPayload{Kind: "registered", Slot: "2026-12-24@12#4", TournamentType: 4})
	mgr.onDhvtEvent(a2.ID, socket.DhvtEventPayload{Kind: "registered", Slot: "2026-12-24@12#4", TournamentType: 4})
	setNow(testVN(2026, 12, 24, 12, 28, 0))
	mgr.tickBatch()
	if mgr.GetSummary().RunningAccounts != 2 {
		t.Fatalf("12:28 registered accounts must remain ON")
	}

	// 4. 12:31:00 Acc 1 THUA vòng 1, Acc 2 THẮNG vòng 1
	setNow(testVN(2026, 12, 24, 12, 31, 0))
	mgr.onDhvtEvent(a1.ID, socket.DhvtEventPayload{Kind: "round_loss", Slot: "2026-12-24@12#4", TournamentType: 4, Round: 1, Losses: 1})
	mgr.onDhvtEvent(a2.ID, socket.DhvtEventPayload{Kind: "round_win", Slot: "2026-12-24@12#4", TournamentType: 4, Round: 1, Wins: 1})

	// 12:31:02 (trong grace 3.5s) -> Acc 1 chưa tắt để kịp gửi hồi sinh / check NV20
	setNow(testVN(2026, 12, 24, 12, 31, 2))
	mgr.tickBatch()
	if mgr.GetSummary().RunningAccounts != 2 {
		t.Fatalf("during 3.5s loss grace Acc 1 should still be running")
	}

	// 12:31:04 (hết grace) -> Acc 1 TẮT NGAY ngủ hẹn 16:58, Acc 2 VẪN ON đánh tiếp!
	setNow(testVN(2026, 12, 24, 12, 31, 4))
	mgr.tickBatch()
	sum = mgr.GetSummary()
	if sum.RunningAccounts != 1 || sum.SleepingAccounts != 1 {
		t.Fatalf("after grace expected 1 running (a2) / 1 sleeping (a1), got run=%d sleep=%d", sum.RunningAccounts, sum.SleepingAccounts)
	}
	rows := mgr.GetRows()
	if !rows[0].Runtime.Sleeping || rows[0].Runtime.NextWakeAt != testVN(2026, 12, 24, 16, 58, 0).UnixMilli() {
		t.Fatalf("Acc 1 expected sleeping until 16:58, got %+v", rows[0].Runtime)
	}

	// 5. 12:39:00 Acc 2 VÔ ĐỊCH Ngoại hạng -> sau grace tắt ngủ hẹn NGÀY MAI 11:58!
	setNow(testVN(2026, 12, 24, 12, 39, 0))
	mgr.onDhvtEvent(a2.ID, socket.DhvtEventPayload{Kind: "champion", Slot: "2026-12-24@12#4", TournamentType: 4, Round: 4, Wins: 4})
	setNow(testVN(2026, 12, 24, 12, 39, 4))
	mgr.tickBatch()
	sum = mgr.GetSummary()
	if sum.RunningAccounts != 0 || sum.SleepingAccounts != 2 {
		t.Fatalf("after champion expected 0 running / 2 sleeping, got run=%d sleep=%d", sum.RunningAccounts, sum.SleepingAccounts)
	}

	// 6. 16:58:00 -> CHỈ Acc 1 tự bật lại đánh khung 17h! Acc 2 đã vô địch hôm nay phải ngủ tiếp!
	setNow(testVN(2026, 12, 24, 16, 58, 0))
	mgr.tickBatch()
	launchedMu.Lock()
	c1, c2 := launchCounts[a1.ID], launchCounts[a2.ID]
	launchedMu.Unlock()
	if c1 != 2 || c2 != 1 {
		t.Fatalf("16:58 expected a1 woken 2nd time (c1=2) and a2 still asleep (c2=1), got c1=%d c2=%d", c1, c2)
	}

	// 7. 17:02 Acc 1 bị register_failed (thiếu ngọc/SM) -> sau grace 1.5s tắt ngủ hẹn 21:58
	setNow(testVN(2026, 12, 24, 17, 2, 0))
	mgr.onDhvtEvent(a1.ID, socket.DhvtEventPayload{Kind: "register_failed", Slot: "2026-12-24@17#4", TournamentType: 4})
	setNow(testVN(2026, 12, 24, 17, 2, 2))
	mgr.tickBatch()
	rows = mgr.GetRows()
	if !rows[0].Runtime.Sleeping || rows[0].Runtime.NextWakeAt != testVN(2026, 12, 24, 21, 58, 0).UnixMilli() {
		t.Fatalf("register_failed must put a1 to sleep until 21:58, got %+v", rows[0].Runtime)
	}

	// 8. Kiểm chứng lưu bền xuống đĩa (cold reload store)
	stReload, err := store.New(dir)
	if err != nil {
		t.Fatalf("store reload: %v", err)
	}
	r1, _ := stReload.GetAccountWithPassword(a1.ID)
	r2, _ := stReload.GetAccountWithPassword(a2.ID)
	if r1.LastFinishedSlot != "2026-12-24@17#4" {
		t.Fatalf("LastFinishedSlot not persisted: %q", r1.LastFinishedSlot)
	}
	if r2.ChampionDays[4] == "" {
		t.Fatalf("ChampionDays[4] not persisted on a2: %+v", r2.ChampionDays)
	}
}

func TestIndividualArmForceStartTask20GraceAndDisableSchedule(t *testing.T) {
	dir := t.TempDir()
	st, _ := store.New(dir)
	cfg := st.GetSettings()
	cfg.TournamentTypes = []int{4}
	cfg.AutoScheduleEnabled = true
	cfg.WakeBeforeMin = 2
	_, _ = st.SaveSettings(cfg)

	acc, _ := st.UpsertAccount(model.Account{Username: "solo1", Password: "pw", Server: "super3", Enabled: true})

	simNow := testVN(2026, 12, 24, 14, 0, 0) // ngoài khung Ngoại hạng (kế tiếp 16:58)
	mgr := New(st, dir, nil)
	mgr.nowFn = func() time.Time { return simNow }

	launches := 0
	mgr.launchOverride = func(accountID string, headless bool) error {
		launches++
		mgr.mu.Lock()
		mgr.desiredRun[accountID] = true
		mgr.runtimes[accountID] = &model.AccountRuntime{
			AccountID: accountID, Running: true, Headless: headless, Scheduled: true,
		}
		mgr.mu.Unlock()
		return nil
	}

	// 1. Bấm Chạy Ẩn 1 acc lúc 14:00 -> hẹn giờ ngủ 16:58 (không bật ngay)
	hl := true
	stNow, slNow, lbl, err := mgr.ArmAccountOrStart(acc.ID, &hl, false)
	if err != nil || stNow || !slNow || lbl == "" {
		t.Fatalf("expected individual arm sleep, got stNow=%v slNow=%v lbl=%q err=%v", stNow, slNow, lbl, err)
	}

	// 2. Bấm "Bật ngay" (forceNow=true) -> mở ngay và tickBatch KHÔNG được tắt lại!
	mgr.mu.Lock()
	mgr.manualOverride[acc.ID] = true
	mgr.desiredRun[acc.ID] = true
	mgr.runtimes[acc.ID] = &model.AccountRuntime{AccountID: acc.ID, Running: true, Headless: true}
	mgr.mu.Unlock()
	mgr.tickBatch()
	if !mgr.GetRows()[0].Runtime.Running {
		t.Fatalf("force-started account must NOT be killed by scheduler")
	}

	// 3. Tắt AutoSchedule -> dọn ngủ & chuyển về chạy ngay cho acc đang hẹn giờ
	mgr.StopAccount(acc.ID, "Dừng thủ công")
	_, _, _, _ = mgr.ArmAccountOrStart(acc.ID, &hl, false)
	cfg.AutoScheduleEnabled = false
	_, _ = st.SaveSettings(cfg)
	mgr.tickBatch()
	if launches != 1 {
		t.Fatalf("disabling AutoSchedule must immediately wake armed sleeping acc, got launches=%d", launches)
	}

	// 4. Nếu task20_done đến trong lúc đang chờ grace sau round_loss -> dừng hẳn, KHÔNG ngủ hẹn khung sau!
	cfg.AutoScheduleEnabled = true
	_, _ = st.SaveSettings(cfg)
	simNow = testVN(2026, 12, 24, 12, 31, 0)
	mgr.onDhvtEvent(acc.ID, socket.DhvtEventPayload{Kind: "round_loss", Slot: "2026-12-24@12#4", TournamentType: 4})
	mgr.onAccountDone(acc.ID, socket.AccountDonePayload{Reason: "task20_done", Message: "Xong NV 20"})
	simNow = testVN(2026, 12, 24, 16, 58, 0)
	mgr.tickBatch()
	if launches != 1 {
		t.Fatalf("task20_done account must NEVER wake again at next slot, launches=%d", launches)
	}
}
