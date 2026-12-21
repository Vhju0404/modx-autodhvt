package manager

import (
	"sync"
	"testing"

	"auto-dhvt/internal/model"
	"auto-dhvt/internal/socket"
	"auto-dhvt/internal/store"
)

func TestStopCutsAcrossStartAndLateTelemetryDoesNotResurrect(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	cfg := st.GetSettings()
	cfg.GameExePath = "nonexistent_NroClient250.exe"
	_, _ = st.SaveSettings(cfg)

	acc, err := st.UpsertAccount(model.Account{
		Username: "race_user",
		Password: "pw",
		Server:   "super3",
		DhvtRole: model.RoleFighter,
		Enabled:  true,
	})
	if err != nil {
		t.Fatalf("UpsertAccount: %v", err)
	}

	mgr := New(st, t.TempDir(), nil)
	inHook := make(chan struct{})
	releaseHook := make(chan struct{})
	mgr.beforeLaunchHook = func(accountID string) {
		close(inHook)
		<-releaseHook
	}

	var wg sync.WaitGroup
	wg.Add(1)
	go func() {
		defer wg.Done()
		h := false
		_ = mgr.StartAccount(acc.ID, &h)
	}()

	<-inHook
	mgr.StopAccount(acc.ID, "Dừng cắt ngang")
	close(releaseHook)
	wg.Wait()

	if mgr.canAcceptHello(acc.ID, acc.Username, 999, ComputeSessionSig(acc.ID)) {
		t.Fatalf("canAcceptHello must reject stopped account")
	}
	mgr.onHello(acc.ID, acc.Username, 999, ComputeSessionSig(acc.ID))
	mgr.onTelemetry(acc.ID, socket.TelemetryPayload{
		CharID:     123,
		CharName:   "Ghost",
		MapID:      52,
		FSMState:   "WaitSummon",
		StatusText: "Stale telemetry",
	})

	rows := mgr.GetRows()
	if len(rows) != 1 || rows[0].Runtime.Running || rows[0].Runtime.Connected {
		t.Fatalf("stopped account resurrected by late telemetry: %+v", rows[0].Runtime)
	}
}

func TestDhvtEventsAndTask20DonePersist(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	cfg := st.GetSettings()
	cfg.AutoStopWhenDone = false
	_, _ = st.SaveSettings(cfg)

	acc, _ := st.UpsertAccount(model.Account{
		Username: "u1",
		Password: "p1",
		Server:   "super3",
		DhvtRole: model.RoleFighter,
		Enabled:  true,
	})
	mgr := New(st, t.TempDir(), nil)
	mgr.onDhvtEvent(acc.ID, socket.DhvtEventPayload{
		CharID:         42,
		CharName:       "HeroOne",
		Kind:           "registered",
		Slot:           "2026-12-21@22#4",
		TournamentType: 4,
		Message:        "Đã ghi danh Ngoại hạng",
	})
	mgr.onDhvtEvent(acc.ID, socket.DhvtEventPayload{
		CharID:         42,
		CharName:       "HeroOne",
		Kind:           "round_win",
		Slot:           "2026-12-21@22#4",
		TournamentType: 4,
		Round:          1,
		Wins:           1,
		Message:        "Thắng vòng 1",
	})
	mgr.onAccountDone(acc.ID, socket.AccountDonePayload{
		CharID:   42,
		CharName: "HeroOne",
		Wins:     3,
		Reason:   "task20_done",
		Message:  "Đã hoàn thành NV 20 ĐHVT",
	})

	rows := mgr.GetRows()
	if rows[0].Account.TotalWins != 1 || !rows[0].Account.DhvtDone {
		t.Fatalf("unexpected persisted dhvt stats: %+v", rows[0].Account)
	}
}

func TestPrivacyModeWindowTitleMasking(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	acc, _ := st.UpsertAccount(model.Account{
		Username: "demo_user_01",
		Password: "pw",
		Server:   "sv7",
		Enabled:  true,
	})
	sv, _ := st.ResolveServer("sv7")
	mgr := New(st, t.TempDir(), nil)

	masked := mgr.windowTitleForAccount(acc, sv, true)
	if masked != "MODX-DHVT | Acc #01 | Vũ trụ 7" {
		t.Fatalf("masked title leaked or mismatch: %q", masked)
	}
	plain := mgr.windowTitleForAccount(acc, sv, false)
	if plain != "MODX-DHVT | demo_user_01 | Vũ trụ 7" {
		t.Fatalf("plain title mismatch: %q", plain)
	}
}

func TestProxyAuto5PerIPStickyAndFailClosed(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	_, _ = st.AddProxies([]model.ProxyItem{
		{Raw: "1.1.1.1:8001", Type: "http", Host: "1.1.1.1", Port: 8001, Status: "live"},
		{Raw: "2.2.2.2:8002", Type: "http", Host: "2.2.2.2", Port: 8002, Status: "live"},
	})
	accs := make([]model.Account, 10)
	for i := 0; i < 10; i++ {
		accs[i], _ = st.UpsertAccount(model.Account{
			Username: "u" + string(rune('a'+i)),
			Password: "pw",
			Server:   "super3",
			ProxyID:  "auto",
			Enabled:  true,
		})
	}
	mgr := New(st, t.TempDir(), nil)
	for i := 0; i < 5; i++ {
		_, _, lbl, bkt, err := mgr.resolveProxyForAccount(accs[i])
		if err != nil || bkt != "1.1.1.1:8001" || lbl != "1.1.1.1:8001" {
			t.Fatalf("acc %d expected 1.1.1.1:8001, got lbl=%q bkt=%q err=%v", i, lbl, bkt, err)
		}
	}
	for i := 5; i < 10; i++ {
		_, _, lbl, bkt, err := mgr.resolveProxyForAccount(accs[i])
		if err != nil || bkt != "2.2.2.2:8002" || lbl != "2.2.2.2:8002" {
			t.Fatalf("acc %d expected 2.2.2.2:8002, got lbl=%q bkt=%q err=%v", i, lbl, bkt, err)
		}
	}

	st2, _ := store.New(t.TempDir())
	_, _ = st2.AddProxies([]model.ProxyItem{{
		Raw:      "lite.flashproxy.io:9696:user-country-VN-session-old12345:pass",
		Type:     "http",
		Host:     "lite.flashproxy.io",
		Port:     9696,
		Username: "user-country-VN-session-old12345",
		Password: "pass",
		Status:   "live",
	}})
	a1, _ := st2.UpsertAccount(model.Account{Username: "f1", Password: "p", Server: "super3", ProxyID: "auto", Enabled: true})
	a2, _ := st2.UpsertAccount(model.Account{Username: "f2", Password: "p", Server: "super3", ProxyID: "auto", Enabled: true})
	m2 := New(st2, t.TempDir(), nil)
	r1, _, l1, b1, e1 := m2.resolveProxyForAccount(a1)
	r2, _, l2, b2, e2 := m2.resolveProxyForAccount(a2)
	if e1 != nil || e2 != nil || r1 == r2 || b1 == b2 || l1 == l2 {
		t.Fatalf("sticky proxy must allocate distinct sessions per acc")
	}

	pxs := st2.GetProxies()
	st2.UpdateProxyCheck(pxs[0].ID, "http", "die", 0)
	if _, _, _, _, err := m2.resolveProxyForAccount(a1); err == nil {
		t.Fatalf("expected fail-closed error when all proxies in pool are DIE")
	}
}

func TestFatalErrorBlocksBatchRelaunchAndPersistsNote(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	acc, _ := st.UpsertAccount(model.Account{Username: "bad_user", Password: "bad", Server: "sv7", Enabled: true})
	mgr := New(st, t.TempDir(), nil)
	mgr.mu.Lock()
	mgr.desiredRun[acc.ID] = true
	mgr.runtimes[acc.ID] = &model.AccountRuntime{AccountID: acc.ID, Running: true}
	mgr.mu.Unlock()

	mgr.onEvent(acc.ID, socket.EventPayload{
		Kind:    "fatal_error",
		Message: "Thông tin tài khoản hoặc mật khẩu không chính xác [4]",
	})

	mgr.mu.RLock()
	rounds := mgr.batchFailRounds[acc.ID]
	mgr.mu.RUnlock()
	if rounds < maxBatchFailRounds {
		t.Fatalf("fatal_error must block batch relaunch (rounds >= %d), got %d", maxBatchFailRounds, rounds)
	}
	saved, ok := st.GetAccountWithPassword(acc.ID)
	if !ok || saved.LastStatusNote == "" {
		t.Fatalf("fatal_error must persist LastStatusNote on account, got %q", saved.LastStatusNote)
	}
}
