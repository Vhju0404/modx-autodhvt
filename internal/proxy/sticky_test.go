package proxy

import (
	"context"
	"encoding/base64"
	"net"
	"strconv"
	"strings"
	"testing"
	"time"

	"auto-dhvt/internal/model"
)

func TestStickySessionTemplate(t *testing.T) {
	item := model.ProxyItem{
		Host:     "lite.flashproxy.io",
		Port:     9696,
		Username: "demo000001-country-VN-state-Hai_Phong-city-Haiphong-time-10-session-old00001",
		Password: "secret",
		Type:     "http",
	}

	if !IsStickyTemplate(item.Username) {
		t.Fatalf("expected FlashProxy sticky username to match IsStickyTemplate")
	}
	if IsStickyTemplate("staticuser") {
		t.Fatalf("static username must not match IsStickyTemplate")
	}

	rotated := WithStickySession(item, "abc12345")
	expectedUser := "demo000001-country-VN-state-Hai_Phong-city-Haiphong-time-10-session-abc12345"
	if rotated.Username != expectedUser {
		t.Fatalf("unexpected rotated username: %s", rotated.Username)
	}
	if rotated.Password != item.Password || rotated.Host != item.Host || rotated.Port != item.Port {
		t.Fatalf("rotation mutated non-username fields")
	}
	if got := ExtractStickySession(rotated.Username); got != "abc12345" {
		t.Fatalf("expected extracted session abc12345, got %q", got)
	}
	if lbl := StickyLabel(rotated); lbl != "lite.flashproxy.io:9696 [s:abc1]" {
		t.Fatalf("unexpected masked label: %q", lbl)
	}

	s1, s2 := NewSessionID(), NewSessionID()
	if len(s1) != 8 || len(s2) != 8 || s1 == s2 {
		t.Fatalf("expected distinct 8-char random session IDs, got %q and %q", s1, s2)
	}
}

func TestCheckBatchRetriesStickyWithFreshSessionOnColdNodeFail(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatalf("listen: %v", err)
	}
	defer ln.Close()

	go func() {
		for {
			conn, err := ln.Accept()
			if err != nil {
				return
			}
			go func(c net.Conn) {
				defer c.Close()
				buf := make([]byte, 1024)
				n, err := c.Read(buf)
				if err != nil {
					return
				}
				req := string(buf[:n])
				// Giả lập phiên cũ "dead0001" bị rớt/502 nhưng phiên sticky mới sống 200 OK
				deadTok := base64.StdEncoding.EncodeToString([]byte("u-session-dead0001:p"))
				if strings.Contains(req, deadTok) {
					_, _ = c.Write([]byte("HTTP/1.1 502 Bad Gateway\r\n\r\n"))
					return
				}
				_, _ = c.Write([]byte("HTTP/1.1 200 OK\r\n\r\n"))
			}(conn)
		}
	}()

	host, portStr, _ := net.SplitHostPort(ln.Addr().String())
	port, _ := strconv.Atoi(portStr)
	item := model.ProxyItem{
		ID:       "px_sticky",
		Raw:      host + ":" + portStr + ":u-session-dead0001:p",
		Type:     "http",
		Host:     host,
		Port:     port,
		Username: "u-session-dead0001",
		Password: "p",
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	out := CheckBatch(ctx, []model.ProxyItem{item}, "127.0.0.1", 14445, 2)
	if len(out) != 1 || out[0].Status != "live" {
		t.Fatalf("expected sticky proxy to retry fresh session and become live, got %+v", out)
	}
}
