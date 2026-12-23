package store

import (
	"bytes"
	"crypto/aes"
	"crypto/cipher"
	"crypto/rand"
	"encoding/base64"
	"encoding/csv"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"

	"auto-dhvt/internal/model"
)

const (
	maxHistoryRecords = 3000
	vaultPrefix       = "enc:v1:"
)

// Store quản lý toàn bộ dữ liệu bền vững (tài khoản mã hóa AES-256-GCM, cài đặt, proxy, server, lịch sử nhập code).
type Store struct {
	mu       sync.RWMutex
	dir      string
	vaultKey []byte

	Accounts []model.Account           `json:"accounts"`
	Settings model.Settings            `json:"settings"`
	Proxies  []model.ProxyItem         `json:"proxies"`
	Servers  []model.ServerConfig      `json:"servers"`
	History  []model.DhvtHistoryRecord `json:"history"`
}

func New(dir string) (*Store, error) {
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return nil, err
	}
	key, err := loadOrCreateVaultKey(filepath.Join(dir, ".vault.key"))
	if err != nil {
		return nil, err
	}
	s := &Store{
		dir:      dir,
		vaultKey: key,
		Settings: model.DefaultSettings(),
		Servers:  DefaultOfficialServers(),
	}
	s.loadAll()
	return s, nil
}

func loadOrCreateVaultKey(path string) ([]byte, error) {
	if raw, err := os.ReadFile(path); err == nil {
		dec, err2 := base64.StdEncoding.DecodeString(strings.TrimSpace(string(raw)))
		if err2 == nil && len(dec) == 32 {
			return dec, nil
		}
	}
	key := make([]byte, 32)
	if _, err := io.ReadFull(rand.Reader, key); err != nil {
		return nil, err
	}
	enc := base64.StdEncoding.EncodeToString(key)
	if err := atomicWriteFile(path, []byte(enc), 0o600); err != nil {
		return nil, err
	}
	return key, nil
}

func (s *Store) encrypt(plain string) (string, error) {
	if plain == "" {
		return "", nil
	}
	blk, err := aes.NewCipher(s.vaultKey)
	if err != nil {
		return "", err
	}
	gcm, err := cipher.NewGCM(blk)
	if err != nil {
		return "", err
	}
	nonce := make([]byte, gcm.NonceSize())
	if _, err := io.ReadFull(rand.Reader, nonce); err != nil {
		return "", err
	}
	ct := gcm.Seal(nonce, nonce, []byte(plain), nil)
	return vaultPrefix + base64.StdEncoding.EncodeToString(ct), nil
}

func (s *Store) decrypt(enc string) (string, error) {
	if enc == "" {
		return "", nil
	}
	if !strings.HasPrefix(enc, vaultPrefix) {
		return enc, nil
	}
	raw, err := base64.StdEncoding.DecodeString(strings.TrimPrefix(enc, vaultPrefix))
	if err != nil {
		return "", err
	}
	blk, err := aes.NewCipher(s.vaultKey)
	if err != nil {
		return "", err
	}
	gcm, err := cipher.NewGCM(blk)
	if err != nil {
		return "", err
	}
	ns := gcm.NonceSize()
	if len(raw) < ns {
		return "", errors.New("ciphertext quá ngắn")
	}
	pt, err := gcm.Open(nil, raw[:ns], raw[ns:], nil)
	if err != nil {
		return "", err
	}
	return string(pt), nil
}

func atomicWriteFile(path string, data []byte, perm os.FileMode) error {
	tmp := fmt.Sprintf("%s.tmp.%d", path, time.Now().UnixNano())
	if err := os.WriteFile(tmp, data, perm); err != nil {
		return err
	}
	if err := os.Rename(tmp, path); err != nil {
		_ = os.Remove(path)
		if err2 := os.Rename(tmp, path); err2 != nil {
			_ = os.Remove(tmp)
			return err2
		}
	}
	return nil
}

func (s *Store) loadAll() {
	s.mu.Lock()
	defer s.mu.Unlock()

	if raw, err := os.ReadFile(filepath.Join(s.dir, "settings.json")); err == nil {
		cfg := model.DefaultSettings()
		if json.Unmarshal(raw, &cfg) == nil {
			s.Settings = NormalizeSettings(cfg)
		}
	}
	if raw, err := os.ReadFile(filepath.Join(s.dir, "servers.json")); err == nil {
		var svs []model.ServerConfig
		if json.Unmarshal(raw, &svs) == nil && len(svs) > 0 {
			s.Servers = svs
		}
	}
	if s.syncOfficialServersLocked() {
		_ = s.saveServersLocked()
	}
	if raw, err := os.ReadFile(filepath.Join(s.dir, "proxies.json")); err == nil {
		var ps []model.ProxyItem
		if json.Unmarshal(raw, &ps) == nil {
			s.Proxies = ps
		}
	}
	if raw, err := os.ReadFile(filepath.Join(s.dir, "history.json")); err == nil {
		var h []model.DhvtHistoryRecord
		if json.Unmarshal(raw, &h) == nil {
			s.History = h
		}
	}
	if raw, err := os.ReadFile(filepath.Join(s.dir, "accounts.json")); err == nil {
		var accs []model.Account
		if json.Unmarshal(raw, &accs) == nil {
			for i := range accs {
				accs[i] = NormalizeAccount(accs[i])
				if accs[i].PasswordEnc != "" {
					if pt, err2 := s.decrypt(accs[i].PasswordEnc); err2 == nil {
						accs[i].Password = pt
					}
				}
			}
			s.Accounts = accs
		}
	}
}

func (s *Store) saveSettingsLocked() error {
	b, err := json.MarshalIndent(s.Settings, "", "  ")
	if err != nil {
		return err
	}
	return atomicWriteFile(filepath.Join(s.dir, "settings.json"), b, 0o600)
}

func (s *Store) saveServersLocked() error {
	b, err := json.MarshalIndent(s.Servers, "", "  ")
	if err != nil {
		return err
	}
	return atomicWriteFile(filepath.Join(s.dir, "servers.json"), b, 0o600)
}

func (s *Store) saveProxiesLocked() error {
	b, err := json.MarshalIndent(s.Proxies, "", "  ")
	if err != nil {
		return err
	}
	return atomicWriteFile(filepath.Join(s.dir, "proxies.json"), b, 0o600)
}

func (s *Store) saveHistoryLocked() error {
	if len(s.History) > maxHistoryRecords {
		s.History = s.History[len(s.History)-maxHistoryRecords:]
	}
	b, err := json.MarshalIndent(s.History, "", "  ")
	if err != nil {
		return err
	}
	return atomicWriteFile(filepath.Join(s.dir, "history.json"), b, 0o600)
}

func (s *Store) saveAccountsLocked() error {
	disk := make([]model.Account, len(s.Accounts))
	for i, acc := range s.Accounts {
		cp := acc
		if cp.Password != "" {
			enc, err := s.encrypt(cp.Password)
			if err != nil {
				return err
			}
			cp.PasswordEnc = enc
		}
		cp.Password = ""
		disk[i] = cp
	}
	b, err := json.MarshalIndent(disk, "", "  ")
	if err != nil {
		return err
	}
	return atomicWriteFile(filepath.Join(s.dir, "accounts.json"), b, 0o600)
}

func (s *Store) GetSettings() model.Settings {
	s.mu.RLock()
	defer s.mu.RUnlock()
	cp := s.Settings
	if s.Settings.SupportSkills != nil {
		cp.SupportSkills = append([]int(nil), s.Settings.SupportSkills...)
	}
	cp.TournamentTypes = model.NormalizeTournamentTypes(s.Settings.TournamentTypes, s.Settings.TournamentType)
	cp.TournamentType = cp.TournamentTypes[0]
	return cp
}

func (s *Store) SaveSettings(cfg model.Settings) (model.Settings, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.Settings = NormalizeSettings(cfg)
	if err := s.saveSettingsLocked(); err != nil {
		return s.Settings, err
	}
	return s.Settings, nil
}

func (s *Store) GetHistory(limit int) []model.DhvtHistoryRecord {
	s.mu.RLock()
	defer s.mu.RUnlock()
	if limit <= 0 || limit > len(s.History) {
		limit = len(s.History)
	}
	out := make([]model.DhvtHistoryRecord, limit)
	for i := 0; i < limit; i++ {
		out[i] = s.History[len(s.History)-1-i]
	}
	return out
}

func (s *Store) ClearHistory() error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.History = nil
	return s.saveHistoryLocked()
}

func (s *Store) ExportHistoryCSV() []byte {
	rows := s.GetHistory(maxHistoryRecords)
	var buf bytes.Buffer
	buf.Write([]byte{0xEF, 0xBB, 0xBF})
	w := csv.NewWriter(&buf)
	_ = w.Write([]string{"Thời gian", "Server", "Tài khoản", "Nhân vật", "Giải", "Sự kiện", "Vòng", "Thắng", "Thua", "Chi tiết"})
	for _, r := range rows {
		ts := time.UnixMilli(r.Timestamp).Format("2006-01-02 15:04:05")
		_ = w.Write([]string{
			ts, r.Server, r.Username, r.CharName, r.TournamentName,
			r.Kind, strconv.Itoa(r.Round), strconv.Itoa(r.Wins), strconv.Itoa(r.Losses), r.Message,
		})
	}
	w.Flush()
	return buf.Bytes()
}
