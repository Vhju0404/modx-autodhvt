package model

import (
	"testing"
	"time"
)

func vnTime(y, m, d, h, min, sec int) time.Time {
	return time.Date(y, time.Month(m), d, h, min, sec, 0, VietnamZone)
}

func TestEvaluateAccountScheduleFullTimeline(t *testing.T) {
	cfg := DefaultSettings()
	cfg.TournamentTypes = []int{4} // Ngoại hạng: 12h, 17h, 22h, 23h
	cfg.AutoScheduleEnabled = true
	cfg.WakeBeforeMin = 2
	acc := Account{ID: "a1", Enabled: true}

	// 1. 11:40 ngoài khung -> OFF, hẹn 11:58 (Ngoại hạng 12h)
	d1 := EvaluateAccountSchedule(cfg, acc, "", false, false, vnTime(2026, 12, 24, 11, 40, 0))
	if d1.ShouldBeOnline || !d1.NextWakeAt.Equal(vnTime(2026, 12, 24, 11, 58, 0)) {
		t.Fatalf("11:40 expected sleep until 11:58, got %+v", d1)
	}

	// 2. 11:57:30 chưa chạy -> vẫn ngủ tới đúng 11:58:00 (không bật sớm khi đang OFF)
	d2 := EvaluateAccountSchedule(cfg, acc, "", false, false, vnTime(2026, 12, 24, 11, 57, 30))
	if d2.ShouldBeOnline || !d2.NextWakeAt.Equal(vnTime(2026, 12, 24, 11, 58, 0)) {
		t.Fatalf("11:57:30 stopped acc should stay sleeping until 11:58, got %+v", d2)
	}

	// 3. 11:57:30 ĐANG CHẠY -> giữ ON tránh tắt mở giật cục trong < 60s
	d3 := EvaluateAccountSchedule(cfg, acc, "", false, true, vnTime(2026, 12, 24, 11, 57, 30))
	if !d3.ShouldBeOnline {
		t.Fatalf("11:57:30 running acc within 60s of wake must stay online to avoid flapping: %+v", d3)
	}

	// 4. 11:58:00 -> BẬT NGAY (cửa sổ bật sớm)
	d4 := EvaluateAccountSchedule(cfg, acc, "", false, false, vnTime(2026, 12, 24, 11, 58, 0))
	if !d4.ShouldBeOnline || d4.ActiveSlotKey != "2026-12-24@12#4" {
		t.Fatalf("11:58:00 expected ON for 12#4, got %+v", d4)
	}

	// 5. 12:25:01 chưa đăng ký -> OFF ngay, hẹn 16:58 (Ngoại hạng 17h)
	d5 := EvaluateAccountSchedule(cfg, acc, "", false, true, vnTime(2026, 12, 24, 12, 25, 1))
	if d5.ShouldBeOnline || !d5.NextWakeAt.Equal(vnTime(2026, 12, 24, 16, 58, 0)) {
		t.Fatalf("12:25:01 unregistered expected sleep until 16:58, got %+v", d5)
	}

	// 6. 12:28 ĐÃ đăng ký 12#4 -> GIỮ ON để lên đài 12:30
	accReg := acc
	accReg.RegisteredSlot = "2026-12-24@12#4"
	d6 := EvaluateAccountSchedule(cfg, accReg, "", false, true, vnTime(2026, 12, 24, 12, 28, 0))
	if !d6.ShouldBeOnline {
		t.Fatalf("12:28 registered acc must stay ON for summon/fight, got %+v", d6)
	}

	// 7. 12:32 THUA (LastFinishedSlot == 12#4), kể cả telemetry còn inRing=true -> OFF ngay, hẹn 16:58!
	accLost := accReg
	accLost.LastFinishedSlot = "2026-12-24@12#4"
	d7 := EvaluateAccountSchedule(cfg, accLost, "2026-12-24@12#4", true, true, vnTime(2026, 12, 24, 12, 32, 0))
	if d7.ShouldBeOnline || !d7.NextWakeAt.Equal(vnTime(2026, 12, 24, 16, 58, 0)) {
		t.Fatalf("12:32 lost slot must go OFF and schedule 16:58 even if inRing=true, got %+v", d7)
	}

	// 8. 12:56 ĐANG ĐÁNH THẬT trên đài (inRing=true, chưa thua) -> TUYỆT ĐỐI KHÔNG TẮT NGANG!
	d8 := EvaluateAccountSchedule(cfg, accReg, "2026-12-24@12#4", true, true, vnTime(2026, 12, 24, 12, 56, 0))
	if !d8.ShouldBeOnline {
		t.Fatalf("12:56 actively fighting inRing must NEVER be killed, got %+v", d8)
	}

	// 9. 12:55:00 không còn trên đài -> trần cứng hết khung -> OFF hẹn 16:58
	d9 := EvaluateAccountSchedule(cfg, accReg, "2026-12-24@12#4", false, true, vnTime(2026, 12, 24, 12, 55, 0))
	if d9.ShouldBeOnline || !d9.NextWakeAt.Equal(vnTime(2026, 12, 24, 16, 58, 0)) {
		t.Fatalf("12:55 hard ceiling expected sleep until 16:58, got %+v", d9)
	}

	// 10. 23:32 thua khung 23h -> hẹn ngày mai 11:58
	accLate := acc
	accLate.LastFinishedSlot = "2026-12-24@23#4"
	d10 := EvaluateAccountSchedule(cfg, accLate, "", false, true, vnTime(2026, 12, 24, 23, 32, 0))
	if d10.ShouldBeOnline || !d10.NextWakeAt.Equal(vnTime(2026, 12, 25, 11, 58, 0)) {
		t.Fatalf("23:32 lost expected tomorrow 11:58, got %+v", d10)
	}
}

func TestEvaluateAccountScheduleMultiTournamentChampionAndTimeWindow(t *testing.T) {
	cfg := DefaultSettings()
	cfg.TournamentTypes = []int{0, 1, 4} // Nhi đồng (8,14,18), SC1 (9,13,19), Ngoại hạng (12,17,22,23)
	cfg.WakeBeforeMin = 3

	// Vô địch Siêu cấp 1 (type=1) hôm nay lúc 09:40 -> bỏ qua 13h, 19h hôm nay nhưng VẪN hẹn 11:57 Ngoại hạng 12h!
	acc := Account{
		ID:               "a2",
		Enabled:          true,
		LastFinishedSlot: "2026-12-24@09#1",
		ChampionDays:     map[int]string{1: "2026-12-24"},
	}
	d := EvaluateAccountSchedule(cfg, acc, "", false, true, vnTime(2026, 12, 24, 9, 40, 0))
	if d.ShouldBeOnline || !d.NextWakeAt.Equal(vnTime(2026, 12, 24, 11, 57, 0)) || d.NextTourType != 4 {
		t.Fatalf("champion SC1 should schedule 11:57 Ngoại hạng, got %+v", d)
	}

	// Nếu đã tới 12:35 và cũng thua Ngoại hạng 12h -> phải nhảy qua 13h (SC1 đã vô địch!) tới 13:57 (Nhi đồng 14h)!
	acc.LastFinishedSlot = "2026-12-24@12#4"
	d2 := EvaluateAccountSchedule(cfg, acc, "", false, true, vnTime(2026, 12, 24, 12, 35, 0))
	if d2.ShouldBeOnline || !d2.NextWakeAt.Equal(vnTime(2026, 12, 24, 13, 57, 0)) || d2.NextTourType != 0 {
		t.Fatalf("expected skip championed 13h SC1 -> wake 13:57 Nhi đồng 14h, got %+v", d2)
	}

	// TimeWindowEnabled 18:00..23:59 -> bỏ toàn bộ khung trước 18h
	cfg.TimeWindowEnabled = true
	cfg.WindowStartH, cfg.WindowStartM = 18, 0
	cfg.WindowEndH, cfg.WindowEndM = 23, 59
	d3 := EvaluateAccountSchedule(cfg, Account{ID: "a3"}, "", false, false, vnTime(2026, 12, 24, 10, 0, 0))
	if d3.ShouldBeOnline || !d3.NextWakeAt.Equal(vnTime(2026, 12, 24, 17, 57, 0)) || d3.NextHour != 18 {
		t.Fatalf("time window 18..23 expected wake 17:57 for 18h, got %+v", d3)
	}

	// TimeWindow bất khả thi (01:00..05:00) -> không treo, trả NextWakeAt zero rõ ràng
	cfg.WindowStartH, cfg.WindowEndH = 1, 5
	d4 := EvaluateAccountSchedule(cfg, Account{ID: "a4"}, "", false, false, vnTime(2026, 12, 24, 10, 0, 0))
	if d4.ShouldBeOnline || !d4.NextWakeAt.IsZero() {
		t.Fatalf("impossible time window must return zero NextWakeAt, got %+v", d4)
	}
}
