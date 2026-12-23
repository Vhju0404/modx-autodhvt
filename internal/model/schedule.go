package model

import (
	"fmt"
	"sort"
	"strings"
	"time"
)

const (
	RegEndMin      = 25
	SlotHardEndMin = 55
	MinSleepGapSec = 60
	MaxWakeBefore  = 15
)

// SlotDecision kết quả quyết định ON/OFF thuần (pure, không dùng time.Now()) cho 1 tài khoản tại thời điểm now.
type SlotDecision struct {
	ShouldBeOnline bool
	ActiveSlotKey  string
	ActiveTourType int
	ActiveHour     int
	NextWakeAt     time.Time
	NextSlotKey    string
	NextTourType   int
	NextHour       int
	NextWakeLabel  string
	Reason         string
}

func ClampWakeBeforeMin(m int) int {
	if m < 0 {
		return 0
	}
	if m > MaxWakeBefore {
		return MaxWakeBefore
	}
	return m
}

// InTimeWindow kiểm tra thời điểm dt (UTC+7) có nằm trong khung giờ hoạt động [start..end] hay không (hỗ trợ qua đêm).
func InTimeWindow(dt time.Time, enabled bool, startH, startM, endH, endM int) bool {
	if !enabled {
		return true
	}
	vn := dt.In(VietnamZone)
	cur := vn.Hour()*60 + vn.Minute()
	start := clampInt(startH, 0, 23)*60 + clampInt(startM, 0, 59)
	end := clampInt(endH, 0, 23)*60 + clampInt(endM, 0, 59)
	if start <= end {
		return cur >= start && cur <= end
	}
	return cur >= start || cur <= end
}

func clampInt(v, lo, hi int) int {
	if v < lo {
		return lo
	}
	if v > hi {
		return hi
	}
	return v
}

// IsAccountChampionOnDay kiểm tra acc đã vô địch giải tType trong ngày dayKey (YYYY-MM-DD) hay chưa.
func IsAccountChampionOnDay(acc Account, tType int, dayKey string, selectedCount int) bool {
	if dayKey == "" {
		return false
	}
	t := ClampTournamentType(tType)
	if len(acc.ChampionDays) > 0 {
		return acc.ChampionDays[t] == dayKey
	}
	// Tương thích ngược với dữ liệu cũ chỉ lưu 1 trường ChampionDay khi chọn 1 giải
	if selectedCount <= 1 && acc.ChampionDay == dayKey {
		return true
	}
	return false
}

// ChampionDaysStringMap chuyển map[int]string sang map[string]string cho JSON truyền sang Rust/C#.
func ChampionDaysStringMap(acc Account, fallbackType int) map[string]string {
	out := make(map[string]string, 5)
	for t, day := range acc.ChampionDays {
		if t >= 0 && t <= 4 && strings.TrimSpace(day) != "" {
			out[fmt.Sprintf("%d", t)] = strings.TrimSpace(day)
		}
	}
	if len(out) == 0 && strings.TrimSpace(acc.ChampionDay) != "" {
		out[fmt.Sprintf("%d", ClampTournamentType(fallbackType))] = strings.TrimSpace(acc.ChampionDay)
	}
	return out
}

type slotCandidate struct {
	slotStart  time.Time
	wakeAt     time.Time
	regCloseAt time.Time
	hardEndAt  time.Time
	slotKey    string
	tourType   int
	hour       int
	dayOffset  int
}

// EvaluateAccountSchedule quyết định tại thời điểm now (UTC+7), acc nên ON (vào/giữ game) hay OFF (ngủ hẹn khung sau).
// Bất biến an toàn:
// - Không bao giờ tắt acc khi inRing == true (đang thi đấu trên Map 51).
// - Không tắt-bật giật cục nếu acc đang chạy (currentlyRunning) và tới khung kế tiếp còn < 60 giây.
// - Luôn giới hạn tìm kiếm tối đa 3 ngày (<= 48 ứng viên), không bao giờ lặp vô hạn kể cả khi TimeWindow rỗng.
func EvaluateAccountSchedule(
	cfg Settings,
	acc Account,
	liveRegisteredSlot string,
	inRing bool,
	currentlyRunning bool,
	now time.Time,
) SlotDecision {
	vn := now.In(VietnamZone)
	selected := cfg.SelectedTournamentTypes()
	wakeBefore := ClampWakeBeforeMin(cfg.WakeBeforeMin)

	regSlot := strings.TrimSpace(liveRegisteredSlot)
	if regSlot == "" {
		regSlot = strings.TrimSpace(acc.RegisteredSlot)
	}
	finishedSlot := strings.TrimSpace(acc.LastFinishedSlot)

	activeSlotNow := ""
	activeTourNow := selected[0]
	if t, ok := ActiveTournamentForHour(selected, vn.Hour()); ok {
		activeTourNow = t
		activeSlotNow = CurrentSlotKey(vn, t)
	}
	slotAlreadyFinished := activeSlotNow != "" && finishedSlot == activeSlotNow

	if inRing && !slotAlreadyFinished {
		return SlotDecision{
			ShouldBeOnline: true,
			ActiveSlotKey:  activeSlotNow,
			ActiveTourType: activeTourNow,
			ActiveHour:     vn.Hour(),
			Reason:         "Đang thi đấu trên đài [51]",
		}
	}

	cands := make([]slotCandidate, 0, 48)
	for d := 0; d < 3; d++ {
		for _, t := range selected {
			for _, h := range TournamentHours[t] {
				slotStart := time.Date(vn.Year(), vn.Month(), vn.Day()+d, h, 0, 0, 0, VietnamZone)
				slotDay := DayKey(slotStart)
				slotKey := CurrentSlotKey(slotStart, t)
				if IsAccountChampionOnDay(acc, t, slotDay, len(selected)) {
					continue
				}
				if finishedSlot != "" && finishedSlot == slotKey {
					continue
				}
				if cfg.TimeWindowEnabled && !InTimeWindow(slotStart, true, cfg.WindowStartH, cfg.WindowStartM, cfg.WindowEndH, cfg.WindowEndM) {
					continue
				}
				wakeAt := slotStart.Add(-time.Duration(wakeBefore) * time.Minute)
				cands = append(cands, slotCandidate{
					slotStart:  slotStart,
					wakeAt:     wakeAt,
					regCloseAt: slotStart.Add(RegEndMin * time.Minute),
					hardEndAt:  slotStart.Add(SlotHardEndMin * time.Minute),
					slotKey:    slotKey,
					tourType:   t,
					hour:       h,
					dayOffset:  d,
				})
			}
		}
	}
	sort.Slice(cands, func(i, j int) bool {
		return cands[i].slotStart.Before(cands[j].slotStart)
	})

	var nextFuture *slotCandidate
	for i := range cands {
		c := &cands[i]
		// 1. Trong cửa sổ bật sớm + đăng ký [HH:00 - wakeBefore .. HH:25)
		if !vn.Before(c.wakeAt) && vn.Before(c.regCloseAt) {
			reason := fmt.Sprintf("Đang khung ghi danh %s %02dh", TournamentName(c.tourType), c.hour)
			if vn.Before(c.slotStart) {
				reason = fmt.Sprintf("Bật sớm chuẩn bị ghi danh %s %02d:00", TournamentName(c.tourType), c.hour)
			}
			return SlotDecision{
				ShouldBeOnline: true,
				ActiveSlotKey:  c.slotKey,
				ActiveTourType: c.tourType,
				ActiveHour:     c.hour,
				Reason:         reason,
			}
		}
		// 2. Đã ghi danh đúng khung này và đang trong giờ tập kết / thi đấu [HH:25 .. HH:55)
		if regSlot == c.slotKey && !vn.Before(c.regCloseAt) && vn.Before(c.hardEndAt) {
			return SlotDecision{
				ShouldBeOnline: true,
				ActiveSlotKey:  c.slotKey,
				ActiveTourType: c.tourType,
				ActiveHour:     c.hour,
				Reason:         fmt.Sprintf("Đã ghi danh %s %02dh — chờ/đang đánh đài", TournamentName(c.tourType), c.hour),
			}
		}
		// 3. Khung gần nhất trong tương lai
		if c.wakeAt.After(vn) && nextFuture == nil {
			nextFuture = c
		}
	}

	if nextFuture != nil {
		gapSec := nextFuture.wakeAt.Sub(vn).Seconds()
		if currentlyRunning && gapSec < MinSleepGapSec {
			return SlotDecision{
				ShouldBeOnline: true,
				ActiveSlotKey:  nextFuture.slotKey,
				ActiveTourType: nextFuture.tourType,
				ActiveHour:     nextFuture.hour,
				Reason:         fmt.Sprintf("Sắp tới giờ bật %s %02d:00 (giữ online tránh tắt mở)", TournamentName(nextFuture.tourType), nextFuture.hour),
			}
		}
		dayTxt := ""
		if nextFuture.dayOffset == 1 {
			dayTxt = " ngày mai"
		} else if nextFuture.dayOffset > 1 {
			dayTxt = fmt.Sprintf(" (%s)", nextFuture.slotStart.Format("02/01"))
		}
		wakeHHMM := nextFuture.wakeAt.Format("15:04")
		lbl := fmt.Sprintf("%s %02dh%s (bật %s)", TournamentName(nextFuture.tourType), nextFuture.hour, dayTxt, wakeHHMM)
		return SlotDecision{
			ShouldBeOnline: false,
			ActiveTourType: -1,
			ActiveHour:     -1,
			NextWakeAt:     nextFuture.wakeAt,
			NextSlotKey:    nextFuture.slotKey,
			NextTourType:   nextFuture.tourType,
			NextHour:       nextFuture.hour,
			NextWakeLabel:  lbl,
			Reason:         fmt.Sprintf("Hẹn bật %s · %s %02dh%s", wakeHHMM, TournamentName(nextFuture.tourType), nextFuture.hour, dayTxt),
		}
	}

	return SlotDecision{
		ShouldBeOnline: false,
		ActiveTourType: -1,
		ActiveHour:     -1,
		Reason:         "Không có khung giải hợp lệ trong khung giờ đã cài",
	}
}
