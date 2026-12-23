using System;
using Mod.Core;
using ModKit;

namespace Mod.Dhvt
{
    public sealed class DhvtEngine
    {
        private const string LeaseName = "Dhvt";
        public const long CaptchaSettleHoldMs = 450L;
        public const long CaptchaMaxStuckMs = 35000L;

        private readonly DhvtConfig _cfg;
        private readonly DhvtBridge _bridge;
        private readonly DhvtCombat _combat = new DhvtCombat();

        public string StateName { get; private set; } = "WaitWorld";
        public string StatusText { get; private set; } = "Đang vào game...";
        public string Role => _cfg.DhvtRole;
        public int TournamentType => ResolveActiveType(DhvtRules.NowVietnam().Hour);
        public string RegisteredSlot { get; private set; } = "";
        public int CurrentRound { get; private set; }
        public int Wins { get; private set; }
        public int Losses { get; private set; }
        public bool InRing { get; private set; }
        public bool IsChampionToday => IsAllSelectedChampion(DhvtRules.DayKey(DhvtRules.NowVietnam()));

        private string _attemptedSlot = "";
        private string _lostSlot = "";
        private string _closedSlot = "";
        private readonly string[] _championDays = new string[5];
        private int _activeSlotType = 4;
        private string _slotEnteredRing = "";
        private bool _startedOnTask20;
        private bool _task20Checked;
        private bool _ringStarted;
        private bool _ringYAligned;
        private bool _lostStopTriggered;
        private bool _doneEmitted;
        private long _ringEnteredMs;
        private long _ringStartedAtMs;
        private long _ringInitialHp;
        private long _lastTickMs;
        private long _lastOpenNpcMs = -10000;
        private long _lastMenuPickMs = -10000;
        private long _lastMoveMs = -10000;
        private long _lastAntiAfkMs;
        private int _antiAfkDir = 1;
        private long _lastReviveMs = -10000;
        private int _npcOpenAttempts;
        private int _menuSteps;
        private string _regSlotKey = "";
        private int _regSlotPicks;
        private string _lastNpcMsg = "";
        private long _captchaActiveSinceMs;
        private long _captchaClearHoldUntilMs;
        private int _travelMapId = -1;
        private long _travelMapSinceMs;
        private int _xmapResetAttempts;

        public DhvtEngine(DhvtConfig cfg, DhvtBridge bridge)
        {
            _cfg = cfg;
            _bridge = bridge;
            _activeSlotType = _cfg.NormalizedType;
            SyncChampionDaysFromConfig();
        }

        private void SyncChampionDaysFromConfig()
        {
            foreach (var kv in _cfg.ChampionDays)
                if (kv.Key >= 0 && kv.Key <= 4 && !string.IsNullOrEmpty(kv.Value))
                    _championDays[kv.Key] = kv.Value;
            if (!string.IsNullOrEmpty(_cfg.RegisteredSlot) && string.IsNullOrEmpty(RegisteredSlot))
                RegisteredSlot = _cfg.RegisteredSlot;
        }

        private void EmitSlotClosedOnce(string slot, int tType, string msg)
        {
            if (_closedSlot == slot) return;
            _closedSlot = slot;
            _bridge?.SendDhvtEvent("slot_closed", slot, tType, CurrentRound, Wins, Losses, msg);
        }

        private int ResolveActiveType(int hour)
        {
            int[] selected = _cfg.SelectedTypes;
            int active = DhvtRules.ActiveTournamentForHour(selected, hour);
            if (active >= 0) return active;
            for (int i = 0; i < selected.Length; i++)
                if (selected[i] == _activeSlotType) return _activeSlotType;
            return selected[0];
        }

        private bool[] ChampionMaskForDay(string day)
        {
            bool[] mask = new bool[5];
            if (string.IsNullOrEmpty(day)) return mask;
            for (int i = 0; i < 5; i++)
                mask[i] = _championDays[i] == day;
            return mask;
        }

        private bool IsAllSelectedChampion(string day)
        {
            if (string.IsNullOrEmpty(day)) return false;
            int[] selected = _cfg.SelectedTypes;
            for (int i = 0; i < selected.Length; i++)
                if (_championDays[System.Math.Clamp(selected[i], 0, 4)] != day) return false;
            return true;
        }

        public void OnConfigUpdated()
        {
            SyncChampionDaysFromConfig();
            int[] selected = _cfg.SelectedTypes;
            bool keepReg = false;
            int hashIdx = RegisteredSlot.LastIndexOf('#');
            if (hashIdx >= 0 && int.TryParse(RegisteredSlot.Substring(hashIdx + 1), out int regT))
            {
                for (int i = 0; i < selected.Length; i++)
                    if (selected[i] == regT) { keepReg = true; break; }
            }
            if (!keepReg) RegisteredSlot = "";
            _attemptedSlot = "";
            _closedSlot = "";
            _regSlotKey = "";
            _regSlotPicks = 0;
            _lastNpcMsg = "";
            _lostStopTriggered = false;
            bool hasActive = false;
            for (int i = 0; i < selected.Length; i++)
                if (selected[i] == _activeSlotType) { hasActive = true; break; }
            if (!hasActive) _activeSlotType = selected[0];
        }

        public void ResetProgress()
        {
            RegisteredSlot = "";
            _attemptedSlot = "";
            _closedSlot = "";
            _regSlotKey = "";
            _regSlotPicks = 0;
            _lastNpcMsg = "";
            _lostSlot = "";
            for (int i = 0; i < _championDays.Length; i++) _championDays[i] = "";
            CurrentRound = 0;
            Wins = 0;
            Losses = 0;
            _lostStopTriggered = false;
            _doneEmitted = false;
        }

        public void OnDisconnected()
        {
            _captchaActiveSinceMs = 0;
            _captchaClearHoldUntilMs = 0;
            CaptchaSender.Instance.Clear();
            InRing = false;
            _ringStarted = false;
            _combat.ResetRound();
            ControlLease.Release(LeaseName);
            StateName = "WaitWorld";
            StatusText = "Mất kết nối — chờ vào lại";
        }

        public void OnMapLoaded(int mapId, long nowMs)
        {
            _lastAntiAfkMs = nowMs;
            _travelMapId = mapId;
            _travelMapSinceMs = nowMs;
            _xmapResetAttempts = 0;
            HandleMapTransition(mapId, DhvtRules.NowVietnam(), nowMs);
        }

        private void HandleMapTransition(int mapId, DateTime nowDt, long nowMs)
        {
            int tType = ResolveActiveType(nowDt.Hour);
            _activeSlotType = tType;
            if (mapId == DhvtRules.MapRing)
            {
                if (!InRing)
                {
                    InRing = true;
                    CurrentRound++;
                    _ringEnteredMs = nowMs;
                    _ringStartedAtMs = 0;
                    _ringInitialHp = GameOps.Me?.cHP ?? 0;
                    _ringStarted = false;
                    _ringYAligned = false;
                    _slotEnteredRing = DhvtRules.SlotKey(nowDt, tType);
                    _combat.ResetRound();
                    MapRouter.Instance.Cancel();
                    _bridge?.SendDhvtEvent("ring_enter", _slotEnteredRing, tType, CurrentRound, Wins, Losses,
                        $"Lên đài Vòng {CurrentRound} ({DhvtRules.TournamentName(tType)})");
                }
            }
            else if (InRing)
            {
                InRing = false;
                _ringStarted = false;
                _ringStartedAtMs = 0;
                _ringInitialHp = 0;
                _combat.ResetRound();
            }
        }

        public void OnServerMessage(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            DateTime nowDt = DhvtRules.NowVietnam();
            bool onRing = TileMap.mapID == DhvtRules.MapRing || InRing;
            string myName = GameOps.Me?.cName ?? "";
            int tType = ResolveActiveType(nowDt.Hour);
            _activeSlotType = tType;
            DhvtTextSignal sig = DhvtRules.ClassifyServerText(raw, onRing, myName, tType);
            string slot = DhvtRules.SlotKey(nowDt, tType);
            string shortMsg = raw.Trim().Length > 120 ? raw.Trim().Substring(0, 120) : raw.Trim();
            if (!string.IsNullOrEmpty(shortMsg) && StateName == "RegisterNpc23")
                _lastNpcMsg = shortMsg;

            switch (sig)
            {
                case DhvtTextSignal.MatchStarted:
                    _ringStarted = true;
                    _ringStartedAtMs = _lastTickMs > 0 ? _lastTickMs : mSystem.currentTimeMillis();
                    break;
                case DhvtTextSignal.RoundWin:
                    Wins++;
                    _bridge?.SendDhvtEvent("round_win", slot, tType, CurrentRound, Wins, Losses, $"Thắng vòng {CurrentRound}: {shortMsg}");
                    break;
                case DhvtTextSignal.RoundLoss:
                    if (_lostSlot != slot)
                    {
                        _lostSlot = slot;
                        Losses++;
                        _bridge?.SendDhvtEvent("round_loss", slot, tType, CurrentRound, Wins, Losses, $"Thua vòng {CurrentRound}: {shortMsg}");
                        if (_cfg.StopOnLoss) _lostStopTriggered = true;
                    }
                    break;
                case DhvtTextSignal.RegisteredOk:
                    _attemptedSlot = slot;
                    RegisteredSlot = slot;
                    _npcOpenAttempts = 0;
                    _menuSteps = 0;
                    _regSlotPicks = 0;
                    GameOps.CloseMenu();
                    _bridge?.SendDhvtEvent("registered", slot, tType, CurrentRound, Wins, Losses,
                        $"Đã ghi danh {DhvtRules.TournamentName(tType)} ({shortMsg})");
                    break;
                case DhvtTextSignal.RegisterFailed:
                    _attemptedSlot = slot;
                    _npcOpenAttempts = 0;
                    _menuSteps = 0;
                    _regSlotPicks = 0;
                    GameOps.CloseMenu();
                    _bridge?.SendDhvtEvent("register_failed", slot, tType, CurrentRound, Wins, Losses, $"Bỏ khung giờ này: {shortMsg}");
                    break;
                case DhvtTextSignal.ChampionToday:
                    _championDays[System.Math.Clamp(tType, 0, 4)] = DhvtRules.DayKey(nowDt);
                    _attemptedSlot = slot;
                    GameOps.CloseMenu();
                    _bridge?.SendDhvtEvent("champion", slot, tType, CurrentRound, Wins, Losses, $"Đã vô địch {DhvtRules.TournamentName(tType)} hôm nay: {shortMsg}");
                    break;
            }
        }

        public static bool IsCaptchaStuck(long activeSinceMs, long nowMs)
            => activeSinceMs > 0 && nowMs - activeSinceMs >= CaptchaMaxStuckMs;

        public static bool ShouldPauseForCaptcha(bool hasCaptcha, long nowMs, ref long activeSinceMs, ref long clearHoldUntilMs)
        {
            if (hasCaptcha)
            {
                if (activeSinceMs == 0) activeSinceMs = nowMs;
                clearHoldUntilMs = 0;
                return true;
            }
            if (activeSinceMs > 0)
            {
                activeSinceMs = 0;
                clearHoldUntilMs = nowMs + CaptchaSettleHoldMs;
            }
            if (clearHoldUntilMs > 0 && nowMs < clearHoldUntilMs) return true;
            clearHoldUntilMs = 0;
            return false;
        }

        public void Tick(long nowMs)
        {
            _lastTickMs = nowMs;
            if (ModConfig.Paused)
            {
                StateName = "Paused";
                StatusText = "Đang tạm dừng";
                ModHost.HudStatus = StatusText;
                return;
            }
            if (!GameOps.InGame)
            {
                StateName = "WaitWorld";
                StatusText = "Đang vào game / tải bản đồ...";
                return;
            }

            DismissBlockingPopups();

            Char me = GameOps.Me;
            Task t = me?.taskMaint;
            if (!_task20Checked && t != null && t.taskId > 0)
            {
                _task20Checked = true;
                string sub = (t.subNames != null && t.index >= 0 && t.index < t.subNames.Length) ? (t.subNames[t.index] ?? "") : "";
                _startedOnTask20 = DhvtRules.IsOnTask20Dhvt(t.taskId, t.index, sub);
            }

            if (_cfg.StopOnTask20Done && t != null && DhvtRules.IsTask20DhvtFinished(_startedOnTask20, t.taskId, t.index))
            {
                FinishDone("task20_done", $"Đã hoàn thành NV 20 ĐHVT (NV {t.taskId}.{t.index})!");
                return;
            }

            bool hasCaptcha = (GameScr.instance != null && GameScr.instance.mobCapcha != null)
                || CaptchaSender.Instance.PendingCount > 0;
            if (ShouldPauseForCaptcha(hasCaptcha, nowMs, ref _captchaActiveSinceMs, ref _captchaClearHoldUntilMs))
            {
                if (hasCaptcha && IsCaptchaStuck(_captchaActiveSinceMs, nowMs))
                {
                    _captchaActiveSinceMs = 0;
                    _captchaClearHoldUntilMs = 0;
                    CaptchaSender.Instance.Clear();
                    ControlLease.Release(LeaseName);
                    StateName = "Reconnect";
                    StatusText = "Captcha kẹt quá 35s — tự kết nối lại...";
                    ModHost.HudStatus = StatusText;
                    SessionGuard.Instance.ForceRelog("captcha-stuck-35s");
                    return;
                }
                StateName = hasCaptcha ? "Captcha" : "CaptchaSettle";
                StatusText = hasCaptcha ? "Đang giải Captcha — tạm khóa ĐHVT..." : "Captcha vừa nổ — chờ ổn định...";
                ModHost.HudStatus = StatusText;
                return;
            }

            DateTime nowDt = DhvtRules.NowVietnam();
            if (TileMap.mapID == DhvtRules.MapRing && !InRing) HandleMapTransition(DhvtRules.MapRing, nowDt, nowMs);
            else if (TileMap.mapID != DhvtRules.MapRing && InRing) HandleMapTransition(TileMap.mapID, nowDt, nowMs);

            if (TileMap.mapID == DhvtRules.MapRing)
            {
                TickOnRing(nowDt, nowMs);
                ModHost.HudStatus = StatusText;
                return;
            }

            if (GameOps.IsDead)
            {
                MapRouter.Instance.Cancel();
                StateName = "Revive";
                StatusText = "Nhân vật chết — đang hồi sinh về nhà...";
                if (nowMs - _lastReviveMs >= 2000L && GameOps.ReviveToHome()) _lastReviveMs = nowMs;
                ModHost.HudStatus = StatusText;
                return;
            }

            if (_cfg.AutoEatBean) _combat.MaybeEatBean(nowMs);
            // Namek tự buff Trị thương (skill 7) giữ đầy HP/MP khi chờ ở Map 52 (hoặc trước khi lên đài)
            if (_combat.TickNamekSelfHeal(me, nowMs, 85))
            {
                StatusText = $"Namek tự Trị thương (HP {GameOps.HpPercent}% · KI {GameOps.MpPercent}%)";
                ModHost.HudStatus = StatusText;
                return;
            }

            if (_lostStopTriggered)
            {
                FinishDone("lost_stop", $"Đã thua trên đài ({Wins} thắng · {Losses} thua) — dừng theo cấu hình");
                return;
            }

            int[] selected = _cfg.SelectedTypes;
            string today = DhvtRules.DayKey(nowDt);
            bool[] champMask = ChampionMaskForDay(today);

            if (IsAllSelectedChampion(today))
            {
                StateName = "ChampionDone";
                StatusText = selected.Length == 1
                    ? $"Đã vô địch {DhvtRules.TournamentName(selected[0])} hôm nay — ngày mai tự đăng ký lại"
                    : "Đã vô địch toàn bộ giải đã chọn hôm nay — ngày mai tự đăng ký lại";
                StandNearNpc23(nowMs);
                ModHost.HudStatus = StatusText;
                return;
            }

            if (!DhvtRules.InTimeWindow(nowDt, _cfg.TimeWindowEnabled, _cfg.WindowStartH, _cfg.WindowStartM, _cfg.WindowEndH, _cfg.WindowEndM))
            {
                StateName = "WaitWindow";
                StatusText = $"Ngoài khung giờ ({_cfg.WindowStartH:D2}:{_cfg.WindowStartM:D2}–{_cfg.WindowEndH:D2}:{_cfg.WindowEndM:D2})";
                StandNearNpc23(nowMs);
                ModHost.HudStatus = StatusText;
                return;
            }

            int activeT = DhvtRules.ActiveTournamentForHour(selected, nowDt.Hour);
            bool inSlotHour = activeT >= 0;
            int tType = inSlotHour ? activeT : selected[0];
            if (inSlotHour) _activeSlotType = tType;
            string tName = DhvtRules.TournamentName(tType);
            string slot = DhvtRules.SlotKey(nowDt, tType);
            bool champThisType = inSlotHour && champMask[System.Math.Clamp(tType, 0, 4)];
            bool regOk = inSlotHour && RegisteredSlot == slot;
            bool regTried = inSlotHour && _attemptedSlot == slot;
            bool lostThisSlot = inSlotHour && _lostSlot == slot;
            bool preWake = _cfg.AutoScheduleEnabled && DhvtRules.IsPreWakeForSelected(selected, nowDt, _cfg.WakeBeforeMin, champMask);
            bool needMap52 = _cfg.GoMap52Early || preWake || (inSlotHour && !champThisType && !lostThisSlot && (nowDt.Minute < DhvtRules.RegEndMin || regOk));

            if (needMap52 && TileMap.mapID != DhvtRules.MapDhvt)
            {
                StateName = "TravelMap52";
                StatusText = $"Đang Xmap tới Đại hội võ thuật [52] (Map {TileMap.mapID})";
                if (_travelMapId != TileMap.mapID || _travelMapSinceMs == 0)
                {
                    _travelMapId = TileMap.mapID;
                    _travelMapSinceMs = nowMs;
                    _xmapResetAttempts = 0;
                }
                long stuckMs = System.Math.Clamp(_cfg.CheckLagSec, 25, 180) * 1000L;
                bool navFailed = MapRouter.Instance.LastNavFailGoal == DhvtRules.MapDhvt && !MapRouter.Instance.IsBusy;
                bool navTimedOut = nowMs - _travelMapSinceMs >= stuckMs;
                if (navFailed || navTimedOut)
                {
                    _xmapResetAttempts++;
                    _travelMapSinceMs = nowMs;
                    GameOps.CloseMenu();
                    MapRouter.Instance.ResetStuck(nowMs);
                    if (_xmapResetAttempts >= 2)
                    {
                        StatusText = $"Xmap kẹt tại Map {TileMap.mapID} quá lâu — tự reset & kết nối lại";
                        ModHost.HudStatus = StatusText;
                        _bridge?.SendEvent("stuck", StatusText);
                        SessionGuard.Instance.ForceRelog("xmap-stuck");
                        return;
                    }
                    _bridge?.SendEvent("stuck", $"Xmap kẹt tại Map {TileMap.mapID} — tự reset Xmap & thử lại");
                    if (!TileMap.isOfflineMap())
                    {
                        int alt = TileMap.zoneID == 0 ? 1 : 0;
                        GameOps.ChangeZone(alt);
                    }
                }
                if (!MapRouter.Instance.IsBusy || MapRouter.Instance.TargetMapId != DhvtRules.MapDhvt)
                    MapRouter.Instance.GoTo(DhvtRules.MapDhvt);
                ModHost.HudStatus = StatusText;
                return;
            }

            if (!inSlotHour)
            {
                StateName = "WaitSchedule";
                StatusText = $"Chờ giải {DhvtRules.NextSlotLabelForTypes(selected, nowDt, excludeCurrentHour: false, champMask)}";
                StandNearNpc23(nowMs);
                ModHost.HudStatus = StatusText;
                return;
            }
            if (champThisType)
            {
                StateName = "WaitNextSlot";
                StatusText = $"Đã vô địch {tName} hôm nay — chờ giải {DhvtRules.NextSlotLabelForTypes(selected, nowDt, excludeCurrentHour: true, champMask)}";
                StandNearNpc23(nowMs);
                ModHost.HudStatus = StatusText;
                return;
            }
            if (lostThisSlot)
            {
                StateName = "WaitNextSlot";
                StatusText = $"Đã thua {tName} {nowDt.Hour:D2}h — chờ giải {DhvtRules.NextSlotLabelForTypes(selected, nowDt, excludeCurrentHour: true, champMask)}";
                StandNearNpc23(nowMs);
                ModHost.HudStatus = StatusText;
                return;
            }
            if (regTried && !regOk)
            {
                StateName = "WaitNextSlot";
                StatusText = $"Khung {tName} {nowDt.Hour:D2}h không ghi danh được — chờ giải {DhvtRules.NextSlotLabelForTypes(selected, nowDt, excludeCurrentHour: true, champMask)}";
                StandNearNpc23(nowMs);
                ModHost.HudStatus = StatusText;
                return;
            }

            if (regOk)
            {
                if (nowDt.Minute >= DhvtRules.WaitRingGiveUpMin && _slotEnteredRing != slot)
                {
                    StateName = "WaitNextSlot";
                    StatusText = $"Quá {nowDt.Hour:D2}:45 chưa lên đài — chờ giải {DhvtRules.NextSlotLabelForTypes(selected, nowDt, excludeCurrentHour: true, champMask)}";
                    EmitSlotClosedOnce(slot, tType, StatusText);
                    StandNearNpc23(nowMs);
                    ModHost.HudStatus = StatusText;
                    return;
                }
                StateName = nowDt.Minute >= DhvtRules.BackMin ? "WaitSummon" : "Registered";
                StatusText = nowDt.Minute >= DhvtRules.BackMin
                    ? $"Đã ghi danh {tName} {nowDt.Hour:D2}h — đứng cạnh NPC 23 chờ lên đài ({nowDt.Hour:D2}:30)"
                    : $"Đã ghi danh {tName} {nowDt.Hour:D2}h — chờ tới {nowDt.Hour:D2}:25 tập kết lên đài";
                StandNearNpc23(nowMs);
                ModHost.HudStatus = StatusText;
                return;
            }

            if (nowDt.Minute >= DhvtRules.RegEndMin)
            {
                StateName = "WaitNextSlot";
                StatusText = $"Quá giờ ghi danh {nowDt.Hour:D2}:24 — chờ giải {DhvtRules.NextSlotLabelForTypes(selected, nowDt, excludeCurrentHour: true, champMask)}";
                EmitSlotClosedOnce(slot, tType, StatusText);
                StandNearNpc23(nowMs);
                ModHost.HudStatus = StatusText;
                return;
            }

            TickRegisterNpc23(tType, slot, nowMs);
            ModHost.HudStatus = StatusText;
        }

        private void TickRegisterNpc23(int tType, string slot, long nowMs)
        {
            StateName = "RegisterNpc23";
            if (_regSlotKey != slot)
            {
                _regSlotKey = slot;
                _regSlotPicks = 0;
                _lastNpcMsg = "";
            }
            Npc npc = FindNearestNpc23();
            if (npc == null)
            {
                StatusText = "Map 52 — chưa thấy NPC Ghi danh [23]";
                return;
            }
            Char me = GameOps.Me;
            if (me == null) return;
            int floorNy = GameOps.FindFloorY(npc.cx, npc.cy);
            if (System.Math.Abs(me.cx - npc.cx) > 55 || System.Math.Abs(me.cy - floorNy) > 55)
            {
                if (nowMs - _lastMoveMs >= 240L)
                {
                    _lastMoveMs = nowMs;
                    GameOps.TeleportTo(npc.cx, floorNy, snapFloor: true);
                }
                StatusText = $"Đang áp sát NPC Ghi danh ({npc.cx},{floorNy})";
                return;
            }

            if (GameCanvas.menu != null && GameCanvas.menu.showMenu && GameCanvas.menu.menuItems != null)
            {
                // Chặn bấm nhầm menu lạ (vd Ôsin [OK / Từ chối]) khi chưa mở NPC 23
                if (_npcOpenAttempts == 0 && _menuSteps == 0)
                {
                    GameOps.CloseMenu();
                    return;
                }
                if (nowMs - _lastMenuPickMs < 850L) return;
                int sz = GameCanvas.menu.menuItems.size();
                var caps = new string[sz];
                for (int i = 0; i < sz; i++)
                    caps[i] = GameOps.GetCommandText(GameCanvas.menu.menuItems.elementAt(i) as Command);
                if (DhvtRules.MenuShowsAlreadyRegistered(caps))
                {
                    _attemptedSlot = slot;
                    RegisteredSlot = slot;
                    _npcOpenAttempts = 0;
                    _menuSteps = 0;
                    _regSlotPicks = 0;
                    GameOps.CloseMenu();
                    _bridge?.SendDhvtEvent("registered", slot, tType, CurrentRound, Wins, Losses, $"Đã ghi danh {DhvtRules.TournamentName(tType)} từ trước (không bấm Hủy)");
                    return;
                }
                int idx = DhvtRules.FindDhvtMenuIndex(caps, tType);
                if (idx >= 0)
                {
                    _menuSteps++;
                    _regSlotPicks++;
                    if (_menuSteps > 6 || _regSlotPicks > 6)
                    {
                        _attemptedSlot = slot;
                        _menuSteps = 0;
                        GameOps.CloseMenu();
                        string note = string.IsNullOrEmpty(_lastNpcMsg)
                            ? $"Không thể ghi danh {DhvtRules.TournamentName(tType)} sau {_regSlotPicks} bước"
                            : $"Không thể ghi danh {DhvtRules.TournamentName(tType)}: {_lastNpcMsg}";
                        _bridge?.SendDhvtEvent("register_failed", slot, tType, CurrentRound, Wins, Losses, note);
                        return;
                    }
                    _lastMenuPickMs = nowMs;
                    _lastOpenNpcMs = nowMs;
                    _npcOpenAttempts = 0;
                    GameOps.SelectMenuIndex(idx);
                    StatusText = $"Đang chọn \"{caps[idx]}\" tại NPC 23";
                    return;
                }
                _attemptedSlot = slot;
                _menuSteps = 0;
                GameOps.CloseMenu();
                _bridge?.SendDhvtEvent("register_failed", slot, tType, CurrentRound, Wins, Losses,
                    $"Menu NPC 23 không có {DhvtRules.TournamentName(tType)}");
                return;
            }

            if (nowMs - _lastMenuPickMs < 2200L) return;
            if (nowMs - _lastOpenNpcMs >= 3200L)
            {
                if (_npcOpenAttempts >= 5)
                {
                    _npcOpenAttempts = 0;
                    _attemptedSlot = slot;
                    _bridge?.SendDhvtEvent("register_failed", slot, tType, CurrentRound, Wins, Losses, "NPC 23 không mở menu sau 5 lần");
                    return;
                }
                _npcOpenAttempts++;
                _lastOpenNpcMs = nowMs;
                _menuSteps = 0;
                Service.gI().openMenu(DhvtRules.NpcGhiDanh);
                StatusText = $"Đang mở NPC Ghi danh (lần {_npcOpenAttempts})...";
            }
        }

        private void TickOnRing(DateTime nowDt, long nowMs)
        {
            int tType = ResolveActiveType(nowDt.Hour);
            _activeSlotType = tType;
            string slot = DhvtRules.SlotKey(nowDt, tType);
            if (GameOps.IsDead)
            {
                if (_lostSlot != slot)
                {
                    _lostSlot = slot;
                    Losses++;
                    _bridge?.SendDhvtEvent("round_loss", slot, tType, CurrentRound, Wins, Losses, $"Bị hạ trên đài (vòng {CurrentRound})");
                    if (_cfg.StopOnLoss) _lostStopTriggered = true;
                }
                StateName = "Revive";
                StatusText = "Bị hạ trên đài — đang hồi sinh về nhà";
                if (nowMs - _lastReviveMs >= 2000L && GameOps.ReviveToHome()) _lastReviveMs = nowMs;
                return;
            }

            Char me = GameOps.Me;
            if (me == null) return;

            if (!_ringYAligned && nowMs - _ringEnteredMs < 3000L && System.Math.Abs(me.cy - DhvtRules.RingY) > 28)
            {
                if (nowMs - _lastMoveMs >= 800L)
                {
                    _lastMoveMs = nowMs;
                    GameOps.TeleportTo(me.cx, DhvtRules.RingY, snapFloor: false);
                }
                StateName = "OnRingWaitStart";
                StatusText = $"Vòng {CurrentRound} — căn vị trí sàn y=312...";
                return;
            }
            _ringYAligned = true;

            if (_cfg.IsFeeder)
            {
                if (_ringInitialHp <= 0 && me.cHP > 0) _ringInitialHp = me.cHP;
                long fightStartMs = _ringStartedAtMs > 0
                    ? _ringStartedAtMs
                    : (_ringEnteredMs + DhvtRules.StartWaitMaxMs);
                long fightElapsedMs = nowMs - fightStartMs;
                Char opp = DhvtCombat.FindNearestOpponent(me);
                bool untouched = _ringInitialHp <= 0 || me.cHP >= _ringInitialHp;
                bool shouldTiebreak = opp != null && untouched && (
                    (fightElapsedMs >= DhvtRules.FeederTiebreakDelayMs && me.charID < opp.charID)
                    || fightElapsedMs >= 20000L
                );
                if (shouldTiebreak)
                {
                    StateName = "OnRingFight";
                    StatusText = $"Kẹp gặp Kẹp/AFK — {_combat.StepFight(_cfg, nowMs)}";
                    return;
                }
                StateName = "OnRingFeeder";
                StatusText = $"Acc Kẹp (Vòng {CurrentRound}) — đứng yên trên đài";
                return;
            }

            if (!_ringStarted && nowMs - _ringEnteredMs < DhvtRules.StartWaitMaxMs)
            {
                long waitS = System.Math.Max(1L, (DhvtRules.StartWaitMaxMs - (nowMs - _ringEnteredMs)) / 1000L);
                StateName = "OnRingWaitStart";
                StatusText = $"Vòng {CurrentRound} — chờ \"Trận đấu bắt đầu\" (tối đa {waitS}s)";
                return;
            }

            StateName = "OnRingFight";
            StatusText = _combat.StepFight(_cfg, nowMs);
        }

        private void StandNearNpc23(long nowMs)
        {
            Char me = GameOps.Me;
            if (me == null) return;
            if (TileMap.mapID == DhvtRules.MapDhvt)
            {
                Npc npc = FindNearestNpc23();
                if (npc != null)
                {
                    int floorNy = GameOps.FindFloorY(npc.cx, npc.cy);
                    if (System.Math.Abs(me.cx - npc.cx) > 55 || System.Math.Abs(me.cy - floorNy) > 55)
                    {
                        if (nowMs - _lastMoveMs >= 240L)
                        {
                            _lastMoveMs = nowMs;
                            _lastAntiAfkMs = nowMs;
                            GameOps.TeleportTo(npc.cx, floorNy, snapFloor: true);
                        }
                        return;
                    }
                    if (_lastAntiAfkMs == 0) _lastAntiAfkMs = nowMs;
                    if (nowMs - _lastAntiAfkMs >= DhvtRules.AntiAfkIntervalMs)
                    {
                        _lastAntiAfkMs = nowMs;
                        _lastMoveMs = nowMs;
                        _antiAfkDir = -_antiAfkDir;
                        int maxW = System.Math.Max(80, TileMap.pxw - 40);
                        int tx = System.Math.Clamp(npc.cx + _antiAfkDir * 24, 40, maxW);
                        GameOps.TeleportTo(tx, floorNy, snapFloor: true);
                    }
                }
                return;
            }
            // Anti-MKN khi đứng chờ ngoài Map 52 (WaitWindow / ChampionDone)
            if (_lastAntiAfkMs == 0) _lastAntiAfkMs = nowMs;
            if (nowMs - _lastAntiAfkMs >= DhvtRules.AntiAfkIntervalMs)
            {
                _lastAntiAfkMs = nowMs;
                _lastMoveMs = nowMs;
                _antiAfkDir = -_antiAfkDir;
                int maxW = System.Math.Max(80, TileMap.pxw - 40);
                int tx = System.Math.Clamp(me.cx + _antiAfkDir * 24, 40, maxW);
                GameOps.TeleportTo(tx, me.cy, snapFloor: false);
            }
        }

        private static Npc FindNearestNpc23()
        {
            Char me = GameOps.Me;
            if (me == null || GameScr.vNpc == null) return null;
            Npc best = null;
            int bestD = int.MaxValue;
            for (int i = 0; i < GameScr.vNpc.size(); i++)
            {
                if (GameScr.vNpc.elementAt(i) is not Npc n) continue;
                if (n.template == null || n.template.npcTemplateId != DhvtRules.NpcGhiDanh) continue;
                int d = System.Math.Abs(me.cx - n.cx) + System.Math.Abs(me.cy - n.cy);
                if (d < bestD) { bestD = d; best = n; }
            }
            return best;
        }

        private static void DismissOneChatPopup(ChatPopup cp)
        {
            if (cp == null) return;
            ChatPopup.performDelay = 0;
            if (cp.cmdNextLine != null) cp.cmdNextLine.performAction();
            else if (cp.cmdMsg2 != null) cp.cmdMsg2.performAction();
            else if (cp.cmdMsg1 != null && cp.cmdMsg1.idAction != 1000) cp.cmdMsg1.performAction();
            else
            {
                if (ReferenceEquals(cp, ChatPopup.serverChatPopUp)) ChatPopup.serverChatPopUp = null;
                if (ReferenceEquals(cp, ChatPopup.currChatPopup)) ChatPopup.currChatPopup = null;
                Char.isLockKey = false;
            }
        }

        private static void DismissBlockingPopups()
        {
            DismissOneChatPopup(ChatPopup.serverChatPopUp);
            DismissOneChatPopup(ChatPopup.currChatPopup);
            if (GameCanvas.currentDialog != null && GameCanvas.currentDialog == GameCanvas.msgdlg)
                GameCanvas.endDlg();
        }

        private void FinishDone(string reason, string msg)
        {
            StateName = "Done";
            StatusText = msg;
            ModHost.HudStatus = msg;
            if (!_doneEmitted)
            {
                _doneEmitted = true;
                _bridge?.SendAccountDone(reason, Wins, Losses, CurrentRound, msg);
            }
        }
    }
}
