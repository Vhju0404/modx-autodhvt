using System;
using System.Collections.Generic;
using ModKit;

namespace Mod.Core
{
    public enum CapsuleStepResult
    {
        None = 0,
        Waiting = 1,
        Jumped = 2
    }

    /// <summary>
    /// Bộ rút gọn tuyến bằng Capsule (ID 194 Đặc Biệt / 193 Thường, gói -91).
    /// Tách thuần logic chọn điểm đáp để unit-test độc lập, không chạm file game gốc.
    /// </summary>
    public sealed class MapCapsule
    {
        public const int SpecialCapsuleId = 194;
        public const int NormalCapsuleId = 193;
        public const int CapsuleJumpCost = 15;
        private const long ReplyTimeoutMs = 2000L;
        private const long SuccessCooldownMs = 14000L;
        private const long RetryCooldownMs = 6000L;

        private bool waitingReply;
        private long requestedAtMs;
        private long cooldownUntilMs;
        private int triedFromMap = -1;
        private int triedGoalMap = -1;

        public bool IsWaiting => waitingReply;

        public void Reset()
        {
            waitingReply = false;
            requestedAtMs = 0;
            triedFromMap = -1;
            triedGoalMap = -1;
        }

        public void OnMapChanged()
        {
            waitingReply = false;
            requestedAtMs = 0;
            triedFromMap = -1;
        }

        /// <summary>
        /// Thử dùng Capsule nếu tuyến đi bộ không tồn tại, dài >= 3 map, hoặc phải đi tàu vũ trụ (cost >= 30).
        /// Trả về Waiting khi đang đợi danh sách -91, Jumped khi vừa gửi requestMapSelect, None khi đi bộ bình thường.
        /// </summary>
        public CapsuleStepResult TryStep(int curMapId, int goalMapId, int walkSteps, MapGraph graph, long nowMs, out int pickedMapId, int taskId = -1, int walkCost = -1)
        {
            pickedMapId = -1;
            if (curMapId == goalMapId || curMapId < 0 || goalMapId < 0)
                return CapsuleStepResult.None;
            if (TileMap.isTrainingMap())
                return CapsuleStepResult.None;

            Panel panel = GameCanvas.panel;
            if (waitingReply)
            {
                if (panel != null && panel.type == 14 && panel.mapNames != null && panel.mapNames.Length > 0)
                {
                    int gender = GameOps.Me != null ? System.Math.Clamp(GameOps.Me.cgender, 0, 2) : 0;
                    int bestIdx = SelectBestCapsuleIndex(
                        panel.mapNames, panel.planetNames, TileMap.mapNames,
                        gender, curMapId, goalMapId, walkSteps, graph, nowMs, out pickedMapId, taskId, walkCost);
                    HideCapsulePanel(panel);
                    waitingReply = false;
                    requestedAtMs = 0;
                    if (bestIdx >= 0)
                    {
                        cooldownUntilMs = nowMs + SuccessCooldownMs;
                        Service.gI().requestMapSelect(bestIdx);
                        ModIpc.Log($"CAPSULE_JUMP {curMapId}->{pickedMapId} (goal={goalMapId}, idx={bestIdx})");
                        return CapsuleStepResult.Jumped;
                    }
                    triedFromMap = curMapId;
                    triedGoalMap = goalMapId;
                    cooldownUntilMs = nowMs + RetryCooldownMs;
                    return CapsuleStepResult.None;
                }
                if (nowMs - requestedAtMs >= ReplyTimeoutMs)
                {
                    waitingReply = false;
                    requestedAtMs = 0;
                    // Timeout thường do Capsule đang hồi trên server -> không khóa chết map hiện tại, chỉ giãn cooldown.
                    cooldownUntilMs = nowMs + RetryCooldownMs;
                    return CapsuleStepResult.None;
                }
                return CapsuleStepResult.Waiting;
            }

            bool expensiveWalk = walkCost >= 30;
            if (walkSteps > 0 && walkSteps < 3 && !expensiveWalk)
                return CapsuleStepResult.None;
            if (curMapId == triedFromMap && goalMapId == triedGoalMap)
                return CapsuleStepResult.None;
            if (nowMs < cooldownUntilMs)
                return CapsuleStepResult.None;

            int bagIdx = GameOps.FindCapsuleBagIndex();
            if (bagIdx < 0)
                return CapsuleStepResult.None;
            if (!ActionGate.TryPass(ActionChannel.Item, nowMs))
                return CapsuleStepResult.Waiting;

            waitingReply = true;
            requestedAtMs = nowMs;
            Service.gI().useItem(0, 1, (sbyte)bagIdx, -1);
            return CapsuleStepResult.Waiting;
        }

        private static void HideCapsulePanel(Panel panel)
        {
            if (panel == null) return;
            panel.isShow = false;
            panel.isClose = false;
            panel.cp = null;
            panel.mapNames = null;
            panel.planetNames = null;
            panel.type = 0;
        }

        /// <summary>
        /// Chuyển 1 dòng trong danh sách Capsule (-91) sang mapId chuẩn TeaMobi.
        /// Xử lý "Về nhà", bỏ qua "Về chỗ cũ" không rõ đích, phân biệt trùng tên theo planetName.
        /// </summary>
        public static int ResolveCapsuleMapId(string mapEntry, string planetEntry, string[] tileMapNames, int gender)
        {
            string fe = ModConfig.Fold(mapEntry);
            if (fe.Length == 0) return -1;
            if (fe.Contains("chocu", StringComparison.Ordinal)) return -1;

            int g = System.Math.Clamp(gender, 0, 2);
            if (fe == "venha" || fe.StartsWith("venha", StringComparison.Ordinal))
                return 21 + g;

            string fp = ModConfig.Fold(planetEntry);
            if (fe == "tramtauvutru")
            {
                if (fp.Contains("namec", StringComparison.Ordinal) || fp.Contains("namek", StringComparison.Ordinal)) return 25;
                if (fp.Contains("xayda", StringComparison.Ordinal) || fp.Contains("saiyan", StringComparison.Ordinal)) return 26;
                if (fp.Contains("traidat", StringComparison.Ordinal) || fp.Contains("earth", StringComparison.Ordinal)) return 24;
                return 24 + g;
            }

            if (tileMapNames == null || tileMapNames.Length == 0) return -1;

            int bestMap = -1;
            int bestScore = int.MinValue;
            for (int i = 0; i < tileMapNames.Length; i++)
            {
                string fm = ModConfig.Fold(tileMapNames[i]);
                if (fm.Length < 2) continue;

                int baseScore;
                if (fm == fe) baseScore = 1000;
                else if (fe.StartsWith(fm, StringComparison.Ordinal) && fm.Length >= 4) baseScore = 500 + fm.Length;
                else continue;

                int score = baseScore + ScorePlanetRegion(i, fp);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestMap = i;
                }
            }
            return bestMap;
        }

        private static int ScorePlanetRegion(int mapId, string foldedPlanet)
        {
            if (string.IsNullOrEmpty(foldedPlanet)) return 0;
            bool isTd = (mapId >= 0 && mapId <= 6) || mapId == 21 || mapId == 24 || (mapId >= 27 && mapId <= 30)
                || mapId == 39 || mapId == 42 || (mapId >= 45 && mapId <= 48) || mapId == 50 || mapId == 111
                || (mapId >= 122 && mapId <= 124);
            bool isNm = (mapId >= 7 && mapId <= 13) || mapId == 22 || mapId == 25 || (mapId >= 31 && mapId <= 34)
                || mapId == 40 || mapId == 43;
            bool isXd = (mapId >= 14 && mapId <= 20) || mapId == 23 || mapId == 26 || (mapId >= 35 && mapId <= 38)
                || mapId == 41 || mapId == 44 || mapId == 52 || mapId == 113 || mapId == 126 || mapId == 127 || mapId == 129 || mapId == 181;
            bool isNappa = (mapId >= 63 && mapId <= 83) || (mapId >= 131 && mapId <= 133);
            bool isFuture = mapId >= 92 && mapId <= 103;
            bool isCold = mapId >= 105 && mapId <= 110;
            bool isMall = mapId == 84 || mapId == 104;
            bool isPotau = mapId == 139 || mapId == 140;
            bool isBill = mapId == 154 || mapId == 155 || mapId == 166;
            bool isClan = mapId == 153 || (mapId >= 156 && mapId <= 159) || mapId == 165;

            if ((foldedPlanet.Contains("traidat", StringComparison.Ordinal) || foldedPlanet.Contains("earth", StringComparison.Ordinal)) && isTd) return 100;
            if ((foldedPlanet.Contains("namec", StringComparison.Ordinal) || foldedPlanet.Contains("namek", StringComparison.Ordinal)) && isNm) return 100;
            if ((foldedPlanet.Contains("xayda", StringComparison.Ordinal) || foldedPlanet.Contains("saiyan", StringComparison.Ordinal)) && isXd) return 100;
            if ((foldedPlanet.Contains("nappa", StringComparison.Ordinal) || foldedPlanet.Contains("fide", StringComparison.Ordinal) || foldedPlanet.Contains("yardart", StringComparison.Ordinal)) && isNappa) return 100;
            if (foldedPlanet.Contains("tuonglai", StringComparison.Ordinal) && isFuture) return 100;
            if (foldedPlanet.Contains("cold", StringComparison.Ordinal) && isCold) return 100;
            if (foldedPlanet.Contains("sieuthi", StringComparison.Ordinal) && isMall) return 100;
            if (foldedPlanet.Contains("potaufeu", StringComparison.Ordinal) && isPotau) return 100;
            if ((foldedPlanet.Contains("bill", StringComparison.Ordinal) || foldedPlanet.Contains("nguctu", StringComparison.Ordinal) || foldedPlanet.Contains("beerus", StringComparison.Ordinal)) && isBill) return 100;
            if ((foldedPlanet.Contains("bang", StringComparison.Ordinal) || foldedPlanet.Contains("clan", StringComparison.Ordinal)) && isClan) return 100;
            return 0;
        }

        public static int ComputeRouteCost(List<RouteEdge> route, int startIndex = 0)
        {
            if (route == null || startIndex >= route.Count) return 0;
            int total = 0;
            for (int i = System.Math.Max(0, startIndex); i < route.Count; i++)
                total += route[i].Cost;
            return total;
        }

        /// <summary>
        /// Chọn chỉ mục trong danh sách Capsule cho tổng chi phí (CapsuleJumpCost + Dijkstra từ điểm đáp)
        /// nhỏ nhất và thật sự nhanh hơn tuyến đi bộ hiện tại (kể cả khi rút gọn được chuyến tàu vũ trụ).
        /// </summary>
        public static int SelectBestCapsuleIndex(
            string[] mapEntries, string[] planetEntries, string[] tileMapNames,
            int gender, int curMapId, int goalMapId, int walkSteps, MapGraph graph, long nowMs, out int bestLandMap, int taskId = -1, int walkCost = -1)
        {
            bestLandMap = -1;
            if (mapEntries == null || mapEntries.Length == 0 || graph == null) return -1;

            int baselineCost = walkCost > 0 ? walkCost : (walkSteps > 0 ? walkSteps * 10 : int.MaxValue);
            int bestIdx = -1;
            int bestCost = baselineCost;
            int g = System.Math.Clamp(gender, 0, 2);

            bool curInFuture = curMapId >= 92 && curMapId <= 103;
            bool goalInCold = goalMapId >= 105 && goalMapId <= 110;
            bool goalInFuture = goalMapId >= 92 && goalMapId <= 103;
            bool goalInNrd = goalMapId >= 85 && goalMapId <= 91;
            bool goalInClan = goalMapId == 153 || (goalMapId >= 156 && goalMapId <= 159) || goalMapId == 165;
            bool goalInNhs = goalMapId >= 122 && goalMapId <= 124;
            for (int i = 0; i < mapEntries.Length; i++)
            {
                string planet = (planetEntries != null && i < planetEntries.Length) ? planetEntries[i] : "";
                int land = ResolveCapsuleMapId(mapEntries[i], planet, tileMapNames, g);
                if (land < 0 || land == curMapId) continue;
                if (curInFuture && goalInFuture && !(land >= 92 && land <= 103)) continue;
                if (!goalInCold && land >= 105 && land <= 110) continue;
                if (!goalInFuture && land >= 92 && land <= 103) continue;
                if (!goalInNrd && land >= 85 && land <= 91) continue;
                if (!goalInClan && (land == 153 || (land >= 156 && land <= 159) || land == 165)) continue;
                if (!goalInNhs && land >= 122 && land <= 124) continue;

                int totalCost;
                if (land == goalMapId)
                {
                    totalCost = CapsuleJumpCost;
                }
                else
                {
                    List<RouteEdge> tail = graph.FindPath(land, goalMapId, nowMs, allowCapsule: false, planet: g, taskId: taskId);
                    if (tail == null || tail.Count == 0) continue;
                    bool hasTrapEdge = false;
                    int tailCost = 0;
                    for (int k = 0; k < tail.Count; k++)
                    {
                        if (tail[k].Cost >= 200) { hasTrapEdge = true; break; }
                        tailCost += tail[k].Cost;
                    }
                    if (hasTrapEdge) continue;
                    totalCost = CapsuleJumpCost + tailCost;
                }

                if (totalCost < bestCost)
                {
                    bestCost = totalCost;
                    bestIdx = i;
                    bestLandMap = land;
                    if (totalCost <= CapsuleJumpCost) break;
                }
            }
            return bestIdx;
        }
    }
}
