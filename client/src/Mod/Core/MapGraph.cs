using System;
using System.Collections.Generic;

namespace Mod.Core
{
    public enum EdgeKind
    {
        Portal = 0,
        NpcMenu = 1,
        Capsule = 2,
        DropCoord = 3
    }

    public enum PortalSide
    {
        Auto = 0,
        Left = 1,
        Right = 2,
        Center = 3
    }

    public readonly struct RouteEdge
    {
        public readonly int FromMap;
        public readonly int ToMap;
        public readonly EdgeKind Kind;
        public readonly int Cost;
        public readonly PortalSide Side;
        public readonly int NpcId;
        public readonly string[] MenuHints;
        public readonly int FallbackMenuIndex;
        public readonly int[] FallbackMenuSteps;
        public readonly int TargetX;
        public readonly int TargetY;
        public readonly int RequiredPlanet; // -1 = mọi hành tinh, 0=TĐ, 1=NM, 2=XD
        public readonly int MinTaskId;      // 0 = không khóa nhiệm vụ

        public RouteEdge(int fromMap, int toMap, EdgeKind kind, int cost = 10,
            PortalSide side = PortalSide.Auto, int npcId = -1, string[] menuHints = null,
            int fallbackMenuIndex = -1, int targetX = -1, int targetY = -1, int requiredPlanet = -1,
            int[] fallbackMenuSteps = null, int minTaskId = 0)
        {
            FromMap = fromMap;
            ToMap = toMap;
            Kind = kind;
            Cost = cost < 1 ? 1 : cost;
            Side = side;
            NpcId = npcId;
            MenuHints = menuHints;
            FallbackMenuIndex = fallbackMenuIndex;
            FallbackMenuSteps = fallbackMenuSteps;
            TargetX = targetX;
            TargetY = targetY;
            RequiredPlanet = requiredPlanet;
            MinTaskId = minTaskId;
        }

        public int GetFallbackMenuIndex(int menuStep)
        {
            if (FallbackMenuSteps != null && FallbackMenuSteps.Length > 0)
            {
                int idx = System.Math.Clamp(menuStep, 0, FallbackMenuSteps.Length - 1);
                return FallbackMenuSteps[idx];
            }
            return FallbackMenuIndex;
        }
    }

    /// <summary>
    /// Đồ thị bản đồ NRO v250 đầy đủ, đối chiếu trực tiếp từ liên kết map thực tế.
    /// Chạy Dijkstra có trọng số + lọc hành tinh + phạt cạnh kẹt 30s tự tìm đường vòng.
    /// </summary>
    public sealed class MapGraph
    {
        private const int MaxPathNodes = 128;
        private readonly Dictionary<int, List<RouteEdge>> adj = new Dictionary<int, List<RouteEdge>>();
        private readonly Dictionary<long, long> penaltyUntil = new Dictionary<long, long>();
        private readonly object graphLock = new object();

        public MapGraph(bool loadDefaultNroMaps = true)
        {
            if (loadDefaultNroMaps)
                SeedVerifiedNroMaps();
        }

        public void RegisterEdge(RouteEdge edge)
        {
            lock (graphLock)
            {
                if (!adj.TryGetValue(edge.FromMap, out var list))
                {
                    list = new List<RouteEdge>(4);
                    adj[edge.FromMap] = list;
                }
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].ToMap == edge.ToMap && list[i].Kind == edge.Kind && list[i].RequiredPlanet == edge.RequiredPlanet)
                    {
                        list[i] = edge;
                        return;
                    }
                }
                list.Add(edge);
            }
        }

        public void RegisterBidirectionalPortal(int mapA, int mapB, int cost = 10)
        {
            RegisterEdge(new RouteEdge(mapA, mapB, EdgeKind.Portal, cost, PortalSide.Right));
            RegisterEdge(new RouteEdge(mapB, mapA, EdgeKind.Portal, cost, PortalSide.Left));
        }

        public void RegisterChain(int[] maps, int cost = 10)
        {
            if (maps == null || maps.Length < 2) return;
            for (int i = 0; i < maps.Length - 1; i++)
                RegisterBidirectionalPortal(maps[i], maps[i + 1], cost);
        }

        public void PenalizeEdge(int fromMap, int toMap, long nowMs, int durationMs = 30000)
        {
            long key = EdgeKey(fromMap, toMap);
            lock (graphLock)
                penaltyUntil[key] = nowMs + System.Math.Max(1000, durationMs);
        }

        public void ClearPenalties()
        {
            lock (graphLock) penaltyUntil.Clear();
        }

        public List<RouteEdge> FindPath(int startMap, int goalMap, long nowMs, bool allowCapsule = false, int planet = -1, int taskId = -1)
        {
            if (startMap == goalMap) return new List<RouteEdge>(0);

            lock (graphLock)
            {
                var dist = new Dictionary<int, int>(96) { [startMap] = 0 };
                var prev = new Dictionary<int, RouteEdge>(96);
                var visited = new HashSet<int>();
                var frontier = new List<int>(96) { startMap };

                while (frontier.Count > 0)
                {
                    int bestIdx = 0;
                    int bestDist = dist[frontier[0]];
                    for (int i = 1; i < frontier.Count; i++)
                    {
                        int d = dist[frontier[i]];
                        if (d < bestDist) { bestDist = d; bestIdx = i; }
                    }

                    int u = frontier[bestIdx];
                    frontier.RemoveAt(bestIdx);
                    if (!visited.Add(u)) continue;
                    if (u == goalMap) break;

                    if (!adj.TryGetValue(u, out var edges)) continue;
                    for (int i = 0; i < edges.Count; i++)
                    {
                        RouteEdge e = edges[i];
                        if (e.Kind == EdgeKind.Capsule && !allowCapsule) continue;
                        if (e.RequiredPlanet >= 0 && planet >= 0 && e.RequiredPlanet != planet) continue;
                        if (e.MinTaskId > 0 && taskId > 0 && taskId < e.MinTaskId) continue;

                        int stepCost = e.Cost;
                        if (penaltyUntil.TryGetValue(EdgeKey(e.FromMap, e.ToMap), out long until) && until > nowMs)
                            stepCost += 500;

                        int nd = bestDist + stepCost;
                        if (!dist.TryGetValue(e.ToMap, out int cur) || nd < cur)
                        {
                            dist[e.ToMap] = nd;
                            prev[e.ToMap] = e;
                            if (!visited.Contains(e.ToMap)) frontier.Add(e.ToMap);
                        }
                    }
                }

                if (!prev.ContainsKey(goalMap)) return null;

                var path = new List<RouteEdge>(24);
                int curNode = goalMap;
                int guard = 0;
                while (curNode != startMap && guard++ < MaxPathNodes)
                {
                    if (!prev.TryGetValue(curNode, out RouteEdge edge)) return null;
                    path.Add(edge);
                    curNode = edge.FromMap;
                }
                if (curNode != startMap) return null;
                path.Reverse();
                return path;
            }
        }

        private static long EdgeKey(int from, int to) => ((long)from << 32) | (uint)to;

        private void SeedVerifiedNroMaps()
        {
            // 1. Trái Đất (42-0-1-2-3-4-5-6, nhà 21-0, cliff tân thủ 39->21 1 chiều, nhánh 3-27-28-29-30, 5-29, 2-24, 1-47-111)
            RegisterChain(new[] { 42, 0, 1, 2, 3, 4, 5, 6 });
            RegisterEdge(new RouteEdge(0, 21, EdgeKind.Portal, 8, PortalSide.Left, requiredPlanet: 0));
            RegisterEdge(new RouteEdge(21, 0, EdgeKind.Portal, 8, PortalSide.Right));
            RegisterEdge(new RouteEdge(39, 21, EdgeKind.Portal, 8, PortalSide.Right));
            RegisterChain(new[] { 3, 27, 28, 29, 30 });
            RegisterBidirectionalPortal(5, 29, 10);
            RegisterBidirectionalPortal(2, 24, 10);
            RegisterBidirectionalPortal(1, 47, 12);
            RegisterBidirectionalPortal(47, 111, 12);

            // 1b. Tháp Karin (46) -> Thần Điện (45) -> Hành tinh Kaio (48) -> Thánh địa Kaio (50) -> Hành tinh Bill (154) -> Ngục tù (155, 166) + Con đường rắn độc (141..143)
            RegisterEdge(new RouteEdge(47, 46, EdgeKind.Portal, 12, PortalSide.Center));
            RegisterEdge(new RouteEdge(46, 45, EdgeKind.Portal, 12, PortalSide.Center));
            RegisterEdge(new RouteEdge(46, 47, EdgeKind.DropCoord, 12, targetX: 100, targetY: 576));
            RegisterEdge(new RouteEdge(45, 46, EdgeKind.DropCoord, 12, targetX: 100, targetY: 576));
            RegisterEdge(new RouteEdge(45, 48, EdgeKind.NpcMenu, 18, npcId: 19,
                menuHints: new[] { "denkaio", "gotokaio" }, fallbackMenuIndex: 3));
            RegisterEdge(new RouteEdge(48, 45, EdgeKind.NpcMenu, 18, npcId: 20,
                menuHints: new[] { "vethandien", "palace", "dichuyen", "move" },
                fallbackMenuIndex: 3, fallbackMenuSteps: new[] { 3, 0 }));
            RegisterEdge(new RouteEdge(48, 50, EdgeKind.NpcMenu, 18, npcId: 20,
                menuHints: new[] { "thanhdiakaio", "kaiorealm", "dichuyen", "move" },
                fallbackMenuIndex: 3, fallbackMenuSteps: new[] { 3, 1 }));
            RegisterEdge(new RouteEdge(48, 141, EdgeKind.NpcMenu, 22, npcId: 20,
                menuHints: new[] { "conduongrandoc", "snakeway", "dichuyen", "move", "vaoconduong", "ok", "dongy" },
                fallbackMenuIndex: -1, fallbackMenuSteps: new[] { 3, 2, -1 }));
            RegisterChain(new[] { 141, 142, 143 });
            RegisterEdge(new RouteEdge(50, 48, EdgeKind.NpcMenu, 18, npcId: 44,
                menuHints: new[] { "denkaio", "gotokaio" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(50, 154, EdgeKind.NpcMenu, 20, npcId: 44,
                menuHints: new[] { "denhanhtinhbill", "hanhtinhbill", "beerus" }, fallbackMenuIndex: 1));
            RegisterEdge(new RouteEdge(154, 50, EdgeKind.NpcMenu, 20, npcId: 55,
                menuHints: new[] { "vethanhdiakaio", "thanhdiakaio", "sacredworld" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(154, 155, EdgeKind.NpcMenu, 20, npcId: 44,
                menuHints: new[] { "denhanhtinhnguctu", "hanhtinhnguctu", "nguctu", "prison" }, fallbackMenuIndex: 1));
            RegisterEdge(new RouteEdge(155, 154, EdgeKind.NpcMenu, 20, npcId: 44,
                menuHints: new[] { "denhanhtinhbill", "hanhtinhbill", "beerus" }, fallbackMenuIndex: 0));
            RegisterChain(new[] { 155, 166 });

            // 2. Namek (43-7-8-9-11-12-13-10 — map 10 nằm sau Đảo Guru 13; cliff tân thủ 40->22 1 chiều)
            RegisterChain(new[] { 43, 7, 8, 9, 11, 12, 13, 10 });
            RegisterEdge(new RouteEdge(7, 22, EdgeKind.Portal, 8, PortalSide.Left, requiredPlanet: 1));
            RegisterEdge(new RouteEdge(22, 7, EdgeKind.Portal, 8, PortalSide.Right));
            RegisterEdge(new RouteEdge(40, 22, EdgeKind.Portal, 8, PortalSide.Right));
            RegisterChain(new[] { 11, 31, 32, 33, 34 });
            RegisterBidirectionalPortal(13, 33, 10);
            RegisterBidirectionalPortal(9, 25, 10);

            // 3. Xayda (52-44-14-15-16-17-18-20-19 và nhánh 17-35-36-37-38; cliff 41->23 1 chiều) + Đại Hội Võ Thuật (52, 113, 127, 129, 181)
            RegisterChain(new[] { 52, 44, 14, 15, 16, 17, 18, 20, 19 });
            RegisterEdge(new RouteEdge(14, 23, EdgeKind.Portal, 8, PortalSide.Left, requiredPlanet: 2));
            RegisterEdge(new RouteEdge(23, 14, EdgeKind.Portal, 8, PortalSide.Right));
            RegisterEdge(new RouteEdge(41, 23, EdgeKind.Portal, 8, PortalSide.Right));
            RegisterChain(new[] { 17, 35, 36, 37, 38 });
            RegisterBidirectionalPortal(20, 37, 10);
            RegisterBidirectionalPortal(16, 26, 10);
            RegisterEdge(new RouteEdge(52, 113, EdgeKind.NpcMenu, 20, npcId: 23,
                menuHints: new[] { "giaisieuhang", "superrank" }, fallbackMenuIndex: 2));
            RegisterEdge(new RouteEdge(113, 52, EdgeKind.NpcMenu, 20, npcId: 22,
                menuHints: new[] { "vedaihoivothuat", "martialart", "ve" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(52, 129, EdgeKind.NpcMenu, 20, npcId: 23,
                menuHints: new[] { "daihoivothuatlanthu23", "lanthu23", "23rd" }, fallbackMenuIndex: 3));
            RegisterEdge(new RouteEdge(129, 52, EdgeKind.NpcMenu, 20, npcId: 23,
                menuHints: new[] { "vedaihoivothuat", "martialart" }, fallbackMenuIndex: 3));
            RegisterEdge(new RouteEdge(52, 127, EdgeKind.NpcMenu, 25, npcId: 44,
                menuHints: new[] { "ngocrong", "saoden" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(127, 52, EdgeKind.NpcMenu, 25, npcId: 44,
                menuHints: new[] { "ve", "xayda" }, fallbackMenuIndex: 2));
            RegisterEdge(new RouteEdge(52, 181, EdgeKind.NpcMenu, 25, npcId: 44,
                menuHints: new[] { "binhhutnangluong", "ok" }, fallbackMenuIndex: 0, fallbackMenuSteps: new[] { 0, 0 }));
            RegisterEdge(new RouteEdge(181, 52, EdgeKind.NpcMenu, 25, npcId: 44,
                menuHints: new[] { "ve", "daihoi" }, fallbackMenuIndex: 0));

            // 4. Liên hành tinh, Siêu Thị (84, 104), Potaufeu (139, 140) & Thành phố Santa (126)
            //    Tàu vũ trụ có cost=35 để Capsule (cost=15) luôn được ưu tiên nhảy tắt qua hành tinh khác.
            RegisterEdge(new RouteEdge(24, 25, EdgeKind.NpcMenu, 35, npcId: 10, menuHints: new[] { "namek", "namec" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(24, 26, EdgeKind.NpcMenu, 35, npcId: 10, menuHints: new[] { "xayda" }, fallbackMenuIndex: 1));
            RegisterEdge(new RouteEdge(24, 84, EdgeKind.NpcMenu, 35, npcId: 10, menuHints: new[] { "sieuthi" }, fallbackMenuIndex: 2));
            RegisterEdge(new RouteEdge(25, 24, EdgeKind.NpcMenu, 35, npcId: 11, menuHints: new[] { "traidat" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(25, 26, EdgeKind.NpcMenu, 35, npcId: 11, menuHints: new[] { "xayda" }, fallbackMenuIndex: 1));
            RegisterEdge(new RouteEdge(25, 84, EdgeKind.NpcMenu, 35, npcId: 11, menuHints: new[] { "sieuthi" }, fallbackMenuIndex: 2));
            RegisterEdge(new RouteEdge(26, 24, EdgeKind.NpcMenu, 35, npcId: 12, menuHints: new[] { "traidat" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(26, 25, EdgeKind.NpcMenu, 35, npcId: 12, menuHints: new[] { "namek", "namec" }, fallbackMenuIndex: 1));
            RegisterEdge(new RouteEdge(26, 84, EdgeKind.NpcMenu, 35, npcId: 12, menuHints: new[] { "sieuthi" }, fallbackMenuIndex: 2));
            // Rời Siêu Thị (84) về đúng trạm tàu hành tinh gốc (24 + planet) + Sân sau Siêu thị (104)
            RegisterEdge(new RouteEdge(84, 24, EdgeKind.NpcMenu, 35, npcId: 10, menuHints: new[] { "traidat", "ve" }, fallbackMenuIndex: 0, requiredPlanet: 0));
            RegisterEdge(new RouteEdge(84, 25, EdgeKind.NpcMenu, 35, npcId: 10, menuHints: new[] { "namek", "namec", "ve" }, fallbackMenuIndex: 0, requiredPlanet: 1));
            RegisterEdge(new RouteEdge(84, 26, EdgeKind.NpcMenu, 35, npcId: 10, menuHints: new[] { "xayda", "ve" }, fallbackMenuIndex: 0, requiredPlanet: 2));
            RegisterBidirectionalPortal(84, 104, 10);
            // Hành tinh Potaufeu (139, 140) qua NPC 63 tại Trạm tàu Trái Đất (24)
            RegisterEdge(new RouteEdge(24, 139, EdgeKind.NpcMenu, 35, npcId: 63, menuHints: new[] { "potaufeu", "hanhtinh" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(139, 24, EdgeKind.NpcMenu, 35, npcId: 63, menuHints: new[] { "traidat", "earth" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(139, 25, EdgeKind.NpcMenu, 35, npcId: 63, menuHints: new[] { "namek", "namec" }, fallbackMenuIndex: 1));
            RegisterEdge(new RouteEdge(139, 26, EdgeKind.NpcMenu, 35, npcId: 63, menuHints: new[] { "xayda", "saiyan" }, fallbackMenuIndex: 2));
            RegisterChain(new[] { 139, 140 });
            // Thành phố Santa (126) qua NPC 53 tại Thành phố Vegeta (19)
            RegisterEdge(new RouteEdge(19, 126, EdgeKind.NpcMenu, 25, npcId: 53, menuHints: new[] { "santa", "thanhpho" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(126, 19, EdgeKind.NpcMenu, 25, npcId: 53, menuHints: new[] { "vegeta", "xayda", "ve" }, fallbackMenuIndex: 0));

            // 5. Nappa / Fide (68..83, 63..67) & Yardart (131..133)
            RegisterEdge(new RouteEdge(19, 68, EdgeKind.NpcMenu, 35, npcId: 12, menuHints: new[] { "nappa" }, fallbackMenuIndex: 1, minTaskId: 22));
            RegisterEdge(new RouteEdge(68, 19, EdgeKind.NpcMenu, 35, npcId: 12, menuHints: new[] { "vegeta", "xayda", "ve" }, fallbackMenuIndex: 0));
            RegisterChain(new[] { 68, 69, 70, 71, 72, 64, 65, 63, 66, 67, 73, 74, 75, 76, 77, 81, 82, 83, 79, 80 });
            RegisterEdge(new RouteEdge(80, 131, EdgeKind.NpcMenu, 25, npcId: 60, menuHints: new[] { "yardart", "hanh" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(131, 80, EdgeKind.NpcMenu, 25, npcId: 60, menuHints: new[] { "ve", "nappa" }, fallbackMenuIndex: 1));
            RegisterChain(new[] { 131, 132, 133 });

            // 6. Hành tinh Cold (105..110): vào nhanh 19->109 qua Cui (NPC 12, khóa task <= 30);
            //    105->80 cost 200 để đường sang Nappa (74..83) luôn đi qua 19->68 thay vì cắt qua Cold.
            RegisterEdge(new RouteEdge(19, 109, EdgeKind.NpcMenu, 35, npcId: 12, menuHints: new[] { "cold" }, fallbackMenuIndex: 0, minTaskId: 31));
            RegisterChain(new[] { 109, 108, 107, 110, 106 });
            RegisterBidirectionalPortal(109, 105, 10);
            RegisterBidirectionalPortal(109, 106, 10);
            RegisterBidirectionalPortal(106, 107, 10);
            RegisterBidirectionalPortal(108, 105, 10);
            RegisterEdge(new RouteEdge(80, 105, EdgeKind.Portal, 40, PortalSide.Right, minTaskId: 31));
            RegisterEdge(new RouteEdge(105, 80, EdgeKind.Portal, 200, PortalSide.Left));

            // 7. Tương Lai (92..103) qua Calick (NPC 38 tại 27/28/29, bay tàu 60s -> cost 120 để không bao giờ nhảy Capsule thoát Tương Lai rồi bay ngược vào)
            RegisterEdge(new RouteEdge(27, 102, EdgeKind.NpcMenu, 120, npcId: 38, menuHints: new[] { "tuonglai" }, fallbackMenuIndex: 1, minTaskId: 25));
            RegisterEdge(new RouteEdge(28, 102, EdgeKind.NpcMenu, 120, npcId: 38, menuHints: new[] { "tuonglai" }, fallbackMenuIndex: 1, minTaskId: 25));
            RegisterEdge(new RouteEdge(29, 102, EdgeKind.NpcMenu, 120, npcId: 38, menuHints: new[] { "tuonglai" }, fallbackMenuIndex: 1, minTaskId: 25));
            RegisterEdge(new RouteEdge(102, 27, EdgeKind.NpcMenu, 25, npcId: 38, menuHints: new[] { "quakhu", "bamboo", "traidat" }, fallbackMenuIndex: 1));
            RegisterChain(new[] { 102, 92, 93, 94, 96, 97, 98, 99, 100, 103 });

            // 8. Doanh Trại (53..62), Khí Gas (147..152), Bang hội (153, 156..159, 165), Thực Vật (160..163), Ngũ Hành Sơn (122..124), NRD (85..91), Noel (173..175)
            RegisterEdge(new RouteEdge(27, 53, EdgeKind.NpcMenu, 25, npcId: 25, menuHints: new[] { "doanhtrai", "vao" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(53, 27, EdgeKind.Portal, 10, PortalSide.Left));
            RegisterChain(new[] { 53, 58, 59, 60, 61, 62, 55, 56, 54, 57 });

            RegisterEdge(new RouteEdge(0, 149, EdgeKind.NpcMenu, 25, npcId: 67,
                menuHints: new[] { "khigas", "ok", "dongy", "yes" }, fallbackMenuIndex: -1, fallbackMenuSteps: new[] { 3, -1 }));
            RegisterChain(new[] { 149, 147, 152, 151, 148 });

            RegisterEdge(new RouteEdge(5, 153, EdgeKind.NpcMenu, 25, npcId: 13,
                menuHints: new[] { "vekhuvucbang", "khuvucbang", "clan", "noichuyen", "talk" },
                fallbackMenuIndex: 0, fallbackMenuSteps: new[] { 1, 0 }));
            RegisterEdge(new RouteEdge(153, 5, EdgeKind.NpcMenu, 25, npcId: 10,
                menuHints: new[] { "daokame", "kameisland" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(153, 165, EdgeKind.NpcMenu, 25, npcId: 47,
                menuHints: new[] { "mienphi", "khieuchienboss", "challengeboss" },
                fallbackMenuIndex: 0, fallbackMenuSteps: new[] { 0, 0 }));
            RegisterEdge(new RouteEdge(153, 156, EdgeKind.NpcMenu, 25, npcId: 47,
                menuHints: new[] { "thanhdia", "ngocbang", "vaobang", "ok" }, fallbackMenuIndex: -1));
            RegisterChain(new[] { 156, 157, 158, 159 });
            RegisterChain(new[] { 160, 161, 162, 163 });

            // Ngũ Hành Sơn (122..124) qua Đường Tăng (NPC 49 tại Làng Aru 0)
            RegisterEdge(new RouteEdge(0, 122, EdgeKind.NpcMenu, 25, npcId: 49,
                menuHints: new[] { "nguhanhson", "ok", "dongy" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(122, 0, EdgeKind.NpcMenu, 25, npcId: 49,
                menuHints: new[] { "langaru", "ve", "traidat" }, fallbackMenuIndex: 0));
            RegisterChain(new[] { 122, 123, 124 });

            // Ngọc Rồng Sao Đen (85..91) thoát về nhà theo hành tinh
            int[] nrdNpcs = { 36, 30, 31, 32, 33, 34, 35 };
            for (int i = 0; i < nrdNpcs.Length; i++)
            {
                int m = 85 + i;
                for (int p = 0; p < 3; p++)
                    RegisterEdge(new RouteEdge(m, 21 + p, EdgeKind.NpcMenu, 20, npcId: nrdNpcs[i],
                        menuHints: new[] { "venha", "home", "house" }, fallbackMenuIndex: 0, requiredPlanet: p));
            }

            // Vùng đất băng giá Noel (173..175) qua NPC 81
            RegisterEdge(new RouteEdge(0, 173, EdgeKind.NpcMenu, 25, npcId: 81, menuHints: new[] { "vungdatbanggia", "noel" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(7, 173, EdgeKind.NpcMenu, 25, npcId: 81, menuHints: new[] { "vungdatbanggia", "noel" }, fallbackMenuIndex: 0));
            RegisterEdge(new RouteEdge(17, 173, EdgeKind.NpcMenu, 25, npcId: 81, menuHints: new[] { "vungdatbanggia", "noel" }, fallbackMenuIndex: 0));
            RegisterChain(new[] { 173, 174, 175 });
        }
    }
}
