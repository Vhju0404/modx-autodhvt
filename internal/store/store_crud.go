package store

import (
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"strings"
	"time"

	"auto-dhvt/internal/model"
)

func newID(prefix string) string {
	b := make([]byte, 4)
	_, _ = rand.Read(b)
	return fmt.Sprintf("%s_%x_%d", prefix, b, time.Now().UnixNano()%100000)
}

func cloneAccount(acc model.Account, includePassword bool) model.Account {
	cp := acc
	if len(acc.ChampionDays) > 0 {
		cp.ChampionDays = make(map[int]string, len(acc.ChampionDays))
		for k, v := range acc.ChampionDays {
			cp.ChampionDays[k] = v
		}
	}
	if !includePassword {
		cp.Password = ""
		cp.PasswordEnc = ""
	}
	return cp
}

func (s *Store) GetAccounts() []model.Account {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.Account, len(s.Accounts))
	for i, a := range s.Accounts {
		out[i] = cloneAccount(a, false)
	}
	return out
}

func (s *Store) GetAccountWithPassword(id string) (model.Account, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, a := range s.Accounts {
		if a.ID == id {
			return cloneAccount(a, true), true
		}
	}
	return model.Account{}, false
}

func (s *Store) UpsertAccount(acc model.Account) (model.Account, error) {
	acc = NormalizeAccount(acc)
	if acc.Username == "" {
		return model.Account{}, errors.New("tên tài khoản không được để trống")
	}
	s.mu.Lock()
	defer s.mu.Unlock()

	if acc.ID != "" {
		for i := range s.Accounts {
			if s.Accounts[i].ID == acc.ID {
				prev := s.Accounts[i]
				if acc.Password == "" {
					acc.Password = prev.Password
					acc.PasswordEnc = prev.PasswordEnc
				}
				acc.CreatedAt = prev.CreatedAt
				if acc.CharID == 0 {
					acc.CharID = prev.CharID
					acc.CharName = prev.CharName
				}
				if acc.Power == 0 {
					acc.Power = prev.Power
				}
				if acc.TaskID == 0 {
					acc.TaskID = prev.TaskID
					acc.TaskIndex = prev.TaskIndex
					acc.TaskCount = prev.TaskCount
				}
				if acc.TotalWins == 0 && acc.TotalLosses == 0 && acc.TotalRounds == 0 {
					acc.TotalWins = prev.TotalWins
					acc.TotalLosses = prev.TotalLosses
					acc.TotalRounds = prev.TotalRounds
				}
				if acc.RegisteredSlot == "" {
					acc.RegisteredSlot = prev.RegisteredSlot
				}
				if acc.LastFinishedSlot == "" {
					acc.LastFinishedSlot = prev.LastFinishedSlot
				}
				if acc.ChampionDay == "" {
					acc.ChampionDay = prev.ChampionDay
				}
				if len(acc.ChampionDays) == 0 && len(prev.ChampionDays) > 0 {
					acc.ChampionDays = make(map[int]string, len(prev.ChampionDays))
					for k, v := range prev.ChampionDays {
						acc.ChampionDays[k] = v
					}
				}
				s.Accounts[i] = acc
				if err := s.saveAccountsLocked(); err != nil {
					return model.Account{}, err
				}
				return cloneAccount(acc, false), nil
			}
		}
	}

	if acc.Password == "" {
		return model.Account{}, errors.New("mật khẩu không được để trống")
	}
	for i := range s.Accounts {
		if strings.EqualFold(s.Accounts[i].Username, acc.Username) && strings.EqualFold(s.Accounts[i].Server, acc.Server) {
			s.Accounts[i].Password = acc.Password
			s.Accounts[i].ProxyID = acc.ProxyID
			s.Accounts[i].CustomProxy = acc.CustomProxy
			s.Accounts[i].DhvtRole = acc.DhvtRole
			s.Accounts[i].Tag = acc.Tag
			s.Accounts[i].Note = acc.Note
			s.Accounts[i].Enabled = acc.Enabled
			if err := s.saveAccountsLocked(); err != nil {
				return model.Account{}, err
			}
			return cloneAccount(s.Accounts[i], false), nil
		}
	}

	acc.ID = newID("acc")
	acc.CreatedAt = model.NowMs()
	s.Accounts = append(s.Accounts, acc)
	if err := s.saveAccountsLocked(); err != nil {
		return model.Account{}, err
	}
	return cloneAccount(acc, false), nil
}

func (s *Store) DeleteAccounts(ids []string) (int, error) {
	if len(ids) == 0 {
		return 0, nil
	}
	del := make(map[string]bool, len(ids))
	for _, id := range ids {
		del[id] = true
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	kept := make([]model.Account, 0, len(s.Accounts))
	removed := 0
	for _, a := range s.Accounts {
		if del[a.ID] {
			removed++
			continue
		}
		kept = append(kept, a)
	}
	s.Accounts = kept
	if err := s.saveAccountsLocked(); err != nil {
		return 0, err
	}
	return removed, nil
}

// SetAccountsRole gán nhanh vai trò fighter (Acc Đánh) hoặc feeder (Acc Kẹp) cho danh sách tài khoản.
func (s *Store) SetAccountsRole(ids []string, role string) (int, error) {
	role = model.NormalizeRole(role)
	idSet := make(map[string]bool, len(ids))
	for _, id := range ids {
		idSet[id] = true
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	n := 0
	for i := range s.Accounts {
		if len(idSet) > 0 && !idSet[s.Accounts[i].ID] {
			continue
		}
		s.Accounts[i].DhvtRole = role
		n++
	}
	if err := s.saveAccountsLocked(); err != nil {
		return 0, err
	}
	return n, nil
}

// UpdateAccountCharStats cập nhật nhanh thông tin nhân vật / SM / mốc NV từ telemetry.
func (s *Store) UpdateAccountCharStats(accountID string, charID int, charName string, power int64, taskID, taskIndex, taskCount int) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Accounts {
		if s.Accounts[i].ID != accountID {
			continue
		}
		changed := false
		if charID > 0 && s.Accounts[i].CharID != charID {
			s.Accounts[i].CharID = charID
			changed = true
		}
		if strings.TrimSpace(charName) != "" && s.Accounts[i].CharName != strings.TrimSpace(charName) {
			s.Accounts[i].CharName = strings.TrimSpace(charName)
			changed = true
		}
		if power > 0 && s.Accounts[i].Power != power {
			s.Accounts[i].Power = power
			changed = true
		}
		if taskID > 0 && (s.Accounts[i].TaskID != taskID || s.Accounts[i].TaskIndex != taskIndex || s.Accounts[i].TaskCount != taskCount) {
			s.Accounts[i].TaskID = taskID
			s.Accounts[i].TaskIndex = taskIndex
			s.Accounts[i].TaskCount = taskCount
			changed = true
		}
		if changed {
			_ = s.saveAccountsLocked()
		}
		return
	}
}

// RecordDhvtEvent lưu sự kiện ĐHVT (đăng ký, lên đài, thắng, thua, vô địch) + ghi lịch sử.
func (s *Store) RecordDhvtEvent(accountID string, charID int, charName, kind, slot string, tType, round, wins, losses int, message string) (model.Account, bool) {
	s.mu.Lock()
	defer s.mu.Unlock()
	now := model.NowMs()

	for i := range s.Accounts {
		if s.Accounts[i].ID != accountID {
			continue
		}
		if charID > 0 {
			s.Accounts[i].CharID = charID
		}
		if strings.TrimSpace(charName) != "" {
			s.Accounts[i].CharName = strings.TrimSpace(charName)
		}
		switch kind {
		case "registered":
			s.Accounts[i].RegisteredSlot = slot
		case "ring_enter":
			s.Accounts[i].TotalRounds++
		case "round_win":
			s.Accounts[i].TotalWins++
		case "round_loss":
			s.Accounts[i].TotalLosses++
			if strings.TrimSpace(slot) != "" {
				s.Accounts[i].LastFinishedSlot = strings.TrimSpace(slot)
			}
		case "register_failed", "slot_closed":
			if strings.TrimSpace(slot) != "" {
				s.Accounts[i].LastFinishedSlot = strings.TrimSpace(slot)
			}
		case "champion":
			champDay := model.DayKey(model.NowVietnam())
			if idx := strings.IndexByte(slot, '@'); idx == 10 {
				champDay = slot[:idx]
			}
			s.Accounts[i].ChampionDay = champDay
			if s.Accounts[i].ChampionDays == nil {
				s.Accounts[i].ChampionDays = make(map[int]string, 5)
			}
			s.Accounts[i].ChampionDays[model.ClampTournamentType(tType)] = champDay
			if strings.TrimSpace(slot) != "" {
				s.Accounts[i].LastFinishedSlot = strings.TrimSpace(slot)
			}
		}
		s.Accounts[i].LastRunAt = now
		if strings.TrimSpace(message) != "" {
			s.Accounts[i].LastStatusNote = strings.TrimSpace(message)
		}

		s.History = append(s.History, model.DhvtHistoryRecord{
			ID:             newID("dh"),
			Timestamp:      now,
			Server:         s.Accounts[i].Server,
			AccountID:      accountID,
			Username:       s.Accounts[i].Username,
			CharID:         s.Accounts[i].CharID,
			CharName:       s.Accounts[i].CharName,
			Kind:           kind,
			TournamentName: model.TournamentName(tType),
			Slot:           slot,
			Round:          round,
			Wins:           wins,
			Losses:         losses,
			Message:        strings.TrimSpace(message),
		})
		_ = s.saveAccountsLocked()
		_ = s.saveHistoryLocked()
		return cloneAccount(s.Accounts[i], false), true
	}
	return model.Account{}, false
}

// SetAccountStatusNote lưu ghi chú lỗi/trạng thái gần nhất cho tài khoản.
func (s *Store) SetAccountStatusNote(accountID, note string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Accounts {
		if s.Accounts[i].ID == accountID {
			s.Accounts[i].LastStatusNote = strings.TrimSpace(note)
			s.Accounts[i].LastRunAt = model.NowMs()
			_ = s.saveAccountsLocked()
			return
		}
	}
}

// MarkAccountDone cập nhật trạng thái hoàn tất ĐHVT (xong NV 20 hoặc dừng sau thua).
func (s *Store) MarkAccountDone(accountID string, charID int, charName, reason, note string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Accounts {
		if s.Accounts[i].ID != accountID {
			continue
		}
		if charID > 0 {
			s.Accounts[i].CharID = charID
		}
		if strings.TrimSpace(charName) != "" {
			s.Accounts[i].CharName = strings.TrimSpace(charName)
		}
		s.Accounts[i].DhvtDone = true
		s.Accounts[i].LastRunAt = model.NowMs()
		if strings.TrimSpace(note) != "" {
			s.Accounts[i].LastStatusNote = strings.TrimSpace(note)
		}
		tourLabel := model.TournamentNamesText(s.Settings.SelectedTournamentTypes())
		if activeT, ok := model.ActiveTournamentForHour(s.Settings.SelectedTournamentTypes(), model.NowVietnam().Hour()); ok {
			tourLabel = model.TournamentName(activeT)
		}
		s.History = append(s.History, model.DhvtHistoryRecord{
			ID:             newID("dh"),
			Timestamp:      model.NowMs(),
			Server:         s.Accounts[i].Server,
			AccountID:      accountID,
			Username:       s.Accounts[i].Username,
			CharID:         s.Accounts[i].CharID,
			CharName:       s.Accounts[i].CharName,
			Kind:           reason,
			TournamentName: tourLabel,
			Wins:           s.Accounts[i].TotalWins,
			Losses:         s.Accounts[i].TotalLosses,
			Message:        strings.TrimSpace(note),
		})
		_ = s.saveAccountsLocked()
		_ = s.saveHistoryLocked()
		return
	}
}

// ResetAccountProgress xóa trạng thái hoàn tất/thắng-thua/đăng ký để chạy lại từ đầu.
func (s *Store) ResetAccountProgress(ids []string, all bool) (int, error) {
	idSet := make(map[string]bool, len(ids))
	for _, id := range ids {
		idSet[id] = true
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	n := 0
	for i := range s.Accounts {
		if !all && !idSet[s.Accounts[i].ID] {
			continue
		}
		s.Accounts[i].DhvtDone = false
		s.Accounts[i].RegisteredSlot = ""
		s.Accounts[i].LastFinishedSlot = ""
		s.Accounts[i].ChampionDay = ""
		s.Accounts[i].ChampionDays = nil
		s.Accounts[i].TotalWins = 0
		s.Accounts[i].TotalLosses = 0
		s.Accounts[i].TotalRounds = 0
		s.Accounts[i].LastStatusNote = ""
		n++
	}
	if err := s.saveAccountsLocked(); err != nil {
		return 0, err
	}
	return n, nil
}

// --- Servers & Proxies ---

func (s *Store) GetServers() []model.ServerConfig {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.ServerConfig, len(s.Servers))
	copy(out, s.Servers)
	return out
}

func (s *Store) ResolveServer(id string) (model.ServerConfig, bool) {
	norm := model.NormalizeServerID(id)
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, sv := range s.Servers {
		if strings.EqualFold(sv.ID, norm) || strings.EqualFold(sv.ID, id) {
			return sv, true
		}
	}
	return model.ServerConfig{}, false
}

func (s *Store) UpsertServer(sv model.ServerConfig) (model.ServerConfig, error) {
	sv.ID = strings.ToLower(strings.TrimSpace(sv.ID))
	sv.Name = strings.TrimSpace(sv.Name)
	sv.Host = strings.TrimSpace(sv.Host)
	if sv.ID == "" || sv.Host == "" || sv.Port <= 0 || sv.Port > 65535 {
		return model.ServerConfig{}, errors.New("thông tin máy chủ không hợp lệ")
	}
	if sv.Name == "" {
		sv.Name = sv.ID
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	found := false
	for i := range s.Servers {
		if strings.EqualFold(s.Servers[i].ID, sv.ID) {
			s.Servers[i] = sv
			found = true
			break
		}
	}
	if !found {
		s.Servers = append(s.Servers, sv)
	}
	return sv, s.saveServersLocked()
}

func (s *Store) GetProxies() []model.ProxyItem {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.ProxyItem, len(s.Proxies))
	copy(out, s.Proxies)
	return out
}

func proxyDedupKey(p model.ProxyItem) string {
	return strings.ToLower(fmt.Sprintf("%s:%d:%s", strings.TrimSpace(p.Host), p.Port, strings.TrimSpace(p.Username)))
}

func (s *Store) AddProxies(items []model.ProxyItem) (int, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	seen := make(map[string]bool, len(s.Proxies))
	for _, p := range s.Proxies {
		seen[proxyDedupKey(p)] = true
	}
	added := 0
	for _, it := range items {
		k := proxyDedupKey(it)
		if strings.TrimSpace(it.Host) == "" || it.Port <= 0 || seen[k] {
			continue
		}
		seen[k] = true
		if it.ID == "" {
			it.ID = newID("px")
		}
		if it.Type == "" {
			it.Type = "http"
		}
		if it.Status == "" {
			it.Status = "unknown"
		}
		s.Proxies = append(s.Proxies, it)
		added++
	}
	if err := s.saveProxiesLocked(); err != nil {
		return 0, err
	}
	return added, nil
}

func (s *Store) SaveProxiesChecked(checked []model.ProxyItem) error {
	byID := make(map[string]model.ProxyItem, len(checked))
	for _, p := range checked {
		byID[p.ID] = p
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	now := model.NowMs()
	for i := range s.Proxies {
		if upd, ok := byID[s.Proxies[i].ID]; ok {
			if upd.Type == "http" || upd.Type == "socks5" {
				s.Proxies[i].Type = upd.Type
			}
			s.Proxies[i].Status = upd.Status
			s.Proxies[i].PingMs = upd.PingMs
			s.Proxies[i].LastCheckAt = now
		}
	}
	return s.saveProxiesLocked()
}

func (s *Store) UpdateProxyCheck(id, pType, status string, pingMs int64) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Proxies {
		if s.Proxies[i].ID == id {
			if pType == "http" || pType == "socks5" {
				s.Proxies[i].Type = pType
			}
			s.Proxies[i].Status = status
			s.Proxies[i].PingMs = pingMs
			s.Proxies[i].LastCheckAt = model.NowMs()
			_ = s.saveProxiesLocked()
			return
		}
	}
}

func (s *Store) DeleteProxies(ids []string) (int, error) {
	del := make(map[string]bool, len(ids))
	for _, id := range ids {
		del[id] = true
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	kept := make([]model.ProxyItem, 0, len(s.Proxies))
	removed := 0
	for _, p := range s.Proxies {
		if del[p.ID] {
			removed++
			continue
		}
		kept = append(kept, p)
	}
	s.Proxies = kept
	return removed, s.saveProxiesLocked()
}

func (s *Store) FindProxy(id string) (model.ProxyItem, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, p := range s.Proxies {
		if p.ID == id {
			return p, true
		}
	}
	return model.ProxyItem{}, false
}

// AssignProxiesRoundRobin gán proxy vòng tròn cho danh sách tài khoản (ưu tiên LIVE trước, chỉ dùng unknown khi chưa có LIVE, luôn bỏ DIE).
func (s *Store) AssignProxiesRoundRobin(accountIDs []string, maxPerProxy int) (int, error) {
	if maxPerProxy < 1 {
		maxPerProxy = 5
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	var livePool, unknownPool []model.ProxyItem
	for _, p := range s.Proxies {
		switch strings.ToLower(strings.TrimSpace(p.Status)) {
		case "live":
			livePool = append(livePool, p)
		case "die":
			continue
		default:
			unknownPool = append(unknownPool, p)
		}
	}
	pool := livePool
	if len(pool) == 0 {
		pool = unknownPool
	}
	if len(pool) == 0 {
		return 0, errors.New("chưa có proxy khả dụng trong danh sách")
	}
	target := make(map[string]bool, len(accountIDs))
	for _, id := range accountIDs {
		target[id] = true
	}
	updated := 0
	idx := 0
	for i := range s.Accounts {
		if len(target) > 0 && !target[s.Accounts[i].ID] {
			continue
		}
		s.Accounts[i].ProxyID = pool[(idx/maxPerProxy)%len(pool)].ID
		s.Accounts[i].CustomProxy = ""
		idx++
		updated++
	}
	return updated, s.saveAccountsLocked()
}

func hexRand(n int) string {
	b := make([]byte, n)
	_, _ = rand.Read(b)
	return hex.EncodeToString(b)
}
