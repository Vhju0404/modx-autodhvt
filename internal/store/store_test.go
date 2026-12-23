package store

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"auto-dhvt/internal/model"
)

func TestDhvtScheduleAndRoleNormalization(t *testing.T) {
	if !model.IsSlotHour(0, 8) || !model.IsSlotHour(0, 14) || model.IsSlotHour(0, 12) {
		t.Fatalf("Nhi đồng hours mismatch")
	}
	if !model.IsSlotHour(4, 12) || !model.IsSlotHour(4, 17) || !model.IsSlotHour(4, 22) || !model.IsSlotHour(4, 23) {
		t.Fatalf("Ngoại hạng hours mismatch")
	}
	if model.NormalizeRole("FEEDER") != model.RoleFeeder || model.NormalizeRole("other") != model.RoleFighter {
		t.Fatalf("NormalizeRole mismatch")
	}
	if model.NormalizeServerID("supper 3") != "super3" || model.NormalizeServerID("Vũ trụ 7") != "sv7" {
		t.Fatalf("NormalizeServerID mismatch")
	}
	now := time.Date(2026, 12, 21, 22, 10, 0, 0, model.VietnamZone)
	info := model.ComputeScheduleInfo(4, now)
	if info.Phase != "register" || info.CountdownSec != 15*60 {
		t.Fatalf("expected register phase 900s, got %+v", info)
	}
	now2 := time.Date(2026, 12, 21, 22, 27, 0, 0, model.VietnamZone)
	info2 := model.ComputeScheduleInfo(4, now2)
	if info2.Phase != "summon" || info2.CountdownSec != 3*60 {
		t.Fatalf("expected summon phase 180s, got %+v", info2)
	}

	// Multi-tournament normalization & disjoint schedule
	norm := model.NormalizeTournamentTypes([]int{4, 1, 99, 1, -2, 0}, 4)
	if len(norm) != 3 || norm[0] != 0 || norm[1] != 1 || norm[2] != 4 {
		t.Fatalf("unexpected normalized types: %v", norm)
	}
	fallback := model.NormalizeTournamentTypes(nil, 2)
	if len(fallback) != 1 || fallback[0] != 2 {
		t.Fatalf("expected legacy fallback [2], got %v", fallback)
	}
	// At 12:50 VN with [1 (SC1: 9,13,19), 4 (NH: 12,17,22,23)] -> next must be SC1 at 13:00!
	t1250 := time.Date(2026, 12, 21, 12, 50, 0, 0, model.VietnamZone)
	multiInfo := model.ComputeScheduleInfoMulti([]int{1, 4}, t1250)
	if multiInfo.Phase != "waiting" || multiInfo.TournamentType != 1 || multiInfo.CountdownSec != 10*60 {
		t.Fatalf("expected next SC1 at 13:00 (600s), got %+v", multiInfo)
	}
	// At 13:05 VN with [1, 4] -> active register phase for SC1!
	t1305 := time.Date(2026, 12, 21, 13, 5, 0, 0, model.VietnamZone)
	multiReg := model.ComputeScheduleInfoMulti([]int{1, 4}, t1305)
	if multiReg.Phase != "register" || multiReg.TournamentType != 1 || multiReg.CountdownSec != 20*60 {
		t.Fatalf("expected SC1 register phase at 13:05, got %+v", multiReg)
	}
	// All 5 tournaments label
	allInfo := model.ComputeScheduleInfoMulti([]int{0, 1, 2, 3, 4}, t1305)
	if allInfo.TournamentName != "Tất cả 5 giải" {
		t.Fatalf("expected 'Tất cả 5 giải', got %q", allInfo.TournamentName)
	}
}

func TestStoreVaultEncryptAndDhvtEvents(t *testing.T) {
	dir := t.TempDir()
	st, err := New(dir)
	if err != nil {
		t.Fatalf("store.New failed: %v", err)
	}
	cfg := st.GetSettings()
	cfg.TournamentType = 4
	cfg.SupportSkills = []int{6, 19, 999, 19}
	savedCfg, err := st.SaveSettings(cfg)
	if err != nil {
		t.Fatalf("SaveSettings failed: %v", err)
	}
	if len(savedCfg.SupportSkills) != 2 {
		t.Fatalf("expected deduplicated allowed skills [6,19], got %v", savedCfg.SupportSkills)
	}

	saved, err := st.UpsertAccount(model.Account{
		Username: "demo_dhvt_01",
		Password: "secret_password_123",
		Server:   "super3",
		DhvtRole: "feeder",
		Enabled:  true,
	})
	if err != nil {
		t.Fatalf("UpsertAccount failed: %v", err)
	}
	if saved.Password != "" || saved.DhvtRole != model.RoleFeeder {
		t.Fatalf("unexpected saved account: %+v", saved)
	}

	raw, err := os.ReadFile(filepath.Join(dir, "accounts.json"))
	if err != nil {
		t.Fatalf("read accounts.json: %v", err)
	}
	if strings.Contains(string(raw), "secret_password_123") {
		t.Fatalf("plaintext password leaked to accounts.json")
	}

	st2, err := New(dir)
	if err != nil {
		t.Fatalf("reload store failed: %v", err)
	}
	accFull, ok := st2.GetAccountWithPassword(saved.ID)
	if !ok || accFull.Password != "secret_password_123" {
		t.Fatalf("decrypted password mismatch")
	}

	if _, ok := st2.RecordDhvtEvent(saved.ID, 1001, "GokuTest", "registered", "2026-12-21@22#4", 4, 0, 0, 0, "Đã ghi danh"); !ok {
		t.Fatalf("RecordDhvtEvent registered failed")
	}
	accWin, ok := st2.RecordDhvtEvent(saved.ID, 1001, "GokuTest", "round_win", "2026-12-21@22#4", 4, 1, 1, 0, "Thắng vòng 1")
	if !ok || accWin.TotalWins != 1 {
		t.Fatalf("expected TotalWins=1, got %+v", accWin)
	}

	st2.MarkAccountDone(saved.ID, 1001, "GokuTest", "task20_done", "Đã xong NV 20.1")
	if _, err := st2.SetAccountsRole([]string{saved.ID}, "fighter"); err != nil {
		t.Fatalf("SetAccountsRole failed: %v", err)
	}
	accs := st2.GetAccounts()
	if !accs[0].DhvtDone || accs[0].DhvtRole != model.RoleFighter {
		t.Fatalf("expected DhvtDone=true and role=fighter, got %+v", accs[0])
	}

	if _, err := st2.ResetAccountProgress([]string{saved.ID}, false); err != nil {
		t.Fatalf("ResetAccountProgress failed: %v", err)
	}
	accs = st2.GetAccounts()
	if accs[0].DhvtDone || accs[0].TotalWins != 0 || accs[0].RegisteredSlot != "" {
		t.Fatalf("ResetAccountProgress did not clear progress: %+v", accs[0])
	}
}
