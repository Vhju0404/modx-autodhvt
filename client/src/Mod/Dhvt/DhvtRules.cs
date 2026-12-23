using System;
using System.Collections.Generic;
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

        public static int[] NormalizeTournamentTypes(IList<int> input, int fallbackType)
        {
            bool[] seen = new bool[5];
            var list = new List<int>(5);
            if (input != null)
            {
                for (int i = 0; i < input.Count; i++)
                {
                    int v = input[i];
                    if (v >= 0 && v <= 4 && !seen[v])
                    {
                        seen[v] = true;
                        list.Add(v);
                    }
                }
            }
            if (list.Count == 0)
                list.Add(System.Math.Clamp(fallbackType, 0, 4));
            list.Sort();
            return list.ToArray();
        }

        public static bool IsPreWakeForSelected(int[] types, DateTime dt, int wakeBeforeMin, bool[] skipTodayTypes)
        {
            int wb = System.Math.Clamp(wakeBeforeMin, 0, 15);
            if (wb <= 0 || dt.Minute < 60 - wb) return false;
            int nextH = (dt.Hour + 1) % 24;
            int t = ActiveTournamentForHour(types, nextH);
            if (t < 0) return false;
            if (nextH > dt.Hour && skipTodayTypes != null && skipTodayTypes.Length > t && skipTodayTypes[t])
                return false;
            return true;
        }

        public static int ActiveTournamentForHour(int[] types, int hour)
        {
            if (types == null) return -1;
            for (int i = 0; i < types.Length; i++)
            {
                int t = System.Math.Clamp(types[i], 0, 4);
                if (IsSlotHour(t, hour)) return t;
            }
            return -1;
        }

        public static string NextSlotLabelForTypes(int[] types, DateTime dt, bool excludeCurrentHour, bool[] skipTodayTypes)
        {
            int[] ts = (types != null && types.Length > 0) ? types : new[] { 4 };
            int bestH = 99;
            int bestT = System.Math.Clamp(ts[0], 0, 4);
            for (int i = 0; i < ts.Length; i++)
            {
                int t = System.Math.Clamp(ts[i], 0, 4);
                if (skipTodayTypes != null && skipTodayTypes.Length > t && skipTodayTypes[t]) continue;
                int[] hrs = TournamentHours[t];
                for (int j = 0; j < hrs.Length; j++)
                {
                    int h = hrs[j];
                    bool valid = h > dt.Hour || (!excludeCurrentHour && h == dt.Hour && dt.Minute < RegEndMin);
                    if (valid && h < bestH)
                    {
                        bestH = h;
                        bestT = t;
                    }
                }
            }
            if (bestH < 99)
                return $"{TournamentName(bestT)} lúc {bestH:D2}:00";

            int tomH = 99;
            int tomT = System.Math.Clamp(ts[0], 0, 4);
            for (int i = 0; i < ts.Length; i++)
            {
                int t = System.Math.Clamp(ts[i], 0, 4);
                int[] hrs = TournamentHours[t];
                for (int j = 0; j < hrs.Length; j++)
                {
                    if (hrs[j] < tomH)
                    {
                        tomH = hrs[j];
                        tomT = t;
                    }
                }
            }
            return $"{TournamentName(tomT)} lúc {tomH:D2}:00 ngày mai";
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

        public static bool MenuShowsAlreadyRegistered(string[] options)
        {
            if (options == null) return false;
            for (int i = 0; i < options.Length; i++)
            {
                string f = ModConfig.Fold(options[i]);
                if (f.Contains("huydangky") || f.Contains("huydangki") || f.Contains("huyghidanh"))
                    return true;
            }
            return false;
        }

        public static int FindDhvtMenuIndex(string[] options, int type)
        {
            if (options == null || options.Length == 0) return -1;
            string key = TournamentMenuKeys[System.Math.Clamp(type, 0, 4)];
            for (int i = 0; i < options.Length; i++)
            {
                string f = ModConfig.Fold(options[i]);
                if (f.Contains("huydangky") || f.Contains("huydangki") || f.Contains("huyghidanh")) continue;
                if (f.Contains(key)) return i;
            }
            for (int i = 0; i < options.Length; i++)
            {
                string f = ModConfig.Fold(options[i]);
                if (f.Contains("huydangky") || f.Contains("huydangki") || f.Contains("huyghidanh")) continue;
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

        public static bool IsExcludedByEligibleNotice(string folded, int tType)
        {
            if (string.IsNullOrEmpty(folded)) return false;
            int idx = folded.IndexOf("chicothethamgia", StringComparison.Ordinal);
            if (idx < 0) return false;
            string rest = folded.Substring(idx + "chicothethamgia".Length);
            bool mentionsAny = rest.Contains("nhidong") || rest.Contains("sieucap")
                || rest.Contains("ngoaihang") || rest.Contains("sieuhang");
            if (!mentionsAny) return false;
            string key = TournamentMenuKeys[System.Math.Clamp(tType, 0, 4)];
            return !rest.Contains(key);
        }

        public static DhvtTextSignal ClassifyServerText(string raw, bool onRing, string myName, int tournamentType = -1)
        {
            string f = ModConfig.Fold(raw);
            if (f.Length == 0) return DhvtTextSignal.None;
            if (onRing && f.Contains("trandaubatdau")) return DhvtTextSignal.MatchStarted;
            if (onRing && f.Contains("doithukietsuc"))
                return IsExhaustedWinForMe(f, myName) ? DhvtTextSignal.RoundWin : DhvtTextSignal.None;
            if (f.Contains("vodichgiaiganday") || (f.Contains("davodich") && f.Contains("ganday"))
                || f.Contains("chucmungbandavodich") || f.Contains("bandavodichgiai"))
                return DhvtTextSignal.ChampionToday;
            if (!f.Contains("huydangky") && !f.Contains("huydangki")
                && (f.Contains("dangkythanhcong") || f.Contains("dangkithanhcong") || f.Contains("dadangky") || f.Contains("dadangki")))
                return DhvtTextSignal.RegisteredOk;
            if (!onRing)
            {
                if (tournamentType >= 0 && IsExcludedByEligibleNotice(f, tournamentType))
                    return DhvtTextSignal.RegisterFailed;
                if (f.Contains("khongdusucmanh") || f.Contains("vuotquasucmanh")
                    || f.Contains("sucmanhquacao") || f.Contains("quasucmanh")
                    || (f.Contains("vuotqua") && f.Contains("sucmanh"))
                    || f.Contains("khongthethamgia") || f.Contains("khongthedangky")
                    || f.Contains("khongthedangki") || f.Contains("khongtheghidanh")
                    || (f.Contains("khongdu") && (f.Contains("vang") || f.Contains("ngoc")))
                    || (f.Contains("thieu") && (f.Contains("vang") || f.Contains("ngoc")))
                    || (f.Contains("hethan") && (f.Contains("dangky") || f.Contains("dangki")))
                    || f.Contains("dahetgio") || f.Contains("hetgiodangky") || f.Contains("hetgiodangki")
                    || f.Contains("giaidaubihuy") || f.Contains("huygiaidau") || f.Contains("khongduthisinh")
                    || (f.Contains("baotri") && f.Contains("phut")))
                    return DhvtTextSignal.RegisterFailed;
            }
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
