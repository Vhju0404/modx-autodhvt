package store

import (
	"strings"

	"auto-dhvt/internal/model"
)

// DefaultOfficialServers danh sách cụm Server NRO chính Teamobi theo NRlink2 chuẩn gốc.
func DefaultOfficialServers() []model.ServerConfig {
	return []model.ServerConfig{
		{ID: "sv1", Name: "Vũ trụ 1", Host: "dragon1.teamobi.com", Port: 14445},
		{ID: "sv2", Name: "Vũ trụ 2", Host: "dragon2.teamobi.com", Port: 14445},
		{ID: "sv3", Name: "Vũ trụ 3", Host: "dragon3.teamobi.com", Port: 14445},
		{ID: "sv4", Name: "Vũ trụ 4", Host: "dragon4.teamobi.com", Port: 14445},
		{ID: "sv5", Name: "Vũ trụ 5", Host: "dragon5.teamobi.com", Port: 14445},
		{ID: "sv6", Name: "Vũ trụ 6", Host: "dragon6.teamobi.com", Port: 14445},
		{ID: "sv7", Name: "Vũ trụ 7", Host: "dragon7.teamobi.com", Port: 14445},
		{ID: "sv8", Name: "Vũ trụ 8", Host: "dragon10.teamobi.com", Port: 14446},
		{ID: "sv9", Name: "Vũ trụ 9", Host: "dragon10.teamobi.com", Port: 14447},
		{ID: "sv10", Name: "Vũ trụ 10", Host: "dragon10.teamobi.com", Port: 14445},
		{ID: "sv11", Name: "Vũ trụ 11", Host: "dragon11.teamobi.com", Port: 14445},
		{ID: "sv12", Name: "Vũ trụ 12", Host: "dragon12.teamobi.com", Port: 14445},
		{ID: "sv13", Name: "Vũ trụ 13", Host: "dragon13.teamobi.com", Port: 14446},
		{ID: "sv14", Name: "Vũ trụ 14", Host: "dragon14.teamobi.com", Port: 18001},
		{ID: "sv15", Name: "Vũ trụ 15", Host: "dragon15.teamobi.com", Port: 14445},
		{ID: "super1", Name: "Super 1", Host: "dragon11.teamobi.com", Port: 14446},
		{ID: "super2", Name: "Super 2", Host: "dragonsuper.teamobi.com", Port: 17001},
		{ID: "super3", Name: "Super 3", Host: "dragonsuper3.teamobi.com", Port: 17001},
		{ID: "vip2", Name: "VIP 2", Host: "dragon11.teamobi.com", Port: 18001},
		{ID: "u1", Name: "Universe 1", Host: "dragon.indonaga.com", Port: 14445},
		{ID: "naga", Name: "Naga", Host: "dragon.indonaga.com", Port: 14446},
	}
}

func (s *Store) syncOfficialServersLocked() bool {
	defs := DefaultOfficialServers()
	defByID := make(map[string]model.ServerConfig, len(defs))
	for _, d := range defs {
		defByID[d.ID] = d
	}
	dirty := false
	seenID := make(map[string]bool, len(s.Servers))
	for i := range s.Servers {
		seenID[s.Servers[i].ID] = true
		if d, ok := defByID[s.Servers[i].ID]; ok && strings.TrimSpace(s.Servers[i].Host) == "" {
			s.Servers[i].Host = d.Host
			s.Servers[i].Port = d.Port
			dirty = true
		}
	}
	for _, d := range defs {
		if !seenID[d.ID] {
			s.Servers = append(s.Servers, d)
			seenID[d.ID] = true
			dirty = true
		}
	}
	return dirty
}

// NormalizeAccount làm sạch các trường của 1 tài khoản.
func NormalizeAccount(acc model.Account) model.Account {
	acc.Username = strings.TrimSpace(acc.Username)
	acc.Server = model.NormalizeServerID(acc.Server)
	acc.DhvtRole = model.NormalizeRole(acc.DhvtRole)
	if strings.TrimSpace(acc.ProxyID) == "" {
		acc.ProxyID = "auto"
	}
	if acc.CharID < 0 {
		acc.CharID = 0
	}
	return acc
}

// NormalizeSettings chuẩn hóa & kẹp biên an toàn cho toàn bộ Settings Auto ĐHVT.
func NormalizeSettings(cfg model.Settings) model.Settings {
	def := model.DefaultSettings()
	if cfg.SocketPort < 1024 || cfg.SocketPort > 65535 {
		cfg.SocketPort = def.SocketPort
	}
	if cfg.WebPort < 1024 || cfg.WebPort > 65535 {
		cfg.WebPort = def.WebPort
	}
	if strings.TrimSpace(cfg.GameExePath) == "" || !strings.HasSuffix(strings.ToLower(strings.TrimSpace(cfg.GameExePath)), "nroclient250.exe") {
		cfg.GameExePath = def.GameExePath
	}
	if cfg.WindowWidth < 160 || cfg.WindowWidth > 1920 {
		cfg.WindowWidth = def.WindowWidth
	}
	if cfg.WindowHeight < 120 || cfg.WindowHeight > 1080 {
		cfg.WindowHeight = def.WindowHeight
	}
	if cfg.MaxTabs < 1 || cfg.MaxTabs > 2000 {
		cfg.MaxTabs = def.MaxTabs
	}
	if cfg.MaxAccPerProxy < 1 || cfg.MaxAccPerProxy > 50 {
		cfg.MaxAccPerProxy = def.MaxAccPerProxy
	}
	cfg.TournamentTypes = model.NormalizeTournamentTypes(cfg.TournamentTypes, cfg.TournamentType)
	cfg.TournamentType = cfg.TournamentTypes[0]
	cfg.WakeBeforeMin = model.ClampWakeBeforeMin(cfg.WakeBeforeMin)
	cfg.AfterLossMode = model.NormalizeAfterLossMode(cfg.AfterLossMode)
	cfg.SupportSkills = model.NormalizeSupportSkills(cfg.SupportSkills)
	if cfg.WindowStartH < 0 || cfg.WindowStartH > 23 {
		cfg.WindowStartH = 0
	}
	if cfg.WindowStartM < 0 || cfg.WindowStartM > 59 {
		cfg.WindowStartM = 0
	}
	if cfg.WindowEndH < 0 || cfg.WindowEndH > 23 {
		cfg.WindowEndH = 23
	}
	if cfg.WindowEndM < 0 || cfg.WindowEndM > 59 {
		cfg.WindowEndM = 59
	}
	if cfg.GameSpeed < 1.0 || cfg.GameSpeed > 4.0 {
		cfg.GameSpeed = def.GameSpeed
	}
	if cfg.CharSpeed < 4 || cfg.CharSpeed > 15 {
		cfg.CharSpeed = def.CharSpeed
	}
	switch strings.ToLower(strings.TrimSpace(cfg.EcoMode)) {
	case "maponly", "lite", "full", "blackout":
		cfg.EcoMode = strings.ToLower(strings.TrimSpace(cfg.EcoMode))
	default:
		cfg.EcoMode = def.EcoMode
	}
	if cfg.FpsLimit < 8 || cfg.FpsLimit > 60 {
		cfg.FpsLimit = def.FpsLimit
	}
	if cfg.StaggerMs < 200 || cfg.StaggerMs > 15000 {
		cfg.StaggerMs = def.StaggerMs
	}
	if cfg.CheckLagSec < 15 || cfg.CheckLagSec > 300 {
		cfg.CheckLagSec = def.CheckLagSec
	}
	cfg.CaptchaAPIKey = strings.TrimSpace(cfg.CaptchaAPIKey)
	cfg.CaptchaURL = strings.TrimSpace(cfg.CaptchaURL)
	cfg.TelegramToken = strings.TrimSpace(cfg.TelegramToken)
	cfg.TelegramChatID = strings.TrimSpace(cfg.TelegramChatID)
	return cfg
}
