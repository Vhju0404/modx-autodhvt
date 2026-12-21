package captcha

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

func TestEffectiveURLAndParseAnswer(t *testing.T) {
	if got := EffectiveURL(""); got != DefaultAPIURL {
		t.Fatalf("empty URL must fallback to %q, got %q", DefaultAPIURL, got)
	}
	if got := EffectiveURL(" http://127.0.0.1:8000/api/solve "); got != "http://127.0.0.1:8000/api/solve" {
		t.Fatalf("custom URL mismatch: %q", got)
	}

	cases := []struct {
		raw  string
		want string
	}{
		{"true|373991", "373991"},
		{"OK|15973", "15973"},
		{`{"ok":true,"captcha":"91357"}`, "91357"},
		{`{"status":0,"text":"75319"}`, "75319"},
		{"false|Sai API key", ""},
		{`{"ok":false,"error":"Key bá»‹ khÃ³a"}`, ""},
	}
	for _, tc := range cases {
		got, _ := ParseAnswer(tc.raw)
		if got != tc.want {
			t.Fatalf("ParseAnswer(%q) = %q, want %q", tc.raw, got, tc.want)
		}
	}
}

func TestSolveAndCheckKey(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/api/solve-text":
			if r.Header.Get("X-API-Key") != "ab_good" {
				w.WriteHeader(http.StatusUnauthorized)
				_, _ = w.Write([]byte("false|Sai key"))
				return
			}
			if err := r.ParseForm(); err != nil || r.FormValue("captcha") == "" {
				w.WriteHeader(http.StatusBadRequest)
				_, _ = w.Write([]byte("false|Thiáº¿u áº£nh"))
				return
			}
			_, _ = w.Write([]byte("true|735131"))
		case "/api/key-info":
			w.Header().Set("Content-Type", "application/json")
			if r.URL.Query().Get("key") == "ab_good" {
				_ = json.NewEncoder(w).Encode(map[string]interface{}{
					"ok": true, "label": "Khach A", "enabled": true, "expired": false,
					"daily_limit": 500, "today_used": 10, "rpm_limit": 60,
				})
				return
			}
			w.WriteHeader(http.StatusNotFound)
			_ = json.NewEncoder(w).Encode(map[string]interface{}{"ok": false, "error": "API key khÃ´ng tá»“n táº¡i."})
		default:
			http.NotFound(w, r)
		}
	}))
	defer srv.Close()

	solveURL := srv.URL + "/api/solve-text"
	ans, _, err := SolveBase64(context.Background(), solveURL, "ab_good", "iVBORw0KGgo=")
	if err != nil || ans != "735131" {
		t.Fatalf("SolveBase64 failed: ans=%q err=%v", ans, err)
	}
	if _, _, err := SolveBase64(context.Background(), solveURL, "ab_bad", "iVBORw0KGgo="); err == nil {
		t.Fatal("expected error for bad key")
	}

	okRes := CheckKey(context.Background(), solveURL, "ab_good")
	if !okRes.Alive || okRes.Protocol != "key-info" || !strings.Contains(okRes.Detail, "10/500") {
		t.Fatalf("CheckKey alive mismatch: %+v", okRes)
	}
	badRes := CheckKey(context.Background(), solveURL, "ab_bad")
	if badRes.Alive || badRes.Status != "dead" {
		t.Fatalf("CheckKey dead mismatch: %+v", badRes)
	}
}
