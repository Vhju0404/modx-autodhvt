package main

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"auto-dhvt/internal/model"
	"auto-dhvt/internal/store"
)

func TestHTTPBootstrapAccountsRolesAndProxies(t *testing.T) {
	dir := t.TempDir()
	st, err := store.New(dir)
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	app := NewApp(st, dir, nil)
	h := app.BuildHandler()

	// 1. Import accounts with default role & server
	accBody, _ := json.Marshal(map[string]interface{}{
		"raw_text":       "dhvt_u1|pass1|super3\ndhvt_u2|pass2|super3",
		"default_server": "super3",
		"default_role":   "fighter",
	})
	req := httptest.NewRequest(http.MethodPost, "/api/accounts/import", bytes.NewReader(accBody))
	rec := httptest.NewRecorder()
	h.ServeHTTP(rec, req)
	if rec.Code != 200 {
		t.Fatalf("accounts/import status=%d body=%s", rec.Code, rec.Body.String())
	}

	// 2. Verify bootstrap returns schedule + 2 fighters
	req2 := httptest.NewRequest(http.MethodGet, "/api/bootstrap", nil)
	rec2 := httptest.NewRecorder()
	h.ServeHTTP(rec2, req2)
	if rec2.Code != 200 {
		t.Fatalf("bootstrap status=%d", rec2.Code)
	}
	var boot BootstrapPayload
	if err := json.Unmarshal(rec2.Body.Bytes(), &boot); err != nil {
		t.Fatalf("decode bootstrap: %v", err)
	}
	if len(boot.Rows) != 2 || boot.Summary.FighterCount != 2 || boot.Summary.FeederCount != 0 {
		t.Fatalf("expected 2 fighters, got rows=%d fighter=%d feeder=%d", len(boot.Rows), boot.Summary.FighterCount, boot.Summary.FeederCount)
	}
	if boot.Summary.Schedule.TournamentName != "Ngoại hạng" {
		t.Fatalf("expected default Ngoại hạng schedule, got %+v", boot.Summary.Schedule)
	}

	// 3. Switch second account to feeder via /api/accounts/set_role
	roleBody, _ := json.Marshal(map[string]interface{}{
		"ids":  []string{boot.Rows[1].Account.ID},
		"role": model.RoleFeeder,
	})
	req3 := httptest.NewRequest(http.MethodPost, "/api/accounts/set_role", bytes.NewReader(roleBody))
	rec3 := httptest.NewRecorder()
	h.ServeHTTP(rec3, req3)
	if rec3.Code != 200 {
		t.Fatalf("set_role status=%d body=%s", rec3.Code, rec3.Body.String())
	}
	sum := app.mgr.GetSummary()
	if sum.FighterCount != 1 || sum.FeederCount != 1 {
		t.Fatalf("expected 1 fighter + 1 feeder, got %d / %d", sum.FighterCount, sum.FeederCount)
	}

	// 4. Verify FlashProxy format imports cleanly and deduplicates by host:port:username
	pxBody, _ := json.Marshal(map[string]interface{}{
		"raw_text":     "lite.flashproxy.io:9696:demo000001-country-VN-time-10-session-abcd1234:demopass12",
		"default_type": "http",
	})
	req4 := httptest.NewRequest(http.MethodPost, "/api/proxies/import", bytes.NewReader(pxBody))
	rec4 := httptest.NewRecorder()
	h.ServeHTTP(rec4, req4)
	if rec4.Code != 200 || len(st.GetProxies()) != 1 {
		t.Fatalf("proxies/import failed status=%d count=%d", rec4.Code, len(st.GetProxies()))
	}
	pxDup, _ := json.Marshal(map[string]interface{}{
		"raw_text":     "socks5://demo000001-country-VN-time-10-session-abcd1234:demopass12@lite.flashproxy.io:9696",
		"default_type": "socks5",
	})
	reqDup := httptest.NewRequest(http.MethodPost, "/api/proxies/import", bytes.NewReader(pxDup))
	recDup := httptest.NewRecorder()
	h.ServeHTTP(recDup, reqDup)
	if len(st.GetProxies()) != 1 {
		t.Fatalf("expected host:port:username dedup to keep 1 proxy, got %d", len(st.GetProxies()))
	}

	// 5. Verify /api/captcha/check exposes `alive` boolean matching frontend contract
	capSrv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		_, _ = w.Write([]byte(`{"ok":true,"label":"TestKey","enabled":true,"expired":false,"daily_limit":100,"today_used":5}`))
	}))
	defer capSrv.Close()
	capBody, _ := json.Marshal(map[string]string{
		"url":     capSrv.URL + "/api/solve-text",
		"api_key": "ab_test_live",
	})
	req5 := httptest.NewRequest(http.MethodPost, "/api/captcha/check", bytes.NewReader(capBody))
	rec5 := httptest.NewRecorder()
	h.ServeHTTP(rec5, req5)
	if rec5.Code != 200 {
		t.Fatalf("captcha/check status=%d", rec5.Code)
	}
	var capResp map[string]interface{}
	if err := json.Unmarshal(rec5.Body.Bytes(), &capResp); err != nil {
		t.Fatalf("decode captcha/check: %v", err)
	}
	if alive, _ := capResp["alive"].(bool); !alive {
		t.Fatalf("expected captcha/check alive=true, got %+v", capResp)
	}

	// 6. Verify UTC+7 Vietnam schedule conversion (00:11 UTC+8 == 23:11 VN -> register phase!)
	tzPlus8 := time.FixedZone("UTC+8", 8*3600)
	pcTime := time.Date(2026, 12, 22, 0, 11, 0, 0, tzPlus8)
	sched := model.ComputeScheduleInfo(4, pcTime)
	if sched.Phase != "register" || sched.ServerClock != "23:11:00" {
		t.Fatalf("expected 00:11 UTC+8 -> 23:11:00 VN register phase, got %+v", sched)
	}

	// 7. Verify Topbar /api/settings/max_tabs (1..2000) & /api/settings/window_size (180x120)
	mtBody, _ := json.Marshal(map[string]int{"max_tabs": 350})
	req6 := httptest.NewRequest(http.MethodPost, "/api/settings/max_tabs", bytes.NewReader(mtBody))
	rec6 := httptest.NewRecorder()
	h.ServeHTTP(rec6, req6)
	if rec6.Code != 200 || st.GetSettings().MaxTabs != 350 {
		t.Fatalf("settings/max_tabs failed status=%d max_tabs=%d body=%s", rec6.Code, st.GetSettings().MaxTabs, rec6.Body.String())
	}

	wsBody, _ := json.Marshal(map[string]int{"width": 180, "height": 120})
	req7 := httptest.NewRequest(http.MethodPost, "/api/settings/window_size", bytes.NewReader(wsBody))
	rec7 := httptest.NewRecorder()
	h.ServeHTTP(rec7, req7)
	gotCfg := st.GetSettings()
	if rec7.Code != 200 || gotCfg.WindowWidth != 180 || gotCfg.WindowHeight != 120 {
		t.Fatalf("settings/window_size failed status=%d got=%dx%d body=%s", rec7.Code, gotCfg.WindowWidth, gotCfg.WindowHeight, rec7.Body.String())
	}

	// 8. Verify multi-tournament save & bootstrap contract
	gotCfg.TournamentTypes = []int{4, 1, 0, 1, 9}
	saveBody, _ := json.Marshal(gotCfg)
	req8 := httptest.NewRequest(http.MethodPost, "/api/settings/save", bytes.NewReader(saveBody))
	rec8 := httptest.NewRecorder()
	h.ServeHTTP(rec8, req8)
	if rec8.Code != 200 {
		t.Fatalf("settings/save multi-tournament failed status=%d body=%s", rec8.Code, rec8.Body.String())
	}
	req9 := httptest.NewRequest(http.MethodGet, "/api/bootstrap", nil)
	rec9 := httptest.NewRecorder()
	h.ServeHTTP(rec9, req9)
	var boot2 BootstrapPayload
	if err := json.Unmarshal(rec9.Body.Bytes(), &boot2); err != nil {
		t.Fatalf("decode bootstrap2: %v", err)
	}
	if len(boot2.Settings.TournamentTypes) != 3 || boot2.Settings.TournamentTypes[0] != 0 || boot2.Settings.TournamentTypes[1] != 1 || boot2.Settings.TournamentTypes[2] != 4 {
		t.Fatalf("expected normalized [0 1 4], got %v", boot2.Settings.TournamentTypes)
	}
	if boot2.Summary.Schedule.TournamentName != "Nhi đồng, Siêu cấp 1, Ngoại hạng" {
		t.Fatalf("expected multi-tournament name, got %q", boot2.Summary.Schedule.TournamentName)
	}

	// 9. Verify auto_schedule_enabled + wake_before_min contract (including explicit false and 0)
	gotCfg.AutoScheduleEnabled = false
	gotCfg.WakeBeforeMin = 0
	saveBody2, _ := json.Marshal(gotCfg)
	req10 := httptest.NewRequest(http.MethodPost, "/api/settings/save", bytes.NewReader(saveBody2))
	rec10 := httptest.NewRecorder()
	h.ServeHTTP(rec10, req10)
	if rec10.Code != 200 {
		t.Fatalf("settings/save auto_schedule=false status=%d", rec10.Code)
	}
	got2 := st.GetSettings()
	if got2.AutoScheduleEnabled || got2.WakeBeforeMin != 0 {
		t.Fatalf("expected auto_schedule=false wake_before=0, got %v / %d", got2.AutoScheduleEnabled, got2.WakeBeforeMin)
	}

	gotCfg.AutoScheduleEnabled = true
	gotCfg.WakeBeforeMin = 99 // must clamp to 15
	saveBody3, _ := json.Marshal(gotCfg)
	req11 := httptest.NewRequest(http.MethodPost, "/api/settings/save", bytes.NewReader(saveBody3))
	rec11 := httptest.NewRecorder()
	h.ServeHTTP(rec11, req11)
	if rec11.Code != 200 {
		t.Fatalf("settings/save auto_schedule=true status=%d", rec11.Code)
	}
	got3 := st.GetSettings()
	if !got3.AutoScheduleEnabled || got3.WakeBeforeMin != 15 {
		t.Fatalf("expected auto_schedule=true wake_before clamped to 15, got %v / %d", got3.AutoScheduleEnabled, got3.WakeBeforeMin)
	}
}
