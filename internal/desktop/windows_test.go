//go:build windows

package desktop

import "testing"

// TestEnumWindowsCallbacksExceed2000Limit chá»©ng minh gá»i FindMainWindowByPID & CloseCrashDialogs
// trÃªn 2.500 láº§n liÃªn tiáº¿p KHÃ”NG bao giá» cháº¡m tráº§n 2.000 callback cá»§a Go runtime trÃªn Windows.
func TestEnumWindowsCallbacksExceed2000Limit(t *testing.T) {
	for i := 0; i < 2500; i++ {
		_ = FindMainWindowByPID(99999999)
	}
	for i := 0; i < 100; i++ {
		CloseCrashDialogs()
	}
}

func TestFormatProxyURIPreservesRawSpecialChars(t *testing.T) {
	got := FormatProxyURI("lite.flashproxy.io:9696:user-session-abcd1234:p@ss#1!%", "socks5")
	want := "socks5://user-session-abcd1234:p@ss#1!%@lite.flashproxy.io:9696"
	if got != want {
		t.Fatalf("FormatProxyURI mismatch:\ngot:  %q\nwant: %q", got, want)
	}
}
