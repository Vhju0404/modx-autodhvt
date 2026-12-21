package socket

import (
	"bufio"
	"context"
	"encoding/json"
	"fmt"
	"net"
	"sync"
	"time"

	"auto-dhvt/internal/model"
)

const DefaultPort = model.DefaultSocketPort

// ClientMsg gói tin NDJSON từ Client (C# / Rust) -> Go Hub (127.0.0.1:20340).
type ClientMsg struct {
	Type      string          `json:"type"`
	AccountID string          `json:"account_id"`
	Username  string          `json:"username"`
	PID       int             `json:"pid,omitempty"`
	BuildSig  string          `json:"sig,omitempty"`
	Payload   json.RawMessage `json:"payload,omitempty"`
}

// TelemetryPayload trạng thái live đẩy định kỳ từ Client Auto ĐHVT.
type TelemetryPayload struct {
	CharID         int    `json:"char_id"`
	CharName       string `json:"char_name"`
	Gender         int    `json:"gender"`
	Power          int64  `json:"power"`
	Gold           int64  `json:"gold"`
	MapID          int    `json:"map_id"`
	MapName        string `json:"map_name"`
	ZoneID         int    `json:"zone_id"`
	CX             int    `json:"cx"`
	CY             int    `json:"cy"`
	HP             int64  `json:"hp"`
	HPMax          int64  `json:"hp_max"`
	MP             int64  `json:"mp"`
	MPMax          int64  `json:"mp_max"`
	TaskID         int    `json:"task_id"`
	TaskIndex      int    `json:"task_index"`
	TaskCount      int    `json:"task_count"`
	TaskSub        string `json:"task_sub,omitempty"`
	DhvtRole       string `json:"dhvt_role"`
	TournamentType int    `json:"tournament_type"`
	RegisteredSlot string `json:"registered_slot,omitempty"`
	Round          int    `json:"round"`
	Wins           int    `json:"wins"`
	Losses         int    `json:"losses"`
	ChampionToday  bool   `json:"champion_today"`
	InRing         bool   `json:"in_ring"`
	FSMState       string `json:"fsm_state"`
	StatusText     string `json:"status_text"`
	Paused         bool   `json:"paused"`
	BlackScreen    bool   `json:"black_screen"`
	ActiveProxy    string `json:"active_proxy"`
}

// DhvtEventPayload sự kiện ĐHVT (đăng ký, lên đài, thắng, thua, vô địch).
type DhvtEventPayload struct {
	CharID         int    `json:"char_id"`
	CharName       string `json:"char_name"`
	Kind           string `json:"kind"`
	Slot           string `json:"slot,omitempty"`
	TournamentType int    `json:"tournament_type"`
	Round          int    `json:"round"`
	Wins           int    `json:"wins"`
	Losses         int    `json:"losses"`
	Message        string `json:"message,omitempty"`
}

// AccountDonePayload báo tài khoản hoàn tất ĐHVT (xong NV 20 hoặc dừng sau thua).
type AccountDonePayload struct {
	CharID   int    `json:"char_id"`
	CharName string `json:"char_name"`
	Wins     int    `json:"wins"`
	Losses   int    `json:"losses"`
	Rounds   int    `json:"rounds"`
	Reason   string `json:"reason,omitempty"`
	Message  string `json:"message,omitempty"`
}

// EventPayload sự kiện nóng chung từ Client Mod.
type EventPayload struct {
	Kind    string `json:"kind"`
	Message string `json:"message"`
}

// CaptchaPayload ảnh PNG base64 từ Client gửi lên Go QLTK giải hộ.
type CaptchaPayload struct {
	RequestID string `json:"request_id"`
	ImageB64  string `json:"image_b64"`
	Hint      string `json:"hint,omitempty"`
}

// ServerCmd gói tin NDJSON từ Go Hub -> Client Mod.
type ServerCmd struct {
	Cmd  string      `json:"cmd"`
	Data interface{} `json:"data,omitempty"`
}

type clientConn struct {
	accountID string
	conn      net.Conn
	writeMu   sync.Mutex
}

func (c *clientConn) send(cmd ServerCmd) error {
	b, err := json.Marshal(cmd)
	if err != nil {
		return err
	}
	b = append(b, '\n')
	c.writeMu.Lock()
	defer c.writeMu.Unlock()
	_ = c.conn.SetWriteDeadline(time.Now().Add(5 * time.Second))
	_, err = c.conn.Write(b)
	return err
}

// Handlers callback khi nhận gói từ Client hoặc khi ngắt kết nối.
type Handlers struct {
	CanAcceptHello func(accountID, username string, pid int, sig string) bool
	OnHello        func(accountID, username string, pid int, sig string)
	OnTelemetry    func(accountID string, t TelemetryPayload)
	OnDhvtEvent    func(accountID string, r DhvtEventPayload)
	OnAccountDone  func(accountID string, d AccountDonePayload)
	OnEvent        func(accountID string, e EventPayload)
	OnCaptcha      func(accountID string, req CaptchaPayload)
	OnDisconnect   func(accountID string)
}

type Hub struct {
	port     int
	handlers Handlers

	mu       sync.RWMutex
	listener net.Listener
	clients  map[string]*clientConn
	closed   bool
}

func NewHub(port int, handlers Handlers) *Hub {
	if port <= 0 {
		port = DefaultPort
	}
	return &Hub{
		port:     port,
		handlers: handlers,
		clients:  make(map[string]*clientConn),
	}
}

func (h *Hub) Port() int { return h.port }

func (h *Hub) Start(ctx context.Context) error {
	addr := fmt.Sprintf("127.0.0.1:%d", h.port)
	ln, err := net.Listen("tcp", addr)
	if err != nil {
		return fmt.Errorf("không mở được cổng Socket %s: %w", addr, err)
	}
	h.mu.Lock()
	h.listener = ln
	h.mu.Unlock()

	go func() {
		<-ctx.Done()
		h.Close()
	}()

	go func() {
		for {
			conn, err := ln.Accept()
			if err != nil {
				h.mu.RLock()
				closed := h.closed
				h.mu.RUnlock()
				if closed {
					return
				}
				continue
			}
			go h.serveConn(conn)
		}
	}()
	return nil
}

func (h *Hub) Close() {
	h.mu.Lock()
	h.closed = true
	ln := h.listener
	conns := make([]*clientConn, 0, len(h.clients))
	for _, c := range h.clients {
		conns = append(conns, c)
	}
	h.clients = make(map[string]*clientConn)
	h.mu.Unlock()

	if ln != nil {
		_ = ln.Close()
	}
	for _, c := range conns {
		_ = c.conn.Close()
	}
}

func (h *Hub) IsConnected(accountID string) bool {
	h.mu.RLock()
	_, ok := h.clients[accountID]
	h.mu.RUnlock()
	return ok
}

func (h *Hub) Send(accountID string, cmd ServerCmd) error {
	h.mu.RLock()
	c, ok := h.clients[accountID]
	h.mu.RUnlock()
	if !ok {
		return fmt.Errorf("tài khoản %s chưa kết nối socket", accountID)
	}
	return c.send(cmd)
}

func (h *Hub) Broadcast(cmd ServerCmd) {
	h.mu.RLock()
	list := make([]*clientConn, 0, len(h.clients))
	for _, c := range h.clients {
		list = append(list, c)
	}
	h.mu.RUnlock()
	for _, c := range list {
		_ = c.send(cmd)
	}
}

func (h *Hub) serveConn(conn net.Conn) {
	defer conn.Close()
	cc := &clientConn{conn: conn}
	var accountID string
	registered := false

	sc := bufio.NewScanner(conn)
	sc.Buffer(make([]byte, 0, 64*1024), 4*1024*1024)

	for sc.Scan() {
		line := sc.Bytes()
		if len(line) == 0 {
			continue
		}
		var msg ClientMsg
		if err := json.Unmarshal(line, &msg); err != nil {
			continue
		}
		if msg.Type == "hello" {
			if msg.AccountID == "" {
				return
			}
			if h.handlers.CanAcceptHello != nil && !h.handlers.CanAcceptHello(msg.AccountID, msg.Username, msg.PID, msg.BuildSig) {
				_ = cc.send(ServerCmd{Cmd: "exit", Data: map[string]string{"reason": "rejected_hello"}})
				return
			}
			accountID = msg.AccountID
			cc.accountID = accountID
			h.mu.Lock()
			if old, exists := h.clients[accountID]; exists && old != cc {
				_ = old.conn.Close()
			}
			h.clients[accountID] = cc
			h.mu.Unlock()
			registered = true
			if h.handlers.OnHello != nil {
				h.handlers.OnHello(msg.AccountID, msg.Username, msg.PID, msg.BuildSig)
			}
			continue
		}
		if !registered {
			continue
		}
		switch msg.Type {
		case "telemetry":
			var p TelemetryPayload
			if json.Unmarshal(msg.Payload, &p) == nil && h.handlers.OnTelemetry != nil {
				h.handlers.OnTelemetry(accountID, p)
			}
		case "dhvt_event":
			var p DhvtEventPayload
			if json.Unmarshal(msg.Payload, &p) == nil && h.handlers.OnDhvtEvent != nil {
				h.handlers.OnDhvtEvent(accountID, p)
			}
		case "account_done":
			var p AccountDonePayload
			if json.Unmarshal(msg.Payload, &p) == nil && h.handlers.OnAccountDone != nil {
				h.handlers.OnAccountDone(accountID, p)
			}
		case "event":
			var p EventPayload
			if json.Unmarshal(msg.Payload, &p) == nil && h.handlers.OnEvent != nil {
				h.handlers.OnEvent(accountID, p)
			}
		case "captcha_request":
			var p CaptchaPayload
			if json.Unmarshal(msg.Payload, &p) == nil && h.handlers.OnCaptcha != nil {
				h.handlers.OnCaptcha(accountID, p)
			}
		}
	}

	if registered && accountID != "" {
		removed := false
		h.mu.Lock()
		if cur, ok := h.clients[accountID]; ok && cur == cc {
			delete(h.clients, accountID)
			removed = true
		}
		h.mu.Unlock()
		if removed && h.handlers.OnDisconnect != nil {
			h.handlers.OnDisconnect(accountID)
		}
	}
}
