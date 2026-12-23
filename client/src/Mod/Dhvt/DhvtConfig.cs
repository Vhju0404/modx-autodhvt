using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ModKit;

namespace Mod.Dhvt
{
    public sealed class DhvtConfig
    {
        public string ServerId { get; set; } = "";
        public string DhvtRole { get; set; } = "fighter";
        public int TournamentType { get; set; } = 4;
        public List<int> TournamentTypes { get; } = new List<int> { 4 };
        public bool AutoScheduleEnabled { get; set; } = true;
        public int WakeBeforeMin { get; set; } = 2;
        public Dictionary<int, string> ChampionDays { get; } = new Dictionary<int, string>();
        public string RegisteredSlot { get; set; } = "";
        public string AfterLossMode { get; set; } = "next_slot";
        public bool StopOnTask20Done { get; set; } = true;
        public bool GoMap52Early { get; set; } = true;
        public bool AutoEatBean { get; set; } = true;
        public List<int> SupportSkills { get; } = new List<int> { 6, 8, 12, 13, 19, 20, 21, 22, 23 };
        public bool TimeWindowEnabled { get; set; }
        public int WindowStartH { get; set; }
        public int WindowStartM { get; set; }
        public int WindowEndH { get; set; } = 23;
        public int WindowEndM { get; set; } = 59;
        public bool AutoCaptcha { get; set; } = true;
        public bool AutoStopWhenDone { get; set; } = true;
        public bool PrivacyMode { get; set; }
        public double GameSpeed { get; set; } = 1.5;
        public int CheckLagSec { get; set; } = 45;

        public int[] SelectedTypes => DhvtRules.NormalizeTournamentTypes(TournamentTypes, TournamentType);
        public int NormalizedType => SelectedTypes[0];
        public bool IsFeeder => string.Equals((DhvtRole ?? "").Trim(), "feeder", StringComparison.OrdinalIgnoreCase);
        public bool StopOnLoss => string.Equals((AfterLossMode ?? "").Trim(), "stop", StringComparison.OrdinalIgnoreCase);

        public void LoadFromProfileFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            try
            {
                string raw = File.ReadAllText(path);
                ApplyJson(raw);
            }
            catch { }
        }

        public void ApplyJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return;
            try
            {
                using var doc = JsonDocument.Parse(json);
                ApplyElement(doc.RootElement);
            }
            catch { }
        }

        public void ApplyElement(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty("server", out var sv) && sv.ValueKind == JsonValueKind.String)
                ServerId = sv.GetString() ?? "";
            if (root.TryGetProperty("dhvt_role", out var rl) && rl.ValueKind == JsonValueKind.String)
                DhvtRole = rl.GetString() ?? "fighter";
            if (root.TryGetProperty("champion_days", out var cds) && cds.ValueKind == JsonValueKind.Object)
            {
                ChampionDays.Clear();
                foreach (var prop in cds.EnumerateObject())
                {
                    if (int.TryParse(prop.Name, out int tIdx) && tIdx >= 0 && tIdx <= 4 && prop.Value.ValueKind == JsonValueKind.String)
                    {
                        string dv = (prop.Value.GetString() ?? "").Trim();
                        if (!string.IsNullOrEmpty(dv)) ChampionDays[tIdx] = dv;
                    }
                }
            }
            if (root.TryGetProperty("registered_slot", out var rs) && rs.ValueKind == JsonValueKind.String)
                RegisteredSlot = (rs.GetString() ?? "").Trim();
            if (root.TryGetProperty("settings", out var st) && st.ValueKind == JsonValueKind.Object)
                ApplySettings(st);
            else
                ApplySettings(root);
        }

        private void ApplySettings(JsonElement s)
        {
            if (s.TryGetProperty("tournament_type", out var tt) && tt.TryGetInt32(out int tVal))
                TournamentType = System.Math.Clamp(tVal, 0, 4);
            if (s.TryGetProperty("tournament_types", out var tts) && tts.ValueKind == JsonValueKind.Array)
            {
                TournamentTypes.Clear();
                foreach (var item in tts.EnumerateArray())
                {
                    if (item.TryGetInt32(out int tv) && tv >= 0 && tv <= 4 && !TournamentTypes.Contains(tv))
                        TournamentTypes.Add(tv);
                }
                TournamentTypes.Sort();
                if (TournamentTypes.Count > 0)
                    TournamentType = TournamentTypes[0];
            }
            else if (TournamentTypes.Count == 0)
            {
                TournamentTypes.Add(System.Math.Clamp(TournamentType, 0, 4));
            }
            if (s.TryGetProperty("auto_schedule_enabled", out var ase) && (ase.ValueKind == JsonValueKind.True || ase.ValueKind == JsonValueKind.False))
                AutoScheduleEnabled = ase.GetBoolean();
            if (s.TryGetProperty("wake_before_min", out var wbm) && wbm.TryGetInt32(out int wbv))
                WakeBeforeMin = System.Math.Clamp(wbv, 0, 15);
            if (s.TryGetProperty("after_loss_mode", out var al) && al.ValueKind == JsonValueKind.String)
                AfterLossMode = al.GetString() ?? "next_slot";
            if (s.TryGetProperty("stop_on_task20_done", out var t20) && (t20.ValueKind == JsonValueKind.True || t20.ValueKind == JsonValueKind.False))
                StopOnTask20Done = t20.GetBoolean();
            if (s.TryGetProperty("go_map52_early", out var g52) && (g52.ValueKind == JsonValueKind.True || g52.ValueKind == JsonValueKind.False))
                GoMap52Early = g52.GetBoolean();
            if (s.TryGetProperty("auto_eat_bean", out var eb) && (eb.ValueKind == JsonValueKind.True || eb.ValueKind == JsonValueKind.False))
                AutoEatBean = eb.GetBoolean();
            if (s.TryGetProperty("support_skills", out var sk) && sk.ValueKind == JsonValueKind.Array)
            {
                SupportSkills.Clear();
                foreach (var item in sk.EnumerateArray())
                {
                    if (item.TryGetInt32(out int sid)) SupportSkills.Add(sid);
                }
            }
            if (s.TryGetProperty("time_window_enabled", out var tw) && (tw.ValueKind == JsonValueKind.True || tw.ValueKind == JsonValueKind.False))
                TimeWindowEnabled = tw.GetBoolean();
            if (s.TryGetProperty("window_start_h", out var sh) && sh.TryGetInt32(out int shv)) WindowStartH = System.Math.Clamp(shv, 0, 23);
            if (s.TryGetProperty("window_start_m", out var sm) && sm.TryGetInt32(out int smv)) WindowStartM = System.Math.Clamp(smv, 0, 59);
            if (s.TryGetProperty("window_end_h", out var eh) && eh.TryGetInt32(out int ehv)) WindowEndH = System.Math.Clamp(ehv, 0, 23);
            if (s.TryGetProperty("window_end_m", out var em) && em.TryGetInt32(out int emv)) WindowEndM = System.Math.Clamp(emv, 0, 59);
            if (s.TryGetProperty("captcha_auto_solve", out var cas) && (cas.ValueKind == JsonValueKind.True || cas.ValueKind == JsonValueKind.False))
                AutoCaptcha = cas.GetBoolean();
            else if (s.TryGetProperty("auto_captcha", out var ac) && (ac.ValueKind == JsonValueKind.True || ac.ValueKind == JsonValueKind.False))
                AutoCaptcha = ac.GetBoolean();
            if (s.TryGetProperty("auto_stop_when_done", out var asd) && (asd.ValueKind == JsonValueKind.True || asd.ValueKind == JsonValueKind.False))
                AutoStopWhenDone = asd.GetBoolean();
            if (s.TryGetProperty("privacy_mode", out var pm) && (pm.ValueKind == JsonValueKind.True || pm.ValueKind == JsonValueKind.False))
            {
                PrivacyMode = pm.GetBoolean();
                EcoRender.MaskCredentials = PrivacyMode;
            }
            if (s.TryGetProperty("game_speed", out var gs) && gs.TryGetDouble(out double gsv))
                GameSpeed = System.Math.Clamp(gsv, 1.0, 4.0);
            if (s.TryGetProperty("check_lag_sec", out var cls) && cls.TryGetInt32(out int clv))
                CheckLagSec = System.Math.Clamp(clv, 25, 180);
        }
    }
}
