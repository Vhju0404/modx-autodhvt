// Package captcha cung cấp trình giải Captcha NRO qua HTTP/HTTPS (hỗ trợ mặc định antibug.online
// hoặc URL tùy chỉnh) và trình kiểm tra trạng thái API Key không tốn lượt giải.
package captcha

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"regexp"
	"strings"
	"time"
)

const (
	DefaultAPIURL   = "https://antibug.online/api/solve-text"
	solveTimeout    = 15 * time.Second
	checkTimeout    = 8 * time.Second
	maxRespBytes    = 64 * 1024
	clientUserAgent = "ModX-HTeam-Auto/2.0"
)

var (
	reNonAlnum   = regexp.MustCompile(`[^0-9A-Za-z]`)
	reJSONFalse  = regexp.MustCompile(`(?i)"(?:ok|success)"\s*:\s*false`)
	reJSONFields = []*regexp.Regexp{
		regexp.MustCompile(`(?i)"captcha"\s*:\s*"([^"]+)"`),
		regexp.MustCompile(`(?i)"text"\s*:\s*"([^"]+)"`),
		regexp.MustCompile(`(?i)"data"\s*:\s*"([^"]+)"`),
		regexp.MustCompile(`(?i)"result"\s*:\s*"([^"]+)"`),
	}
)

// EffectiveURL trả về URL tùy chỉnh nếu người dùng nhập, ngược lại dùng mặc định antibug.online.
func EffectiveURL(raw string) string {
	trimmed := strings.TrimSpace(raw)
	if trimmed != "" {
		return trimmed
	}
	return DefaultAPIURL
}

// ParseAnswer trích mã captcha hợp lệ từ mọi định dạng phản hồi phổ biến (true|..., OK|..., JSON, plain text).
func ParseAnswer(raw string) (string, string) {
	trimmed := strings.TrimSpace(raw)
	if trimmed == "" {
		return "", "phản hồi rỗng"
	}
	low := strings.ToLower(trimmed)
	if strings.HasPrefix(low, "false|") {
		return "", strings.TrimSpace(trimmed[6:])
	}
	if strings.HasPrefix(trimmed, "ERROR_") {
		return "", trimmed
	}

	extracted := ""
	switch {
	case strings.HasPrefix(low, "true|"):
		extracted = strings.TrimSpace(trimmed[5:])
	case strings.HasPrefix(low, "ok|"):
		extracted = strings.TrimSpace(trimmed[3:])
	case strings.HasPrefix(trimmed, "{"):
		var obj map[string]interface{}
		if err := json.Unmarshal([]byte(trimmed), &obj); err == nil {
			if okVal, has := obj["ok"].(bool); has && !okVal {
				return "", firstErrText(obj)
			}
			if okVal, has := obj["success"].(bool); has && !okVal {
				return "", firstErrText(obj)
			}
			for _, k := range []string{"captcha", "text", "data", "result"} {
				if v, ok := obj[k].(string); ok && strings.TrimSpace(v) != "" {
					extracted = strings.TrimSpace(v)
					break
				}
			}
			if extracted == "" {
				if msg := firstErrText(obj); msg != "" {
					return "", msg
				}
			}
		} else {
			if reJSONFalse.MatchString(trimmed) {
				return "", "máy chủ báo giải thất bại"
			}
			for _, re := range reJSONFields {
				if m := re.FindStringSubmatch(trimmed); len(m) > 1 {
					extracted = strings.TrimSpace(m[1])
					break
				}
			}
		}
	default:
		extracted = trimmed
	}

	clean := reNonAlnum.ReplaceAllString(extracted, "")
	if len(clean) < 4 || len(clean) > 10 {
		return "", fmt.Sprintf("mã trả về không hợp lệ (%q)", truncateStr(trimmed, 80))
	}
	return clean, ""
}

// SolveBase64 gửi ảnh PNG base64 tới máy chủ giải Captcha và trả về mã đã giải + độ trễ ms.
func SolveBase64(ctx context.Context, rawURL, apiKey, pngBase64 string) (string, int64, error) {
	if ctx == nil {
		ctx = context.Background()
	}
	target := EffectiveURL(rawURL)
	parsed, err := url.Parse(target)
	if err != nil || (parsed.Scheme != "http" && parsed.Scheme != "https") || strings.TrimSpace(parsed.Host) == "" {
		return "", 0, errors.New("URL API Captcha không hợp lệ")
	}
	img := strings.TrimSpace(pngBase64)
	if img == "" {
		return "", 0, errors.New("thiếu dữ liệu ảnh captcha")
	}
	key := strings.TrimSpace(apiKey)

	form := url.Values{}
	if key != "" {
		form.Set("key", key)
	}
	form.Set("captcha", img)
	form.Set("image", img)

	req, err := http.NewRequestWithContext(ctx, http.MethodPost, target, strings.NewReader(form.Encode()))
	if err != nil {
		return "", 0, err
	}
	req.Header.Set("Content-Type", "application/x-www-form-urlencoded")
	req.Header.Set("User-Agent", clientUserAgent)
	if key != "" {
		req.Header.Set("X-API-Key", key)
	}

	client := &http.Client{Timeout: solveTimeout}
	start := time.Now()
	resp, err := client.Do(req)
	ms := time.Since(start).Milliseconds()
	if err != nil {
		return "", ms, errors.New(formatNetErr(err))
	}
	defer resp.Body.Close()

	body, err := io.ReadAll(io.LimitReader(resp.Body, maxRespBytes))
	if err != nil {
		return "", ms, fmt.Errorf("đọc phản hồi lỗi: %w", err)
	}

	rawBody := strings.TrimSpace(string(body))
	ans, errReason := ParseAnswer(rawBody)
	if resp.StatusCode >= 400 {
		if errReason != "" {
			return "", ms, fmt.Errorf("HTTP %d: %s", resp.StatusCode, errReason)
		}
		return "", ms, fmt.Errorf("HTTP %d: %s", resp.StatusCode, truncateStr(rawBody, 120))
	}
	if ans == "" {
		if errReason == "" {
			errReason = "không nhận được mã captcha"
		}
		return "", ms, errors.New(errReason)
	}
	return ans, ms, nil
}

func firstErrText(m map[string]interface{}) string {
	for _, k := range []string{"error", "message", "errorDescription", "errorCode"} {
		if s := strings.TrimSpace(asString(m[k])); s != "" {
			return s
		}
	}
	return ""
}

func truncateStr(s string, maxLen int) string {
	if len(s) <= maxLen {
		return s
	}
	return s[:maxLen] + "..."
}

func formatNetErr(err error) string {
	low := strings.ToLower(err.Error())
	switch {
	case strings.Contains(low, "timeout") || strings.Contains(low, "deadline exceeded"):
		return "Quá thời gian kết nối máy chủ Captcha"
	case strings.Contains(low, "connection refused") || strings.Contains(low, "actively refused"):
		return "Máy chủ Captcha từ chối kết nối"
	case strings.Contains(low, "no such host"):
		return "Không tìm thấy tên miền máy chủ Captcha"
	default:
		return "Lỗi mạng: " + truncateStr(err.Error(), 120)
	}
}
