package captcha

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"strconv"
	"strings"
	"time"
)

// CheckResult kết quả kiểm tra API Key & máy chủ Captcha trả về cho giao diện QLTK.
type CheckResult struct {
	Alive     bool   `json:"alive"`
	Status    string `json:"status"` // "alive" | "dead" | "error"
	Message   string `json:"message"`
	Detail    string `json:"detail"`
	LatencyMs int64  `json:"latency_ms"`
	Protocol  string `json:"protocol"`
}

// CheckKey kiểm tra API Key sống/chết qua 4 tầng không tốn lượt giải.
func CheckKey(ctx context.Context, rawURL, apiKey string) CheckResult {
	if ctx == nil {
		ctx = context.Background()
	}
	target := EffectiveURL(rawURL)
	parsed, err := url.Parse(target)
	if err != nil || (parsed.Scheme != "http" && parsed.Scheme != "https") || strings.TrimSpace(parsed.Host) == "" {
		return CheckResult{Status: "error", Message: "Link API phải bắt đầu bằng http:// hoặc https://"}
	}
	key := strings.TrimSpace(apiKey)
	origin := parsed.Scheme + "://" + parsed.Host
	client := &http.Client{Timeout: checkTimeout}

	if key == "" {
		return checkWithoutKey(ctx, client, origin)
	}
	if res, ok := checkKeyInfo(ctx, client, origin, key); ok {
		return res
	}
	if res, ok := checkGetBalance(ctx, client, origin, key); ok {
		return res
	}
	if res, ok := check2Captcha(ctx, client, origin, key); ok {
		return res
	}
	return checkAuthProbe(ctx, client, target, key)
}

func doReq(ctx context.Context, client *http.Client, req *http.Request) (int, []byte, int64, error) {
	req = req.WithContext(ctx)
	req.Header.Set("User-Agent", clientUserAgent)
	start := time.Now()
	resp, err := client.Do(req)
	ms := time.Since(start).Milliseconds()
	if err != nil {
		return 0, nil, ms, err
	}
	defer resp.Body.Close()
	body, rErr := io.ReadAll(io.LimitReader(resp.Body, maxRespBytes))
	return resp.StatusCode, body, ms, rErr
}

func checkWithoutKey(ctx context.Context, client *http.Client, origin string) CheckResult {
	req, err := http.NewRequest(http.MethodGet, origin+"/api/health", nil)
	if err != nil {
		return CheckResult{Status: "error", Message: "URL không hợp lệ"}
	}
	code, body, ms, err := doReq(ctx, client, req)
	if err != nil {
		return CheckResult{Status: "error", Message: formatNetErr(err), LatencyMs: ms, Protocol: "health"}
	}
	var m map[string]interface{}
	if code == http.StatusOK && json.Unmarshal(body, &m) == nil {
		if _, has := m["require_key"]; has {
			reqKey := asBool(m["require_key"]) || asBool(m["api_key_required"])
			if !reqKey && asBool(m["ready"]) {
				return CheckResult{Alive: true, Status: "alive", Message: fmt.Sprintf("Server sống · Không yêu cầu Key (%dms)", ms), LatencyMs: ms, Protocol: "health"}
			}
			return CheckResult{Status: "dead", Message: "Chưa nhập API Key (server đang bắt buộc key)", LatencyMs: ms, Protocol: "health"}
		}
	}
	return CheckResult{Status: "error", Message: "Chưa nhập API Key để kiểm tra", LatencyMs: ms}
}

func checkKeyInfo(ctx context.Context, client *http.Client, origin, key string) (CheckResult, bool) {
	req, err := http.NewRequest(http.MethodGet, origin+"/api/key-info?key="+url.QueryEscape(key), nil)
	if err != nil {
		return CheckResult{}, false
	}
	req.Header.Set("X-API-Key", key)
	code, body, ms, err := doReq(ctx, client, req)
	if err != nil {
		return CheckResult{Status: "error", Message: formatNetErr(err), LatencyMs: ms, Protocol: "key-info"}, true
	}
	var m map[string]interface{}
	if json.Unmarshal(body, &m) != nil {
		return CheckResult{}, false
	}
	okVal, hasOK := m["ok"].(bool)
	if !hasOK {
		return CheckResult{}, false
	}
	if !okVal {
		errTxt := firstErrText(m)
		if errTxt == "" {
			errTxt = fmt.Sprintf("HTTP %d", code)
		}
		if code >= 500 {
			return CheckResult{Status: "error", Message: errTxt, LatencyMs: ms, Protocol: "key-info"}, true
		}
		return CheckResult{Status: "dead", Message: "Key ngủm: " + errTxt, LatencyMs: ms, Protocol: "key-info"}, true
	}

	enabled := true
	if v, ok := m["enabled"]; ok {
		enabled = asBool(v)
	}
	expired := asBool(m["expired"])
	daily := asInt(m["daily_limit"])
	used := asInt(m["today_used"])
	rpm := asInt(m["rpm_limit"])
	label := strings.TrimSpace(asString(m["label"]))

	parts := make([]string, 0, 3)
	if label != "" {
		parts = append(parts, label)
	}
	if daily > 0 {
		parts = append(parts, fmt.Sprintf("Hôm nay %d/%d", used, daily))
	} else {
		parts = append(parts, fmt.Sprintf("Hôm nay %d/∞", used))
	}
	if rpm > 0 {
		parts = append(parts, fmt.Sprintf("%d/phút", rpm))
	}
	detail := strings.Join(parts, " · ")

	switch {
	case !enabled:
		return CheckResult{Status: "dead", Message: "Key đã bị khóa", Detail: detail, LatencyMs: ms, Protocol: "key-info"}, true
	case expired:
		return CheckResult{Status: "dead", Message: "Key đã hết hạn", Detail: detail, LatencyMs: ms, Protocol: "key-info"}, true
	case daily > 0 && used >= daily:
		return CheckResult{Status: "dead", Message: "Key đã hết lượt hôm nay", Detail: detail, LatencyMs: ms, Protocol: "key-info"}, true
	default:
		return CheckResult{Alive: true, Status: "alive", Message: fmt.Sprintf("Key sống (%dms)", ms), Detail: detail, LatencyMs: ms, Protocol: "key-info"}, true
	}
}

func checkGetBalance(ctx context.Context, client *http.Client, origin, key string) (CheckResult, bool) {
	payload, _ := json.Marshal(map[string]string{"clientKey": key})
	req, err := http.NewRequest(http.MethodPost, origin+"/getBalance", bytes.NewReader(payload))
	if err != nil {
		return CheckResult{}, false
	}
	req.Header.Set("Content-Type", "application/json")
	_, body, ms, err := doReq(ctx, client, req)
	if err != nil {
		return CheckResult{}, false
	}
	var m map[string]interface{}
	if json.Unmarshal(body, &m) != nil {
		return CheckResult{}, false
	}
	if _, has := m["errorId"]; !has {
		return CheckResult{}, false
	}
	if asInt(m["errorId"]) != 0 {
		errTxt := firstErrText(m)
		if errTxt == "" {
			errTxt = "API Key không hợp lệ"
		}
		return CheckResult{Status: "dead", Message: "Key ngủm: " + errTxt, LatencyMs: ms, Protocol: "anticaptcha"}, true
	}
	bal := asFloat(m["balance"])
	if bal <= 0 {
		return CheckResult{Status: "dead", Message: "Key hết số dư (0)", LatencyMs: ms, Protocol: "anticaptcha"}, true
	}
	return CheckResult{Alive: true, Status: "alive", Message: fmt.Sprintf("Key sống (%dms)", ms), Detail: fmt.Sprintf("Số dư: %.2f", bal), LatencyMs: ms, Protocol: "anticaptcha"}, true
}

func check2Captcha(ctx context.Context, client *http.Client, origin, key string) (CheckResult, bool) {
	u := origin + "/res.php?action=getbalance&json=1&key=" + url.QueryEscape(key)
	req, err := http.NewRequest(http.MethodGet, u, nil)
	if err != nil {
		return CheckResult{}, false
	}
	_, body, ms, err := doReq(ctx, client, req)
	if err != nil {
		return CheckResult{}, false
	}
	var m map[string]interface{}
	if json.Unmarshal(body, &m) != nil {
		return CheckResult{}, false
	}
	if _, has := m["status"]; !has {
		return CheckResult{}, false
	}
	reqVal := strings.TrimSpace(asString(m["request"]))
	if asInt(m["status"]) != 1 {
		if reqVal == "" {
			reqVal = "KEY_INVALID"
		}
		return CheckResult{Status: "dead", Message: "Key ngủm: " + reqVal, LatencyMs: ms, Protocol: "2captcha"}, true
	}
	return CheckResult{Alive: true, Status: "alive", Message: fmt.Sprintf("Key sống (%dms)", ms), Detail: "Số dư: " + reqVal, LatencyMs: ms, Protocol: "2captcha"}, true
}

func checkAuthProbe(ctx context.Context, client *http.Client, target, key string) CheckResult {
	form := url.Values{}
	form.Set("key", key)
	req, err := http.NewRequest(http.MethodPost, target, strings.NewReader(form.Encode()))
	if err != nil {
		return CheckResult{Status: "error", Message: "URL không hợp lệ"}
	}
	req.Header.Set("Content-Type", "application/x-www-form-urlencoded")
	req.Header.Set("X-API-Key", key)
	code, body, ms, err := doReq(ctx, client, req)
	if err != nil {
		return CheckResult{Status: "error", Message: formatNetErr(err), LatencyMs: ms, Protocol: "probe"}
	}
	txt := strings.TrimSpace(string(body))
	low := strings.ToLower(txt)
	if code == http.StatusUnauthorized || code == http.StatusForbidden || code == http.StatusTooManyRequests {
		return CheckResult{Status: "dead", Message: fmt.Sprintf("Key bị từ chối (HTTP %d)", code), Detail: truncateStr(txt, 100), LatencyMs: ms, Protocol: "probe"}
	}
	if code == http.StatusNotFound {
		return CheckResult{Status: "error", Message: "Sai đường dẫn API (HTTP 404)", LatencyMs: ms, Protocol: "probe"}
	}
	if code >= 500 {
		return CheckResult{Status: "error", Message: fmt.Sprintf("Server Captcha lỗi HTTP %d", code), LatencyMs: ms, Protocol: "probe"}
	}
	if strings.Contains(low, "thiếu ảnh") || strings.Contains(low, "missing image") || code == http.StatusBadRequest || code == http.StatusUnprocessableEntity {
		return CheckResult{Alive: true, Status: "alive", Message: fmt.Sprintf("Key sống (%dms)", ms), Detail: "Xác thực thành công", LatencyMs: ms, Protocol: "probe"}
	}
	return CheckResult{Alive: true, Status: "alive", Message: fmt.Sprintf("Server phản hồi HTTP %d (%dms)", code, ms), LatencyMs: ms, Protocol: "probe"}
}

func asString(v interface{}) string {
	if v == nil {
		return ""
	}
	switch x := v.(type) {
	case string:
		return x
	case float64:
		if x == float64(int64(x)) {
			return strconv.FormatInt(int64(x), 10)
		}
		return strconv.FormatFloat(x, 'f', -1, 64)
	default:
		return fmt.Sprint(x)
	}
}

func asBool(v interface{}) bool {
	switch x := v.(type) {
	case bool:
		return x
	case float64:
		return x != 0
	case string:
		s := strings.ToLower(strings.TrimSpace(x))
		return s == "1" || s == "true" || s == "yes"
	default:
		return false
	}
}

func asInt(v interface{}) int {
	switch x := v.(type) {
	case int:
		return x
	case float64:
		return int(x)
	case string:
		n, _ := strconv.Atoi(strings.TrimSpace(x))
		return n
	default:
		return 0
	}
}

func asFloat(v interface{}) float64 {
	switch x := v.(type) {
	case float64:
		return x
	case int:
		return float64(x)
	case string:
		f, _ := strconv.ParseFloat(strings.TrimSpace(x), 64)
		return f
	default:
		return 0
	}
}
