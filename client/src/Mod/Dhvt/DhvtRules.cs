using System;
using ModKit;

namespace Mod.Dhvt
{
    public enum DhvtTextSignal
    {
        None = 0,
        MatchStarted = 1,
        RoundWin = 2,
        RoundLoss = 3,
        RegisteredOk = 4,
        RegisterFailed = 5,
        ChampionToday = 6
    }

    public static class DhvtRules
    {
        public const int MapDhvt = 52;
        public const int MapRing = 51;
        public const short NpcGhiDanh = 23;
        public const int RingY = 312;
        public const int RegEndMin = 25;
        public const int BackMin = 25;
        public const int WaitRingGiveUpMin = 45;
        public const long StartWaitMaxMs = 25000L;
        public const long AntiAfkIntervalMs = 25000L;
        public const long FeederTiebreakDelayMs = 8000L;

        /// <summary>
        /// Giờ chuẩn máy chủ NRO TeaMobi (Việt Nam UTC+7), không phụ thuộc múi giờ Windows/VPS (vd UTC+8/UTC+0).
        /// </summary>
        public static DateTime NowVietnam() => DateTime.UtcNow.AddHours(7);

        public static readonly string[] TournamentNames =
        {
            "Nhi đồng", "Siêu cấp 1", "Siêu cấp 2", "Siêu cấp 3", "Ngoại hạng"
        };

        public static readonly string[] TournamentMenuKeys =
        {
            "nhidong", "sieucap1", "sieucap2", "sieucap3", "ngoaihang"
        };

        public static readonly int[][] TournamentHours =
        {
            new[] { 8, 14, 18 },
            new[] { 9, 13, 19 },
            new[] { 10, 15, 20 },
            new[] { 11, 16, 21 },
            new[] { 12, 17, 22, 23 }
        };

        public static string TournamentName(int type) => TournamentNames[System.Math.Clamp(type, 0, 4)];
        public static string DayKey(DateTime dt) => $"{dt.Year:D4}-{dt.Month:D2}-{dt.Day:D2}";
        public static string SlotKey(DateTime dt, int type) => $"{DayKey(dt)}@{dt.Hour:D2}#{System.Math.Clamp(type, 0, 4)}";

        public static bool IsSlotHour(int type, int hour)
        {
            int[] hrs = TournamentHours[System.Math.Clamp(type, 0, 4)];
            for (int i = 0; i < hrs.Length; i++)
                if (hrs[i] == hour) return true;
            return false;
        }

        public static bool InTimeWindow(DateTime dt, bool enabled, int h1, int m1, int h2, int m2)
        {
            if (!enabled) return true;
            int cur = dt.Hour * 60 + dt.Minute;
            int start = System.Math.Clamp(h1, 0, 23) * 60 + System.Math.Clamp(m1, 0, 59);
            int end = System.Math.Clamp(h2, 0, 23) * 60 + System.Math.Clamp(m2, 0, 59);
            return start <= end ? (cur >= start && cur <= end) : (cur >= start || cur <= end);
        }

        public static string NextSlotLabel(int type, DateTime dt)
        {
            int[] hrs = TournamentHours[System.Math.Clamp(type, 0, 4)];
            for (int i = 0; i < hrs.Length; i++)
            {
                if (hrs[i] > dt.Hour || (hrs[i] == dt.Hour && dt.Minute < RegEndMin))
                    return $"{hrs[i]:D2}:00";
            }
            return $"{hrs[0]:D2}:00 ngày mai";
        }

        public static int FindDhvtMenuIndex(string[] options, int type)
        {
            if (options == null || options.Length == 0) return -1;
            string key = TournamentMenuKeys[System.Math.Clamp(type, 0, 4)];
            for (int i = 0; i < options.Length; i++)
                if (ModConfig.Fold(options[i]).Contains(key)) return i;
            for (int i = 0; i < options.Length; i++)
            {
                string f = ModConfig.Fold(options[i]);
                if (f.Contains("dangky") || f.Contains("dangki") || f.Contains("thamgiagiai") || f.Contains("ghidanh"))
                    return i;
            }
            for (int i = 0; i < options.Length; i++)
            {
                string f = ModConfig.Fold(options[i]);
                if (f == "ok" || f == "dongy" || f == "co" || f == "xacnhan" || f.Contains("dongy"))
                    return i;
            }
            return -1;
        }

        private static string TrimNonAlnumStart(string s)
        {
            int i = 0;
            while (i < s.Length && !char.IsLetterOrDigit(s[i])) i++;
            return s.Substring(i);
        }

        public static bool IsExhaustedWinForMe(string folded, string myName)
        {
            if (string.IsNullOrEmpty(folded) || string.IsNullOrEmpty(myName)) return false;
            int idx = folded.IndexOf("doithukietsuc", StringComparison.Ordinal);
            if (idx < 0) return false;
            string name = TrimNonAlnumStart(ModConfig.Fold(myName));
            if (name.Length == 0) return false;
            string rest = TrimNonAlnumStart(folded.Substring(idx + "doithukietsuc".Length));
            return rest.StartsWith(name + "dathang", StringComparison.Ordinal);
        }

        public static DhvtTextSignal ClassifyServerText(string raw, bool onRing, string myName)
        {
            string f = ModConfig.Fold(raw);
            if (f.Length == 0) return DhvtTextSignal.None;
            if (onRing && f.Contains("trandaubatdau")) return DhvtTextSignal.MatchStarted;
            if (onRing && f.Contains("doithukietsuc"))
                return IsExhaustedWinForMe(f, myName) ? DhvtTextSignal.RoundWin : DhvtTextSignal.None;
            if (f.Contains("vodichgiaiganday") || (f.Contains("davodich") && f.Contains("ganday")))
                return DhvtTextSignal.ChampionToday;
            if (f.Contains("dangkythanhcong") || f.Contains("dangkithanhcong") || f.Contains("dadangky") || f.Contains("dadangki"))
                return DhvtTextSignal.RegisteredOk;
            if (!onRing && (f.Contains("khongdusucmanh") || f.Contains("vuotquasucmanh")
                || (f.Contains("khongdu") && f.Contains("vang"))
                || (f.Contains("hethan") && f.Contains("dangky"))
                || f.Contains("dahetgio")
                || (f.Contains("baotri") && f.Contains("phut"))))
                return DhvtTextSignal.RegisterFailed;
            if (onRing && (f.Contains("thatbai") || f.Contains("bandathua") || f.Contains("biloai")))
                return DhvtTextSignal.RoundLoss;
            if (onRing && (f.Contains("chienthang") || f.Contains("bandathang")))
                return DhvtTextSignal.RoundWin;
            return DhvtTextSignal.None;
        }

        public static bool IsOnTask20Dhvt(int taskId, int taskIndex, string subName)
        {
            if (taskId == 20 && taskIndex == 1) return true;
            string f = ModConfig.Fold(subName);
            return f.Contains("daihoivothuat") && !f.Contains("baocao") && !f.Contains("noichuyen");
        }

        public static bool IsTask20DhvtFinished(bool startedOnTask20, int taskId, int taskIndex)
            => startedOnTask20 && (taskId > 20 || (taskId == 20 && taskIndex > 1));

        public static bool IsFatalAuthDialog(string raw)
        {
            string f = ModConfig.Fold(raw);
            if (f.Contains("tamkhoa") || f.Contains("vuilongdoi") || f.Contains("vuilongcho"))
                return false;
            return f.Contains("saitaikhoan") || f.Contains("saimatkhau") || f.Contains("khongchinhxac")
                || f.Contains("khongtontai") || f.Contains("taikhoanbikhoa") || f.Contains("bikhoavinhvien")
                || f.Contains("chuakichhoat");
        }
    }
}
