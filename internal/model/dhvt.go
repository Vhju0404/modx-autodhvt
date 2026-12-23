package model

import (
	"fmt"
	"sort"
	"strings"
	"time"
)

var TournamentNames = [5]string{
	"Nhi đồng",
	"Siêu cấp 1",
	"Siêu cấp 2",
	"Siêu cấp 3",
	"Ngoại hạng",
}

var TournamentHours = [5][]int{
	{8, 14, 18},
	{9, 13, 19},
	{10, 15, 20},
	{11, 16, 21},
	{12, 17, 22, 23},
}

var AllowedSupportSkills = []int{6, 8, 12, 13, 19, 20, 21, 22, 23}

func ClampTournamentType(t int) int {
	if t < 0 {
		return 0
	}
	if t > 4 {
		return 4
	}
	return t
}

func TournamentName(t int) string {
	return TournamentNames[ClampTournamentType(t)]
}

func TournamentHoursText(t int) string {
	hrs := TournamentHours[ClampTournamentType(t)]
	parts := make([]string, len(hrs))
	for i, h := range hrs {
		parts[i] = fmt.Sprintf("%dh", h)
	}
	return strings.Join(parts, ", ")
}

// NormalizeTournamentTypes chuẩn hóa danh sách giải ĐHVT đã chọn (lọc 0..4, khử trùng, sắp xếp tăng dần; luôn >= 1 giải).
func NormalizeTournamentTypes(in []int, fallback int) []int {
	var seen [5]bool
	out := make([]int, 0, 5)
	for _, v := range in {
		if v >= 0 && v <= 4 && !seen[v] {
			seen[v] = true
			out = append(out, v)
		}
	}
	if len(out) == 0 {
		out = append(out, ClampTournamentType(fallback))
	}
	sort.Ints(out)
	return out
}

func (s Settings) SelectedTournamentTypes() []int {
	return NormalizeTournamentTypes(s.TournamentTypes, s.TournamentType)
}

func TournamentNamesText(types []int) string {
	ts := NormalizeTournamentTypes(types, 4)
	if len(ts) == 5 {
		return "Tất cả 5 giải"
	}
	parts := make([]string, len(ts))
	for i, t := range ts {
		parts[i] = TournamentName(t)
	}
	return strings.Join(parts, ", ")
}

func TournamentHoursTextMulti(types []int) string {
	ts := NormalizeTournamentTypes(types, 4)
	if len(ts) == 5 {
		return "8h–23h (mọi khung)"
	}
	seen := make(map[int]bool, 16)
	hrs := make([]int, 0, 16)
	for _, t := range ts {
		for _, h := range TournamentHours[t] {
			if !seen[h] {
				seen[h] = true
				hrs = append(hrs, h)
			}
		}
	}
	sort.Ints(hrs)
	parts := make([]string, len(hrs))
	for i, h := range hrs {
		parts[i] = fmt.Sprintf("%dh", h)
	}
	return strings.Join(parts, ", ")
}

func ActiveTournamentForHour(types []int, hour int) (int, bool) {
	ts := NormalizeTournamentTypes(types, 4)
	for _, t := range ts {
		if IsSlotHour(t, hour) {
			return t, true
		}
	}
	return -1, false
}

func IsSlotHour(t, hour int) bool {
	for _, h := range TournamentHours[ClampTournamentType(t)] {
		if h == hour {
			return true
		}
	}
	return false
}

func NormalizeRole(raw string) string {
	if strings.EqualFold(strings.TrimSpace(raw), RoleFeeder) {
		return RoleFeeder
	}
	return RoleFighter
}

func NormalizeAfterLossMode(raw string) string {
	if strings.EqualFold(strings.TrimSpace(raw), AfterLossStop) {
		return AfterLossStop
	}
	return AfterLossNextSlot
}

func NormalizeSupportSkills(in []int) []int {
	if in == nil {
		return append([]int(nil), AllowedSupportSkills...)
	}
	allowed := make(map[int]bool, len(AllowedSupportSkills))
	for _, id := range AllowedSupportSkills {
		allowed[id] = true
	}
	seen := make(map[int]bool, len(in))
	out := make([]int, 0, len(in))
	for _, id := range in {
		if allowed[id] && !seen[id] {
			seen[id] = true
			out = append(out, id)
		}
	}
	return out
}

func NormalizeServerID(raw string) string {
	s := strings.ToLower(strings.TrimSpace(raw))
	s = strings.ReplaceAll(s, " ", "")
	s = strings.ReplaceAll(s, "_", "")
	s = strings.ReplaceAll(s, "-", "")
	if s == "" {
		return "sv1"
	}
	if strings.HasPrefix(s, "vutru") || strings.HasPrefix(s, "vũtrụ") {
		num := strings.TrimPrefix(strings.TrimPrefix(s, "vutru"), "vũtrụ")
		if num != "" {
			return "sv" + num
		}
	}
	if strings.HasPrefix(s, "supper") {
		s = "super" + strings.TrimPrefix(s, "supper")
	}
	if strings.HasPrefix(s, "server") {
		s = "sv" + strings.TrimPrefix(s, "server")
	}
	if len(s) >= 1 && len(s) <= 2 {
		allNum := true
		for i := 0; i < len(s); i++ {
			if s[i] < '0' || s[i] > '9' {
				allNum = false
				break
			}
		}
		if allNum {
			return "sv" + s
		}
	}
	return s
}

// VietnamZone là múi giờ chuẩn máy chủ NRO TeaMobi (UTC+7), bất kể Windows/VPS đặt UTC+8 hay UTC+0.
var VietnamZone = time.FixedZone("ICT", 7*3600)

func NowVietnam() time.Time {
	return time.Now().In(VietnamZone)
}

func CurrentSlotKey(now time.Time, t int) string {
	vn := now.In(VietnamZone)
	return fmt.Sprintf("%04d-%02d-%02d@%02d#%d", vn.Year(), int(vn.Month()), vn.Day(), vn.Hour(), ClampTournamentType(t))
}

func DayKey(now time.Time) string {
	vn := now.In(VietnamZone)
	return fmt.Sprintf("%04d-%02d-%02d", vn.Year(), int(vn.Month()), vn.Day())
}

// ComputeScheduleInfo tính trạng thái lịch 1 giải ĐHVT (giữ tương thích ngược).
func ComputeScheduleInfo(t int, now time.Time) ScheduleInfo {
	return ComputeScheduleInfoMulti([]int{ClampTournamentType(t)}, now)
}

// ComputeScheduleInfoMulti tính trạng thái trực quan & đếm ngược tới mốc kế tiếp trên toàn bộ các giải ĐHVT đã chọn (UTC+7).
func ComputeScheduleInfoMulti(types []int, now time.Time) ScheduleInfo {
	now = now.In(VietnamZone)
	ts := NormalizeTournamentTypes(types, 4)
	info := ScheduleInfo{
		TournamentType:  ts[0],
		TournamentTypes: ts,
		TournamentName:  TournamentNamesText(ts),
		HoursText:       TournamentHoursTextMulti(ts),
		ServerClock:     now.Format("15:04:05"),
	}
	h, m, s := now.Hour(), now.Minute(), now.Second()
	if activeT, ok := ActiveTournamentForHour(ts, h); ok && m < 45 {
		info.TournamentType = activeT
		activeName := TournamentName(activeT)
		if m < 25 {
			info.Phase = "register"
			info.PhaseLabel = fmt.Sprintf("Đang mở ghi danh %s %02d:00–%02d:24", activeName, h, h)
			info.NextEventLabel = fmt.Sprintf("Chốt ĐK %s %02d:25", activeName, h)
			info.CountdownSec = (25-m)*60 - s
			return info
		}
		if m < 30 {
			info.Phase = "summon"
			info.PhaseLabel = fmt.Sprintf("Tập kết cạnh NPC 23 · %s (%02d:30)", activeName, h)
			info.NextEventLabel = fmt.Sprintf("Lên đài %s %02d:30", activeName, h)
			info.CountdownSec = (30-m)*60 - s
			return info
		}
		info.Phase = "fighting"
		info.PhaseLabel = fmt.Sprintf("Đang thi đấu giải %s (%02dh)", activeName, h)
		info.NextEventLabel = fmt.Sprintf("Kết thúc khung %02d:45", h)
		info.CountdownSec = (45-m)*60 - s
		return info
	}

	// Tìm khung giờ gần nhất tiếp theo trong toàn bộ các giải đã chọn
	nextH := 99
	nextT := ts[0]
	addDay := 0
	for _, t := range ts {
		for _, cand := range TournamentHours[t] {
			if cand > h && cand < nextH {
				nextH = cand
				nextT = t
			}
		}
	}
	if nextH == 99 {
		addDay = 1
		for _, t := range ts {
			for _, cand := range TournamentHours[t] {
				if cand < nextH {
					nextH = cand
					nextT = t
				}
			}
		}
	}
	info.TournamentType = nextT
	nextName := TournamentName(nextT)
	target := time.Date(now.Year(), now.Month(), now.Day()+addDay, nextH, 0, 0, 0, now.Location())
	rem := int(target.Sub(now).Seconds())
	if rem < 0 {
		rem = 0
	}
	dayTxt := ""
	if addDay > 0 {
		dayTxt = " ngày mai"
	}
	info.Phase = "waiting"
	info.PhaseLabel = fmt.Sprintf("Chờ giải %s lúc %02d:00%s", nextName, nextH, dayTxt)
	info.NextEventLabel = fmt.Sprintf("Mở %s %02d:00%s", nextName, nextH, dayTxt)
	info.CountdownSec = rem
	return info
}
