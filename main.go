package main

import (
	"bytes"
	"context"
	"embed"
	"fmt"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"syscall"
	"time"

	"auto-dhvt/internal/desktop"
	"auto-dhvt/internal/store"
)

//go:embed build/windows/icon.ico
var embeddedIconFS embed.FS

const singleInstanceMutex = `Local\ModX_HTeam_AutoDHVT_SingleInstance`

func main() {
	exePath, _ := os.Executable()
	baseDir := filepath.Dir(exePath)
	if wd, err := os.Getwd(); err == nil {
		if _, err2 := os.Stat(filepath.Join(wd, "game")); err2 == nil {
			baseDir = wd
		}
	}
	_ = os.Chdir(baseDir)
	dataDir := filepath.Join(baseDir, "data")
	st, err := store.New(dataDir)
	if err != nil {
		fmt.Fprintf(os.Stderr, "lỗi khởi tạo store: %v\n", err)
		os.Exit(1)
	}
	cfg := st.GetSettings()
	webURL := fmt.Sprintf("http://127.0.0.1:%d", cfg.WebPort)

	mutexHandle, acquired := desktop.AcquireSingleInstance(singleInstanceMutex)
	if !acquired {
		desktop.OpenAppWindow(webURL)
		return
	}
	defer desktop.ReleaseSingleInstance(mutexHandle)

	iconPath := filepath.Join(dataDir, "runtime", "app.ico")
	if rawIcon, err := embeddedIconFS.ReadFile("build/windows/icon.ico"); err == nil && len(rawIcon) > 0 {
		_ = os.MkdirAll(filepath.Dir(iconPath), 0o700)
		if existing, err2 := os.ReadFile(iconPath); err2 != nil || !bytes.Equal(existing, rawIcon) {
			_ = os.WriteFile(iconPath, rawIcon, 0o600)
		}
	}

	var srv *http.Server
	var app *App
	quitFn := func() {
		if app != nil {
			app.Shutdown()
		}
		if srv != nil {
			ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
			_ = srv.Shutdown(ctx)
			cancel()
		}
		desktop.RequestTrayQuit()
	}

	app = NewApp(st, dataDir, quitFn)
	if err := app.Start(); err != nil {
		fmt.Fprintf(os.Stderr, "lỗi mở Socket IPC: %v\n", err)
		os.Exit(1)
	}

	addr := fmt.Sprintf("127.0.0.1:%d", cfg.WebPort)
	ln, err := net.Listen("tcp", addr)
	if err != nil {
		fmt.Fprintf(os.Stderr, "lỗi mở Web QLTK %s: %v\n", addr, err)
		app.Shutdown()
		os.Exit(1)
	}
	srv = &http.Server{Handler: app.BuildHandler()}
	go func() {
		_ = srv.Serve(ln)
	}()

	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, os.Interrupt, syscall.SIGTERM)
	go func() {
		<-sigCh
		quitFn()
	}()

	go func() {
		time.Sleep(250 * time.Millisecond)
		desktop.OpenAppWindow(webURL)
	}()

	desktop.RunTrayLoop(desktop.TrayCallbacks{
		Tooltip:     "MOD X · H TEAM — Auto Đại Hội Võ Thuật (ĐHVT)",
		OpenUILabel: "Mở Web QLTK Auto ĐHVT",
		IconPath:    iconPath,
		OnOpenUI:    func() { desktop.OpenAppWindow(webURL) },
		OnStopAll:   func() { app.mgr.StopAll() },
		OnQuit:      quitFn,
	})
	app.Shutdown()
}
