package model

import (
	"fmt"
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

// ComputeScheduleInfo tính trạng thái trực quan & đếm ngược tới mốc kế tiếp của giải ĐHVT theo giờ server VN (UTC+7).
func ComputeScheduleInfo(t int, now time.Time) ScheduleInfo {
	now = now.In(VietnamZone)
	t = ClampTournamentType(t)
	info := ScheduleInfo{
		TournamentType: t,
		TournamentName: TournamentName(t),
		HoursText:      TournamentHoursText(t),
		ServerClock:    now.Format("15:04:05"),
	}
	h, m, s := now.Hour(), now.Minute(), now.Second()
	if IsSlotHour(t, h) {
		if m < 25 {
			info.Phase = "register"
			info.PhaseLabel = fmt.Sprintf("Đang mở ghi danh %02d:00–%02d:24", h, h)
			info.NextEventLabel = fmt.Sprintf("Chốt đăng ký %02d:25", h)
			info.CountdownSec = (25-m)*60 - s
			return info
		}
		if m < 30 {
			info.Phase = "summon"
			info.PhaseLabel = fmt.Sprintf("Tập kết cạnh NPC 23 chờ lên đài (%02d:30)", h)
			info.NextEventLabel = fmt.Sprintf("Lên đài %02d:30", h)
			info.CountdownSec = (30-m)*60 - s
			return info
		}
		if m < 45 {
			info.Phase = "fighting"
			info.PhaseLabel = fmt.Sprintf("Đang thi đấu giải %s (%02dh)", info.TournamentName, h)
			info.NextEventLabel = fmt.Sprintf("Kết thúc khung %02d:45", h)
			info.CountdownSec = (45-m)*60 - s
			return info
		}
	}

	// Tìm khung giờ tiếp theo
	hrs := TournamentHours[t]
	nextH := -1
	addDay := 0
	for _, cand := range hrs {
		if cand > h {
			nextH = cand
			break
		}
	}
	if nextH < 0 {
		nextH = hrs[0]
		addDay = 1
	}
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
	info.PhaseLabel = fmt.Sprintf("Chờ giải %s lúc %02d:00%s", info.TournamentName, nextH, dayTxt)
	info.NextEventLabel = fmt.Sprintf("Mở ghi danh %02d:00%s", nextH, dayTxt)
	info.CountdownSec = rem
	return info
}
