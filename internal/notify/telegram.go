package notify

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"html"
	"io"
	"net/http"
	"strings"
	"sync"
	"time"
)

const DefaultHeader = "MOD X Â· H TEAM â€” Auto Gom Váº­t Pháº©m Theo ID"

type TelegramClient struct {
	mu       sync.Mutex
	lastSent map[string]time.Time
	httpCli  *http.Client
}

func NewTelegramClient() *TelegramClient {
	return &TelegramClient{
		lastSent: make(map[string]time.Time),
		httpCli:  &http.Client{Timeout: 8 * time.Second},
	}
}

// Send gá»­i tin nháº¯n HTML tá»›i Telegram Bot, há»— trá»£ chá»‘ng spam theo dedupKey + cooldown.
func (t *TelegramClient) Send(token, chatID, dedupKey string, cooldown time.Duration, htmlMessage string) error {
	token = strings.TrimSpace(token)
	chatID = strings.TrimSpace(chatID)
	if token == "" || chatID == "" {
		return errors.New("chÆ°a cáº¥u hÃ¬nh Bot Token hoáº·c Chat ID")
	}

	if dedupKey != "" && cooldown > 0 {
		now := time.Now()
		t.mu.Lock()
		if len(t.lastSent) > 256 {
			for k, ts := range t.lastSent {
				if now.Sub(ts) > 24*time.Hour {
					delete(t.lastSent, k)
				}
			}
		}
		if prev, ok := t.lastSent[dedupKey]; ok && now.Sub(prev) < cooldown {
			t.mu.Unlock()
			return nil
		}
		t.lastSent[dedupKey] = now
		t.mu.Unlock()
	}

	rollbackDedup := func() {
		if dedupKey != "" && cooldown > 0 {
			t.mu.Lock()
			delete(t.lastSent, dedupKey)
			t.mu.Unlock()
		}
	}

	payload := map[string]interface{}{
		"chat_id":                  chatID,
		"text":                     htmlMessage,
		"parse_mode":               "HTML",
		"disable_web_page_preview": true,
	}
	body, err := json.Marshal(payload)
	if err != nil {
		rollbackDedup()
		return err
	}

	url := fmt.Sprintf("https://api.telegram.org/bot%s/sendMessage", token)
	resp, err := t.httpCli.Post(url, "application/json", bytes.NewReader(body))
	if err != nil {
		rollbackDedup()
		return err
	}
	defer func() {
		_, _ = io.Copy(io.Discard, io.LimitReader(resp.Body, 4096))
		_ = resp.Body.Close()
	}()

	if resp.StatusCode >= 300 {
		rollbackDedup()
		return fmt.Errorf("telegram tráº£ vá» mÃ£ %d", resp.StatusCode)
	}
	return nil
}

// FormatAlert táº¡o ná»™i dung HTML cáº£nh bÃ¡o gom váº­t pháº©m (Ä‘áº§y kho, lá»‡ch CharID, timeout).
func FormatAlert(server, title, detail string) string {
	return fmt.Sprintf(
		"<b>%s</b>\nâš  <b>%s</b> [%s]\n%s",
		html.EscapeString(DefaultHeader),
		html.EscapeString(title),
		html.EscapeString(server),
		html.EscapeString(detail),
	)
}
