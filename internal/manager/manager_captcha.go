package manager

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"strings"
	"sync"
	"time"

	"auto-dhvt/internal/captcha"
	"auto-dhvt/internal/socket"
)

const (
	captchaMinGapSameImg = 3500 * time.Millisecond
	captchaMinGapNewImg  = 350 * time.Millisecond
)

var solveCaptchaFn = captcha.SolveBase64

type captchaGateState struct {
	mu          sync.Mutex
	inFlight    map[string]bool
	pending     map[string]socket.CaptchaPayload
	lastAt      map[string]time.Time
	lastReqID   map[string]string
	lastImgHash map[string]string
	lastWarn    map[string]time.Time
}

func newCaptchaGateState() *captchaGateState {
	return &captchaGateState{
		inFlight:    make(map[string]bool),
		pending:     make(map[string]socket.CaptchaPayload),
		lastAt:      make(map[string]time.Time),
		lastReqID:   make(map[string]string),
		lastImgHash: make(map[string]string),
		lastWarn:    make(map[string]time.Time),
	}
}

func hashCaptchaB64(b64 string) string {
	sum := sha256.Sum256([]byte(b64))
	return hex.EncodeToString(sum[:8])
}

// handleCaptcha điều phối giải Captcha chuẩn latest-wins (1-1 với reg-up-vao-pt):
// chặn trùng request_id, xếp hàng ảnh mới nhất nếu đang giải ảnh cũ, và hủy đáp án cũ nếu ảnh mới tới kịp.
func (m *Manager) handleCaptcha(accountID string, req socket.CaptchaPayload) {
	acc, hasAcc := m.store.GetAccountWithPassword(accountID)
	if !hasAcc {
		return
	}
	uname := acc.Username
	cfg := m.store.GetSettings()
	if !cfg.CaptchaAutoSolve {
		return
	}

	apiKey := strings.TrimSpace(cfg.CaptchaAPIKey)
	apiURL := captcha.EffectiveURL(cfg.CaptchaURL)
	if apiKey == "" && strings.EqualFold(apiURL, captcha.DefaultAPIURL) {
		m.captchaGate.mu.Lock()
		shouldWarn := time.Since(m.captchaGate.lastWarn[accountID]) >= 15*time.Second
		if shouldWarn {
			m.captchaGate.lastWarn[accountID] = time.Now()
		}
		m.captchaGate.mu.Unlock()
		if shouldWarn {
			m.addLog("warn", accountID, uname, "Gặp Captcha nhưng chưa nhập API Key Captcha ở tab Cài Đặt!")
		}
		_ = m.hub.Send(accountID, socket.ServerCmd{
			Cmd:  "captcha_answer",
			Data: map[string]string{"request_id": req.RequestID, "error": "Chưa nhập API Key Captcha"},
		})
		return
	}

	imgHash := hashCaptchaB64(req.ImageB64)
	var waitBeforeSolve time.Duration

	m.captchaGate.mu.Lock()
	if req.RequestID != "" && m.captchaGate.lastReqID[accountID] == req.RequestID {
		m.captchaGate.mu.Unlock()
		return
	}
	if m.captchaGate.inFlight[accountID] {
		m.captchaGate.pending[accountID] = req
		m.captchaGate.mu.Unlock()
		return
	}
	elapsed := time.Since(m.captchaGate.lastAt[accountID])
	sameImg := imgHash == m.captchaGate.lastImgHash[accountID]
	if sameImg && elapsed < captchaMinGapSameImg {
		m.captchaGate.mu.Unlock()
		return
	}
	if !sameImg && elapsed < captchaMinGapNewImg {
		waitBeforeSolve = captchaMinGapNewImg - elapsed
	}
	m.captchaGate.inFlight[accountID] = true
	m.captchaGate.lastAt[accountID] = time.Now()
	m.captchaGate.lastReqID[accountID] = req.RequestID
	m.captchaGate.lastImgHash[accountID] = imgHash
	delete(m.captchaGate.pending, accountID)
	m.captchaGate.mu.Unlock()

	go m.runCaptchaWorker(accountID, uname, apiURL, apiKey, req, waitBeforeSolve)
}

func (m *Manager) runCaptchaWorker(accountID, uname, apiURL, apiKey string, firstReq socket.CaptchaPayload, initialWait time.Duration) {
	req := firstReq
	wait := initialWait

	for {
		if wait > 0 {
			timer := time.NewTimer(wait)
			select {
			case <-m.ctx.Done():
				timer.Stop()
				m.captchaGate.mu.Lock()
				delete(m.captchaGate.inFlight, accountID)
				delete(m.captchaGate.pending, accountID)
				m.captchaGate.mu.Unlock()
				return
			case <-timer.C:
			}
			wait = 0
		}

		ctx, cancel := context.WithTimeout(m.ctx, 16*time.Second)
		ans, ms, err := solveCaptchaFn(ctx, apiURL, apiKey, req.ImageB64)
		cancel()

		m.captchaGate.mu.Lock()
		nextReq, hasPending := m.captchaGate.pending[accountID]
		if hasPending {
			delete(m.captchaGate.pending, accountID)
			m.captchaGate.lastAt[accountID] = time.Now()
			m.captchaGate.lastReqID[accountID] = nextReq.RequestID
			m.captchaGate.lastImgHash[accountID] = hashCaptchaB64(nextReq.ImageB64)
		} else {
			delete(m.captchaGate.inFlight, accountID)
		}
		m.captchaGate.mu.Unlock()

		if err != nil {
			m.addLog("warn", accountID, uname, fmt.Sprintf("Giải Captcha lỗi (%dms): %s", ms, err.Error()))
			_ = m.hub.Send(accountID, socket.ServerCmd{
				Cmd:  "captcha_answer",
				Data: map[string]string{"request_id": req.RequestID, "error": err.Error()},
			})
		} else if !hasPending {
			m.addLog("ok", accountID, uname, fmt.Sprintf("Đã giải Captcha: %s (%dms)", ans, ms))
			_ = m.hub.Send(accountID, socket.ServerCmd{
				Cmd:  "captcha_answer",
				Data: map[string]string{"request_id": req.RequestID, "answer": ans},
			})
			m.notifyUI()
		}

		if !hasPending {
			return
		}
		req = nextReq
		wait = 150 * time.Millisecond
	}
}
