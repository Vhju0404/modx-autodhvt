package manager

import (
	"errors"
	"fmt"
	"strings"
	"time"

	"auto-dhvt/internal/model"
	"auto-dhvt/internal/proxy"
)

// resolveBaseProxyItem phân giải proxy gốc cho 1 tài khoản (1-1 với reg-up-vao-pt + fail-closed):
//   - CustomProxy riêng: dùng ngay (sai định dạng -> fail-closed).
//   - ProxyID == "home": chạy Mạng gốc.
//   - ProxyID chỉ định cụ thể: dùng proxy đó; nếu DIE & bật AutoRotateProxy -> xoay sang proxy LIVE khác; ngược lại fail-closed.
//   - ProxyID == "" hoặc "auto": nếu kho rỗng -> Mạng gốc; nếu có proxy trong kho -> tự động chia theo MaxAccPerProxy (mặc định 5 acc / 1 IP), toàn bộ DIE -> fail-closed!
func (m *Manager) resolveBaseProxyItem(acc model.Account, cfg model.Settings) (model.ProxyItem, bool, string, error) {
	if cp := strings.TrimSpace(acc.CustomProxy); cp != "" && !strings.EqualFold(cp, "home") && !strings.EqualFold(cp, "direct") {
		parsed, err := proxy.ParseLine(cp, "http")
		if err != nil {
			return model.ProxyItem{}, false, "", fmt.Errorf("proxy riêng sai định dạng (chặn fail-closed): %w", err)
		}
		return parsed, true, "(riêng)", nil
	}
	pid := strings.TrimSpace(acc.ProxyID)
	if strings.EqualFold(pid, "home") || strings.EqualFold(pid, "direct") {
		return model.ProxyItem{}, false, "Mạng gốc", nil
	}

	proxies := m.store.GetProxies()
	if len(proxies) == 0 {
		if pid != "" && !strings.EqualFold(pid, "auto") {
			return model.ProxyItem{}, false, "", fmt.Errorf("không tìm thấy proxy %s (chặn fail-closed)", pid)
		}
		return model.ProxyItem{}, false, "Mạng gốc", nil
	}

	// Chỉ định 1 proxy cụ thể
	if pid != "" && !strings.EqualFold(pid, "auto") {
		found := false
		for _, p := range proxies {
			if p.ID == pid {
				found = true
				if p.Status != "die" {
					return p, true, "", nil
				}
				if !cfg.AutoRotateProxy {
					return model.ProxyItem{}, false, "", fmt.Errorf("proxy %s đang DIE (chặn fail-closed)", p.Raw)
				}
				break
			}
		}
		if !found && !cfg.AutoRotateProxy {
			return model.ProxyItem{}, false, "", fmt.Errorf("không tìm thấy proxy %s (chặn fail-closed)", pid)
		}
	}

	// Tự động chia theo MaxAccPerProxy (mặc định 5 acc / 1 IP) từ tập proxy khả dụng (SSOT ưu tiên LIVE, cấm DIE)
	candidates := proxy.SelectAvailableProxies(proxies)
	if len(candidates) == 0 {
		return model.ProxyItem{}, false, "", errors.New("tất cả proxy trong kho đều DIE (chặn fail-closed, không rơi về IP thật)")
	}

	maxPer := cfg.MaxAccPerProxy
	if maxPer <= 0 {
		maxPer = 5
	}
	accs := m.store.GetAccounts()
	accIdx := 0
	for i, a := range accs {
		if a.ID == acc.ID {
			accIdx = i
			break
		}
	}
	chosen := candidates[(accIdx/maxPer)%len(candidates)]
	return chosen, true, "", nil
}

// applyStickySession cấp mã phiên Sticky 8 ký tự riêng cho từng acc nếu proxy là mẫu Residential Sticky (-session-xxxx).
func (m *Manager) applyStickySession(accID string, item model.ProxyItem, suffix string) (model.ProxyItem, string) {
	if !proxy.IsStickyTemplate(item.Username) {
		lbl := fmt.Sprintf("%s:%d", item.Host, item.Port)
		if suffix != "" {
			lbl += " " + suffix
		}
		return item, lbl
	}
	m.stickyMu.Lock()
	sid := m.stickySessions[accID]
	if sid == "" {
		sid = proxy.NewSessionID()
		m.stickySessions[accID] = sid
	}
	m.stickyMu.Unlock()
	out := proxy.WithStickySession(item, sid)
	lbl := proxy.StickyLabel(out)
	if suffix != "" {
		lbl += " " + suffix
	}
	return out, lbl
}

// rotateStickySessionForAccount sinh mã phiên Sticky mới cho acc khi gặp lỗi mạng / giới hạn IP.
func (m *Manager) rotateStickySessionForAccount(accID string) string {
	sid := proxy.NewSessionID()
	m.stickyMu.Lock()
	m.stickySessions[accID] = sid
	m.stickyMu.Unlock()
	return sid
}

// resolveProxyForAccount trả về chuỗi proxy chuẩn (host:port:user:pass), loại (http/socks5), nhãn an toàn và IP bucket key.
func (m *Manager) resolveProxyForAccount(acc model.Account) (raw, ptype, label, ipBucket string, err error) {
	cfg := m.store.GetSettings()
	item, hasProxy, suffix, rErr := m.resolveBaseProxyItem(acc, cfg)
	if rErr != nil {
		return "", "", "", "", rErr
	}
	if !hasProxy {
		return "", "", "Mạng gốc", "home", nil
	}
	out, lbl := m.applyStickySession(acc.ID, item, suffix)
	bucket := strings.ToLower(fmt.Sprintf("%s:%d", out.Host, out.Port))
	if proxy.IsStickyTemplate(item.Username) {
		bucket = "sticky:" + acc.ID
	}
	return proxy.FormatForClient(out), out.Type, lbl, bucket, nil
}

// ipBucketForBatch xác định nhóm IP của tài khoản để khóa cứng trần 5 acc / 1 IP tĩnh (và 4 acc trên IP Mạng gốc).
func (m *Manager) ipBucketForBatch(acc model.Account, cfg model.Settings) string {
	item, hasProxy, _, err := m.resolveBaseProxyItem(acc, cfg)
	if err != nil || !hasProxy {
		return "home"
	}
	if proxy.IsStickyTemplate(item.Username) {
		return "sticky:" + acc.ID
	}
	return strings.ToLower(fmt.Sprintf("%s:%d", item.Host, item.Port))
}

// reserveSameIPSlot giãn nhịp bắt tay login tối thiểu 1200ms giữa 2 tab trên cùng 1 IP/Proxy (1-1 reg-up-vao-pt).
func (m *Manager) reserveSameIPSlot(ipBucket string) time.Duration {
	key := strings.ToLower(strings.TrimSpace(ipBucket))
	if key == "" {
		key = "home"
	}
	const minGap = 1200 * time.Millisecond
	m.mu.Lock()
	defer m.mu.Unlock()
	if m.lastLaunchByIP == nil {
		m.lastLaunchByIP = make(map[string]time.Time)
	}
	now := time.Now()
	slot := now
	if prev, ok := m.lastLaunchByIP[key]; ok && prev.Add(minGap).After(now) {
		slot = prev.Add(minGap)
	}
	m.lastLaunchByIP[key] = slot
	if slot.After(now) {
		return slot.Sub(now)
	}
	return 0
}
