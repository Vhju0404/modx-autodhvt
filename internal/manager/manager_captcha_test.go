package manager

import (
	"context"
	"sync"
	"testing"
	"time"

	"auto-dhvt/internal/model"
	"auto-dhvt/internal/socket"
	"auto-dhvt/internal/store"
)

func TestCaptchaLatestWinsDropsStaleAnswerAndSolvesNewImage(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	cfg := st.GetSettings()
	cfg.CaptchaAutoSolve = true
	cfg.CaptchaAPIKey = "test_key_123"
	_, _ = st.SaveSettings(cfg)

	acc, _ := st.UpsertAccount(model.Account{
		Username: "cap_user",
		Password: "pw",
		Server:   "super3",
		Enabled:  true,
	})

	mgr := New(st, t.TempDir(), nil)
	firstStarted := make(chan struct{})
	releaseFirst := make(chan struct{})
	secondDone := make(chan struct{})

	var mu sync.Mutex
	var solvedImgs []string

	origFn := solveCaptchaFn
	defer func() { solveCaptchaFn = origFn }()
	solveCaptchaFn = func(ctx context.Context, rawURL, apiKey, b64 string) (string, int64, error) {
		mu.Lock()
		solvedImgs = append(solvedImgs, b64)
		idx := len(solvedImgs)
		mu.Unlock()
		if idx == 1 {
			close(firstStarted)
			<-releaseFirst
			return "OLD1", 25, nil
		}
		close(secondDone)
		return "NEW2", 18, nil
	}

	mgr.handleCaptcha(acc.ID, socket.CaptchaPayload{RequestID: "r1", ImageB64: "img_old"})
	<-firstStarted
	// Ảnh mới đến trong lúc ảnh 1 đang giải -> phải xếp hàng latest-wins
	mgr.handleCaptcha(acc.ID, socket.CaptchaPayload{RequestID: "r2", ImageB64: "img_new"})
	close(releaseFirst)

	select {
	case <-secondDone:
	case <-time.After(3 * time.Second):
		t.Fatalf("timed out waiting for pending captcha image to solve")
	}

	time.Sleep(80 * time.Millisecond)
	mu.Lock()
	defer mu.Unlock()
	if len(solvedImgs) != 2 || solvedImgs[0] != "img_old" || solvedImgs[1] != "img_new" {
		t.Fatalf("expected [img_old, img_new], got %v", solvedImgs)
	}
}
