using System;
using Mod.Core;

namespace Mod.Dhvt
{
    public static class DhvtSelfTest
    {
        public static void Run(Action<string, bool> check)
        {
            // 1. Lịch 5 giải ĐHVT & khung giờ
            bool schedOk = DhvtRules.IsSlotHour(0, 8) && DhvtRules.IsSlotHour(0, 14) && !DhvtRules.IsSlotHour(0, 12)
                && DhvtRules.IsSlotHour(4, 12) && DhvtRules.IsSlotHour(4, 17) && DhvtRules.IsSlotHour(4, 22) && DhvtRules.IsSlotHour(4, 23);
            check("DHVT: Lich 5 giai co dinh khop ground-truth", schedOk);

            // 2. Menu NPC 23 Ghi danh
            int m1 = DhvtRules.FindDhvtMenuIndex(new[] { "Thông tin", "Đăng kí", "Siêu hạng" }, 4);
            int m2 = DhvtRules.FindDhvtMenuIndex(new[] { "Giải Nhi đồng", "Giải Ngoại hạng (2000 vàng)" }, 4);
            check("DHVT: Chon dung dong Dang ky & ten giai tai NPC 23", m1 == 1 && m2 == 1);

            // 3. Phân loại chữ server: Trận đấu bắt đầu / thắng / thua / vô địch / đăng ký
            bool txtOk = DhvtRules.ClassifyServerText("Trận đấu bắt đầu!", true, "HeroA") == DhvtTextSignal.MatchStarted
                && DhvtRules.ClassifyServerText("Trận đấu sẽ bắt đầu sau 3 giây", true, "HeroA") == DhvtTextSignal.None
                && DhvtRules.ClassifyServerText("Đối thủ kiệt sức, HeroA đã thắng", true, "HeroA") == DhvtTextSignal.RoundWin
                && DhvtRules.ClassifyServerText("Đối thủ kiệt sức, HeroB đã thắng", true, "HeroA") == DhvtTextSignal.None
                && DhvtRules.ClassifyServerText("Đăng ký thành công giải Ngoại hạng", false, "HeroA") == DhvtTextSignal.RegisteredOk
                && DhvtRules.ClassifyServerText("Bạn đã vô địch giải gần đây", false, "HeroA") == DhvtTextSignal.ChampionToday
                && DhvtRules.ClassifyServerText("Bạn đã bị loại khỏi giải", true, "HeroA") == DhvtTextSignal.RoundLoss;
            check("DHVT: Phan loai chu server thang/thua/vo dich/dang ky", txtOk);

            // 4. Xmap 3 hành tinh -> Đại hội võ thuật (Map 52)
            var g = new MapGraph();
            var pTd = g.FindPath(0, DhvtRules.MapDhvt, 0, allowCapsule: false, planet: 0);
            var pNm = g.FindPath(7, DhvtRules.MapDhvt, 0, allowCapsule: false, planet: 1);
            var pXd = g.FindPath(14, DhvtRules.MapDhvt, 0, allowCapsule: false, planet: 2);
            bool xmapOk = pTd != null && pTd.Count > 0 && pNm != null && pNm.Count > 0 && pXd != null && pXd.Count > 0;
            check("DHVT: Xmap 3 hanh tinh -> Dai hoi vo thuat (Map 52)", xmapOk);

            // 5. Nhận diện NV 20.1 & dừng khi xong NV 20
            bool task20Ok = DhvtRules.IsOnTask20Dhvt(20, 1, "Đại hội võ thuật")
                && !DhvtRules.IsTask20DhvtFinished(true, 20, 1)
                && DhvtRules.IsTask20DhvtFinished(true, 20, 2)
                && DhvtRules.IsTask20DhvtFinished(true, 21, 0);
            check("DHVT: Nhan dien NV 20.1 va tu dung khi hoan tat", task20Ok);

            // 6. Chữ ký IPC DHVT 16 hex
            string sig = DhvtBridge.ComputeSessionSig("acc_001");
            check("DHVT: Chu ky IPC FNV-1a 16 hex", sig.Length == 16 && sig == DhvtBridge.ComputeSessionSig("acc_001"));

            // 7. Đồng bộ privacy_mode -> EcoRender.MaskCredentials
            bool prevMask = ModKit.EcoRender.MaskCredentials;
            var cfg = new DhvtConfig();
            cfg.ApplyJson("{\"dhvt_role\":\"feeder\",\"settings\":{\"tournament_type\":4,\"privacy_mode\":true}}");
            bool cfgOk = cfg.IsFeeder && cfg.NormalizedType == 4 && ModKit.EcoRender.MaskCredentials;
            ModKit.EcoRender.MaskCredentials = prevMask;
            check("DHVT: Config sync role + privacy_mode che ten", cfgOk);

            // 8. Captcha pause 450ms + relog 35s watchdog
            long cSince = 0, cHold = 0;
            bool capOk = DhvtEngine.ShouldPauseForCaptcha(true, 1000, ref cSince, ref cHold)
                && DhvtEngine.ShouldPauseForCaptcha(false, 2000, ref cSince, ref cHold)
                && !DhvtEngine.ShouldPauseForCaptcha(false, 2500, ref cSince, ref cHold)
                && !DhvtEngine.IsCaptchaStuck(1000, 35999)
                && DhvtEngine.IsCaptchaStuck(1000, 36000);
            check("DHVT: Tam khoa FSM khi giai Captcha + 450ms + relog 35s", capOk);

            // 9. Captcha contract captcha_auto_solve + ShouldRetryCaptcha 1-1 reg-up-vao-pt
            var cfgCap = new DhvtConfig();
            cfgCap.ApplyJson("{\"settings\":{\"captcha_auto_solve\":false}}");
            bool retryGateOk = !cfgCap.AutoCaptcha
                && !DhvtPlugin.ShouldRetryCaptcha(true, 0, true, 0, 5000, 1000, 4000, 0)   // mới nhận đáp án 1s -> chưa retry
                && DhvtPlugin.ShouldRetryCaptcha(true, 0, true, 0, 8600, 1000, 4000, 0)    // quá 4.5s sau đáp án -> retry
                && !DhvtPlugin.ShouldRetryCaptcha(true, 0, true, 0, 7500, 1000, 0, 0)      // chưa đủ 7s không đáp án -> chưa retry
                && DhvtPlugin.ShouldRetryCaptcha(true, 0, true, 0, 8100, 1000, 0, 0)       // đủ 7s không đáp án -> retry
                && !DhvtPlugin.ShouldRetryCaptcha(true, 0, true, 0, 10000, 1000, 0, 15000) // đang fatal backoff 15s -> chặn
                && !DhvtPlugin.ShouldRetryCaptcha(true, 0, true, 4, 20000, 1000, 0, 0)     // chạm trần 4 lần -> chặn
                && DhvtPlugin.IsFatalCaptchaError("HTTP 403: Key hết lượt");
            check("DHVT: Hop dong captcha_auto_solve + gate retry 4.5s/7s/15s", retryGateOk);

            // 10. Gio server VN (UTC+7), Anti-MKN 25s, tie-break Kep gap Kep 8s
            DateTime vnNow = DhvtRules.NowVietnam();
            DateTime utcPlus7 = DateTime.UtcNow.AddHours(7);
            bool vnClockOk = System.Math.Abs((vnNow - utcPlus7).TotalSeconds) < 2.0
                && DhvtRules.AntiAfkIntervalMs == 25000L
                && DhvtRules.FeederTiebreakDelayMs == 8000L;
            check("DHVT: Gio server VN UTC+7 + Anti-MKN 25s + tiebreak Kep 8s", vnClockOk);

            // 11. Dong bo check_lag_sec + MapRouter.ResetStuck
            var cfgLag = new DhvtConfig();
            cfgLag.ApplyJson("{\"settings\":{\"check_lag_sec\":60}}");
            MapRouter.Instance.GoTo(DhvtRules.MapDhvt);
            bool routerSticky = MapRouter.Instance.IsBusy && MapRouter.Instance.TargetMapId == DhvtRules.MapDhvt;
            MapRouter.Instance.ResetStuck(1000);
            bool routerReset = !MapRouter.Instance.IsBusy && MapRouter.Instance.LastNavFailGoal == -1;
            check("DHVT: Dong bo check_lag_sec + ResetStuck MapRouter", cfgLag.CheckLagSec == 60 && routerSticky && routerReset);

            // 12. TilePathfinder one-way T_TOP khong bao gio tra zero-hop tren cau/vach da
            int tmw = 20, tmh = 20;
            int[] types = new int[tmw * tmh];
            for (int x = 0; x < tmw; x++) types[19 * tmw + x] = TileMap.T_SOLIDGROUND | TileMap.T_TOP;
            for (int x = 4; x <= 16; x++) types[12 * tmw + x] = TileMap.T_TOP;
            bool bfsOk = TilePathfinder.TryComputeNextHop(tmw, tmh, types, 252, 288, 48, 456, 72, out int bx, out int by, out _)
                && (System.Math.Abs(bx - 252) > 2 || System.Math.Abs(by - 288) > 2)
                && TilePathfinder.TryComputeNextHop(tmw, tmh, types, 252, 336, 252, 264, 72, out int ux, out int uy, out _)
                && ux == 252 && uy < 336;
            check("DHVT: TilePathfinder T_TOP 1 chieu & chong zero-hop", bfsOk);

            // 13. Multi-tournament chon nhieu giai (tournament_types) + bat thieu ngoc
            var cfgMulti = new DhvtConfig();
            cfgMulti.ApplyJson("{\"settings\":{\"tournament_type\":4,\"tournament_types\":[4,0,1,1,9]}}");
            int[] sel = cfgMulti.SelectedTypes;
            bool multiOk = sel.Length == 3 && sel[0] == 0 && sel[1] == 1 && sel[2] == 4
                && DhvtRules.ActiveTournamentForHour(sel, 13) == 1
                && DhvtRules.ActiveTournamentForHour(sel, 14) == 0
                && DhvtRules.ActiveTournamentForHour(sel, 15) == -1
                && DhvtRules.ClassifyServerText("Bạn không đủ ngọc để đăng ký", false, "HeroA", 1) == DhvtTextSignal.RegisterFailed
                && DhvtRules.ClassifyServerText("Chào mừng [Bạn chỉ có thể tham gia giải Ngoại hạng và Siêu hạng]", false, "HeroA", 1) == DhvtTextSignal.RegisterFailed
                && DhvtRules.ClassifyServerText("Chào mừng [Bạn chỉ có thể tham gia giải Ngoại hạng và Siêu hạng]", false, "HeroA", 4) == DhvtTextSignal.None;
            check("DHVT: Multi-tournament chon nhieu giai + bat thieu ngoc + SM", multiOk);

            // 14. Auto-schedule ON/OFF contract: pre-wake Map 52, champion_days sync, champion personal vs broadcast
            var cfgSched = new DhvtConfig();
            cfgSched.ApplyJson("{\"champion_days\":{\"1\":\"2026-12-24\"},\"settings\":{\"tournament_types\":[1,4],\"auto_schedule_enabled\":true,\"wake_before_min\":2,\"go_map52_early\":false}}");
            bool[] mask = new bool[5];
            mask[1] = true;
            DateTime dt2158 = new DateTime(2026, 12, 24, 21, 58, 0);
            DateTime dt1258 = new DateTime(2026, 12, 24, 12, 58, 0);
            bool sched14Ok = cfgSched.AutoScheduleEnabled && cfgSched.WakeBeforeMin == 2
                && cfgSched.ChampionDays.TryGetValue(1, out string cd1) && cd1 == "2026-12-24"
                && DhvtRules.IsPreWakeForSelected(new[] { 1, 4 }, dt2158, 2, mask)
                && !DhvtRules.IsPreWakeForSelected(new[] { 1, 4 }, dt1258, 2, mask)
                && DhvtRules.ClassifyServerText("Chúc mừng bạn đã vô địch giải Ngoại hạng", false, "HeroA", 4) == DhvtTextSignal.ChampionToday
                && DhvtRules.ClassifyServerText("Chúc mừng Goku đã vô địch giải Ngoại hạng", false, "HeroA", 4) == DhvtTextSignal.None
                && DhvtRules.ClassifyServerText("Giải đấu bị hủy vì không đủ thí sinh", false, "HeroA", 4) == DhvtTextSignal.RegisterFailed;
            check("DHVT: Auto-schedule pre-wake + champion_days + bat vo dich ca nhan", sched14Ok);

            // 15. Chan bam nham "Huy dang ky" khi da ghi danh truoc do + khong coi "huy dang ky thanh cong" la RegisteredOk
            bool cancelGuardOk = DhvtRules.MenuShowsAlreadyRegistered(new[] { "Thông tin", "Hủy đăng ký", "Siêu hạng" })
                && DhvtRules.FindDhvtMenuIndex(new[] { "Thông tin", "Hủy đăng ký", "Đóng" }, 4) == -1
                && DhvtRules.ClassifyServerText("Bạn đã hủy đăng ký thành công", false, "HeroA", 4) == DhvtTextSignal.None;
            check("DHVT: Chan bam nham Huy dang ky va phan loai chuan", cancelGuardOk);
        }
    }
}
