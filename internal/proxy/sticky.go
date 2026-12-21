package proxy

import (
	"crypto/rand"
	"fmt"
	"regexp"
	"strings"

	"auto-dhvt/internal/model"
)

const sessionAlphabet = "abcdefghijklmnopqrstuvwxyz0123456789"

var (
	reDashSession       = regexp.MustCompile(`(?i)(-session-)([a-z0-9]+)`)
	reUnderscoreSession = regexp.MustCompile(`(?i)(_session_)([a-z0-9]+)`)
	rePlaceholderSess   = regexp.MustCompile(`(?i)\{session\}`)
)

// IsStickyTemplate kiểm tra username proxy có chứa mã phiên Sticky (vd FlashProxy `-session-xxxxxxxx`) không.
func IsStickyTemplate(username string) bool {
	u := strings.TrimSpace(username)
	if u == "" {
		return false
	}
	return reDashSession.MatchString(u) || reUnderscoreSession.MatchString(u) || rePlaceholderSess.MatchString(u)
}

// NewSessionID sinh mã phiên 8 ký tự [a-z0-9] bằng crypto/rand cho Residential Sticky Proxy.
func NewSessionID() string {
	var raw [8]byte
	if _, err := rand.Read(raw[:]); err != nil {
		return "sess0001"
	}
	var b strings.Builder
	b.Grow(8)
	for _, v := range raw {
		b.WriteByte(sessionAlphabet[int(v)%len(sessionAlphabet)])
	}
	return b.String()
}

// WithStickySession thay mã phiên Sticky trong Username bằng sessionID mới (giữ nguyên host/port/password).
func WithStickySession(item model.ProxyItem, sessionID string) model.ProxyItem {
	sid := strings.ToLower(strings.TrimSpace(sessionID))
	if sid == "" || !IsStickyTemplate(item.Username) {
		return item
	}
	out := item
	switch {
	case reDashSession.MatchString(out.Username):
		out.Username = reDashSession.ReplaceAllString(out.Username, "${1}"+sid)
	case reUnderscoreSession.MatchString(out.Username):
		out.Username = reUnderscoreSession.ReplaceAllString(out.Username, "${1}"+sid)
	case rePlaceholderSess.MatchString(out.Username):
		out.Username = rePlaceholderSess.ReplaceAllString(out.Username, sid)
	}
	out.Raw = FormatForClient(out)
	return out
}

// ExtractStickySession trích mã phiên hiện tại từ username proxy (dùng hiển thị an toàn, không lộ mật khẩu).
func ExtractStickySession(username string) string {
	if m := reDashSession.FindStringSubmatch(username); len(m) == 3 {
		return m[2]
	}
	if m := reUnderscoreSession.FindStringSubmatch(username); len(m) == 3 {
		return m[2]
	}
	return ""
}

// StickyLabel tạo nhãn hiển thị an toàn `host:port [s:xxxx]` không lộ tài khoản/mật khẩu proxy.
func StickyLabel(item model.ProxyItem) string {
	sess := ExtractStickySession(item.Username)
	if sess == "" {
		return fmt.Sprintf("%s:%d", item.Host, item.Port)
	}
	if len(sess) > 4 {
		sess = sess[:4]
	}
	return fmt.Sprintf("%s:%d [s:%s]", item.Host, item.Port, sess)
}
