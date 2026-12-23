using System;
using System.Collections.Generic;
using ModKit;

namespace Mod.Core
{
    /// <summary>
    /// Bộ điều hướng bản đồ clean-room dựa trên MapGraph (Dijkstra đầy đủ map NRO)
    /// + ControlLease (tầng Navigation) + vật lý cổng chống kẹt/chống kéo ngược + watchdog phạt cạnh 30s.
    /// </summary>
    public sealed class MapRouter : ModPluginBase
    {
        public static readonly MapRouter Instance = new MapRouter();
        private const string LeaseName = "core.nav";
        private const int StepTimeoutMs = 5500;
        private const int MaxReplans = 4;
        private const int MaxMoveStepPx = 180;
        private const long MapLoadSettleMs = 300L;
        private const long MissingNpcFastFailMs = 950L;

        public readonly MapGraph Graph = new MapGraph(loadDefaultNroMaps: true);
        private readonly MapCapsule capsule = new MapCapsule();
        private long lastHomeChickenAtMs;

        private int targetMapId = -1;
        private List<RouteEdge> activeRoute;
        private int stepIndex;
        private long stepStartedAtMs;
        private int stepStalls;
        private int replanCount;
        private bool menuOpened;
        private long menuOpenedAtMs;
        private int npcMenuStep;
        private int dropNudgeDir;
        private bool setChangingMapByRouter;
        private long changingMapSetAtMs;
        private long engineLockSinceMs;
        private int engineLockMapId = -1;
        private long mapLoadedAtMs;
        private long lastMapChangeReqMs;
        private long lastZoneResyncMs;
        private int mapChangeAttempts;
        private int portalProbeMode;
        private int zoneResyncCountOnMap;
        private long lastNavFailAtMs;
        private int lastNavFailGoal = -1;
        private int lastLoggedStallStep = -1;
        private long lastProgressAtMs;
        private int lastProgressX;
        private int lastProgressY;
        private long lastPortalMoveAtMs;
        private bool rpProbedOnMap;

        public override string Name => "Core.MapRouter";
        public int TargetMapId => targetMapId;
        public long LastNavFailAtMs => lastNavFailAtMs;
        public int LastNavFailGoal => lastNavFailGoal;
        public int CurrentStepToMapId => (activeRoute != null && stepIndex >= 0 && stepIndex < activeRoute.Count) ? activeRoute[stepIndex].ToMap : -1;
        public void ReplanCurrentRoute() { activeRoute = null; stepIndex = 0; stepStalls = 0; menuOpened = false; npcMenuStep = 0; }
        public bool IsBusy => targetMapId >= 0;
        public bool OwnsChangingMapFlag => setChangingMapByRouter;
        public string StateLabel => IsBusy ? $"Nav->{targetMapId} ({stepIndex + 1}/{activeRoute?.Count ?? 0})" : "Idle";

        public bool GoTo(int goalMapId)
        {
            if (goalMapId < 0) return false;
            if (GameOps.InGame && TileMap.mapID == goalMapId) { Cancel(); return true; }
            if (targetMapId == goalMapId) return true;
            targetMapId = goalMapId; activeRoute = null; stepIndex = 0; stepStalls = 0; replanCount = 0;
            stepStartedAtMs = 0; menuOpened = false; menuOpenedAtMs = 0; npcMenuStep = 0; dropNudgeDir = 0; lastMapChangeReqMs = 0; mapChangeAttempts = 0;
            portalProbeMode = 0; zoneResyncCountOnMap = 0; lastLoggedStallStep = -1; lastProgressAtMs = 0; rpProbedOnMap = false;
            lastNavFailGoal = -1;
            capsule.Reset();
            return true;
        }

        public void ResetStuck(long nowMs)
        {
            Graph.ClearPenalties();
            lastNavFailGoal = -1;
            Cancel();
            stepStartedAtMs = nowMs;
            lastProgressAtMs = nowMs;
        }

        public void Cancel()
        {
            targetMapId = -1; activeRoute = null; stepIndex = 0; stepStalls = 0; replanCount = 0;
            menuOpened = false; menuOpenedAtMs = 0; npcMenuStep = 0; dropNudgeDir = 0; lastMapChangeReqMs = 0; mapChangeAttempts = 0;
            portalProbeMode = 0; zoneResyncCountOnMap = 0; lastLoggedStallStep = -1; lastProgressAtMs = 0; rpProbedOnMap = false;
            capsule.Reset();
            ControlLease.Release(LeaseName);
        }

        public override void OnPauseChanged(bool paused)
        {
            if (paused) Cancel();
        }

        public override void OnDisconnected(bool isMainSession)
        {
            if (isMainSession)
            {
                ClearRouterChangingMapFlag();
                Cancel();
            }
        }

        public override void OnMapLoaded(int mapId, int zoneId)
        {
            setChangingMapByRouter = false;
            changingMapSetAtMs = 0;
            engineLockSinceMs = 0;
            engineLockMapId = mapId;
            mapLoadedAtMs = Environment.TickCount64;
            lastMapChangeReqMs = 0;
            mapChangeAttempts = 0;
            portalProbeMode = 0;
            zoneResyncCountOnMap = 0;
            lastLoggedStallStep = -1;
            rpProbedOnMap = false;
            GameOps.ResetMapMoveCounters();
            capsule.OnMapChanged();
            if (!IsBusy) return;
            stepStalls = 0;
            menuOpened = false;
            menuOpenedAtMs = 0;
            npcMenuStep = 0;
            dropNudgeDir = 0;
            stepStartedAtMs = Environment.TickCount64;
            lastProgressAtMs = stepStartedAtMs;

            if (mapId == targetMapId)
            {
                int reached = targetMapId;
                Cancel();
                ModHost.HudStatus = "Arrived map " + reached;
                ModIpc.EmitSignal("NAV_ARRIVED", reached.ToString());
                return;
            }

            if (activeRoute != null && stepIndex < activeRoute.Count && activeRoute[stepIndex].ToMap == mapId)
                stepIndex++;
            else
                activeRoute = null;
        }

        public override bool OnChatCommand(string text)
        {
            string low = text.Trim().ToLowerInvariant();
            if (low == "/stopgo")
            {
                Cancel();
                ModHost.Notify("Đã dừng điều hướng.");
                return true;
            }
            if (low.StartsWith("/go ", StringComparison.Ordinal))
            {
                int mapId = ModConfig.ParseInt(text.Substring(4), -1);
                if (mapId < 0) return false;
                GoTo(mapId);
                ModHost.Notify("Đi tới map " + mapId);
                return true;
            }
            return false;
        }

        public override void OnTick(int frameTick, long nowMs)
        {
            // Nếu server vừa gửi RESET_POINT (Char.setResetPoint đã hạ Char.ischangingMap), xả ngay cờ router để thử lại không chờ timeout.
            if (setChangingMapByRouter && !Char.ischangingMap)
            {
                setChangingMapByRouter = false;
                changingMapSetAtMs = 0;
                lastMapChangeReqMs = 0;
            }
            TryRecoverStaleChangingMap(nowMs);
            RecoverStuckEngineLocks(nowMs);

            if (IsBusy && GameCanvas.currentScreen is TransportScr)
            {
                stepStartedAtMs = nowMs;
                ModHost.HudStatus = $"Tàu vũ trụ -> Map {targetMapId}";
                return;
            }
            if (!IsBusy || ModConfig.Paused || !GameOps.InGame || GameOps.IsDead) return;
            Char meCur = GameOps.Me;
            if (meCur == null || meCur.isTeleport || meCur.isUsePlane || Char.isLoadingMap) return;
            if (meCur.statusMe == 16 || GameOps.IsResetPointSettling(nowMs)) return;

            if (TileMap.mapID == targetMapId)
            {
                int reached = targetMapId;
                Cancel();
                ModIpc.EmitSignal("NAV_ARRIVED", reached.ToString());
                return;
            }

            if (!ControlLease.TryAcquire(LeaseName, LeaseTier.Navigation, 2500, nowMs, _ => { menuOpened = false; npcMenuStep = 0; }))
                return;

            // Tiện đường ghé nhà (21/22/23) mà HP/MP thấp thì ăn đùi gà hồi đầy ngay như Mod PC.
            if ((TileMap.mapID == 21 || TileMap.mapID == 22 || TileMap.mapID == 23)
                && (GameOps.HpPercent < 70 || GameOps.MpPercent < 70)
                && nowMs - lastHomeChickenAtMs >= 1200L)
            {
                lastHomeChickenAtMs = nowMs;
                Service.gI().pickItem(-1);
            }

            int taskId = (meCur?.taskMaint != null && meCur.taskMaint.taskId > 0) ? meCur.taskMaint.taskId : (meCur?.ctaskId ?? -1);
            if (activeRoute == null || stepIndex >= activeRoute.Count || activeRoute[stepIndex].FromMap != TileMap.mapID)
            {
                int planet = meCur != null ? meCur.cgender : -1;
                activeRoute = Graph.FindPath(TileMap.mapID, targetMapId, nowMs, allowCapsule: false, planet: planet, taskId: taskId);
                stepIndex = 0;
                stepStartedAtMs = nowMs;
                stepStalls = 0;
                menuOpened = false;
                npcMenuStep = 0;
            }

            int walkRemain = (activeRoute != null && stepIndex < activeRoute.Count) ? (activeRoute.Count - stepIndex) : 0;
            int walkCost = MapCapsule.ComputeRouteCost(activeRoute, stepIndex);
            bool npcMenuActive = menuOpened || (GameCanvas.menu != null && GameCanvas.menu.showMenu);
            if (!Char.ischangingMap && (capsule.IsWaiting || !npcMenuActive) && (mapLoadedAtMs == 0 || nowMs - mapLoadedAtMs >= MapLoadSettleMs))
            {
                CapsuleStepResult capRes = capsule.TryStep(TileMap.mapID, targetMapId, walkRemain, Graph, nowMs, out int capDst, taskId, walkCost);
                if (capRes == CapsuleStepResult.Waiting)
                {
                    ModHost.HudStatus = $"Capsule -> Map {targetMapId}";
                    return;
                }
                if (capRes == CapsuleStepResult.Jumped)
                {
                    MarkChangingMapByRouter(nowMs);
                    stepStartedAtMs = nowMs;
                    ModHost.HudStatus = $"Capsule -> Map {capDst} (goal {targetMapId})";
                    return;
                }
            }

            if (activeRoute == null || activeRoute.Count == 0)
            {
                int failedGoal = targetMapId;
                lastNavFailAtMs = nowMs;
                lastNavFailGoal = failedGoal;
                Cancel();
                ModIpc.EmitSignal("NAV_NO_ROUTE", $"{TileMap.mapID}->{failedGoal}");
                return;
            }

            RouteEdge edge = activeRoute[stepIndex];
            ModHost.HudStatus = $"Nav {TileMap.mapID}->{edge.ToMap} (goal {targetMapId})";

            if (GameOps.ResetPointCountOnMap >= 10 && edge.Kind == EdgeKind.Portal)
            {
                ModIpc.Log($"NAV_RP_LIMIT map={TileMap.mapID}->{edge.ToMap} rp={GameOps.ResetPointCountOnMap} me=({meCur.cx},{meCur.cy}) m={portalProbeMode} -> phat canh 30s");
                GameOps.ResetMapMoveCounters();
                rpProbedOnMap = false;
                portalProbeMode = (portalProbeMode + 1) % 3;
                Graph.PenalizeEdge(edge.FromMap, edge.ToMap, nowMs, 30000);
                activeRoute = null;
                replanCount++;
                if (replanCount > MaxReplans)
                {
                    int failedGoal = targetMapId;
                    lastNavFailAtMs = nowMs;
                    lastNavFailGoal = failedGoal;
                    Cancel();
                    ModIpc.EmitSignal("NAV_STUCK", $"{TileMap.mapID}->{failedGoal}");
                }
                return;
            }
            if (GameOps.ResetPointCountOnMap >= 4 && edge.Kind == EdgeKind.Portal && !rpProbedOnMap)
            {
                rpProbedOnMap = true;
                portalProbeMode = (portalProbeMode + 1) % 3;
            }

            if (meCur != null)
            {
                if (lastProgressAtMs == 0)
                {
                    lastProgressAtMs = nowMs;
                    lastProgressX = meCur.cx;
                    lastProgressY = meCur.cy;
                }
                else if (System.Math.Abs(meCur.cx - lastProgressX) + System.Math.Abs(meCur.cy - lastProgressY) >= 24)
                {
                    lastProgressX = meCur.cx;
                    lastProgressY = meCur.cy;
                    lastProgressAtMs = nowMs;
                }
            }

            bool noProgress = lastProgressAtMs > 0 && nowMs - lastProgressAtMs >= StepTimeoutMs;
            bool hardTimeout = stepStartedAtMs > 0 && nowMs - stepStartedAtMs >= 22000L;
            if (noProgress || hardTimeout)
            {
                ClearRouterChangingMapFlag();
                if (Char.ischangingMap)
                {
                    Char.ischangingMap = false;
                    Char.isLockKey = false;
                    InfoDlg.hide();
                }
                stepStalls++;
                stepStartedAtMs = nowMs;
                lastProgressAtMs = nowMs;
                menuOpened = false; menuOpenedAtMs = 0; npcMenuStep = 0;
                if (edge.Kind == EdgeKind.DropCoord)
                {
                    dropNudgeDir = dropNudgeDir == 0 ? 1 : (dropNudgeDir > 0 ? -dropNudgeDir : -dropNudgeDir + 1);
                    if (System.Math.Abs(dropNudgeDir) > 3) dropNudgeDir = 0;
                }
                if (stepStalls == 1 && edge.Kind == EdgeKind.Portal && GameOps.Me != null)
                {
                    portalProbeMode = (portalProbeMode + 1) % 3;
                    int awayX = GameOps.Me.cx > 140 ? GameOps.Me.cx - 90 : GameOps.Me.cx + 90;
                    GameOps.TeleportTo(awayX, GameOps.Me.cy, snapFloor: true);
                }
                if (stepStalls >= 2)
                {
                    portalProbeMode = (portalProbeMode + 1) % 3;
                    if (edge.Kind == EdgeKind.Portal && !TileMap.isOfflineMap() && zoneResyncCountOnMap < 1 && nowMs - lastZoneResyncMs >= 15000L)
                    {
                        lastZoneResyncMs = nowMs;
                        zoneResyncCountOnMap++;
                        int alt = GameOps.PickResyncZone(TileMap.zoneID, GameOps.PickBestZone(excludeCurrent: true));
                        if (GameOps.ChangeZone(alt)) { stepStalls = 0; mapChangeAttempts = 0; return; }
                    }
                    Graph.PenalizeEdge(edge.FromMap, edge.ToMap, nowMs, 30000);
                    activeRoute = null; replanCount++;
                    if (replanCount > MaxReplans)
                    {
                        int failedGoal = targetMapId;
                        lastNavFailAtMs = nowMs;
                        lastNavFailGoal = failedGoal;
                        Cancel();
                        ModIpc.EmitSignal("NAV_STUCK", $"{TileMap.mapID}->{failedGoal}");
                    }
                    return;
                }
            }

            if (edge.Kind == EdgeKind.Portal)
                ExecutePortalStep(edge, nowMs);
            else if (edge.Kind == EdgeKind.NpcMenu)
                ExecuteNpcStep(edge, nowMs);
            else if (edge.Kind == EdgeKind.DropCoord)
                ExecuteDropCoordStep(edge, nowMs);
        }

        /// <summary>
        /// Tính đúng điểm đích của waypoint (thuần logic, test độc lập được):
        /// luôn nằm chặt bên trong hitbox [minX..maxX, minY..maxY] theo Char.isInWaypoint() (Char.cs:1718)
        /// và không kéo snapFloor làm lệch cổng treo trên cao.
        /// </summary>
        public static (int x, int y) ComputePortalTarget(int minX, int minY, int maxX, int maxY,
            bool isEnter, bool isOffline, int mapWidth, int floorY, int probeMode = 0)
        {
            int safeLoX = maxX >= 10 ? System.Math.Max(10, minX) : minX;
            int safeHiX = (mapWidth > 20 && minX <= mapWidth - 10) ? System.Math.Min(maxX, mapWidth - 10) : maxX;
            if (safeLoX > safeHiX) { safeLoX = minX; safeHiX = maxX; }

            int tx;
            if (!isEnter && !isOffline && maxX <= 60)
            {
                if (probeMode == 2) tx = System.Math.Clamp((minX + maxX) / 2, safeLoX, safeHiX);
                else tx = System.Math.Clamp(maxX - 4, safeLoX, safeHiX);
            }
            else if (!isEnter && !isOffline && mapWidth > 120 && minX >= mapWidth - 60)
            {
                if (probeMode == 2) tx = System.Math.Clamp((minX + maxX) / 2, safeLoX, safeHiX);
                else tx = System.Math.Clamp(minX + 4, safeLoX, safeHiX);
            }
            else
            {
                tx = System.Math.Clamp((minX + maxX) / 2, safeLoX, safeHiX);
            }

            bool floorInside = !isEnter && !isOffline && floorY >= minY && floorY <= maxY;
            int effMaxY = floorInside ? floorY : maxY;
            int midY = (minY + effMaxY) / 2;
            int ty;
            if (probeMode == 1)
            {
                if (floorInside) ty = floorY;
                else ty = (effMaxY > minY + 24) ? System.Math.Clamp(effMaxY - 12, minY, effMaxY) : System.Math.Clamp(effMaxY - 2, minY, effMaxY);
            }
            else if (probeMode == 2)
            {
                ty = (effMaxY > minY + 4) ? System.Math.Clamp(minY + 2, minY, effMaxY) : midY;
            }
            else
            {
                ty = midY;
            }

            return (tx, ty);
        }

        /// <summary>
        /// Tính tọa độ rơi đáy map trên không (Thần Điện 45 / Tháp Karin 46 / Hành tinh Kaio 48).
        /// Callee Char.isInWaypoint() (Char.cs:1698) kiểm tra TileMap.isInAirMap() &amp;&amp; cy >= TileMap.pxh - 48,
        /// nên luôn nhắm TileMap.pxh - 24 thay vì giá trị cứng 576.
        /// </summary>
        public static (int x, int y) ComputeDropTarget(int edgeTargetX, int edgeTargetY,
            int mapWidth, int mapHeight, bool isAirMap)
        {
            int tx = edgeTargetX > 0
                ? (mapWidth > 48 ? System.Math.Clamp(edgeTargetX, 24, mapWidth - 24) : edgeTargetX)
                : (mapWidth > 48 ? mapWidth / 2 : 100);
            int ty = (isAirMap && mapHeight > 48)
                ? mapHeight - 24
                : (edgeTargetY > 0 ? edgeTargetY : System.Math.Max(24, mapHeight - 24));
            return (tx, ty);
        }

        /// <summary>
        /// Kiểm tra tọa độ (cx, cy) đã nằm trong vùng kích hoạt waypoint chưa (thuần logic, test độc lập được).
        /// Khớp Char.isInWaypoint() (Char.cs:1710, 1718) và hitbox [minX..maxX, minY..maxY] của cổng isEnter.
        /// </summary>
        public static bool IsInsideWaypoint(int cx, int cy, int minX, int minY, int maxX, int maxY,
            int mapId, bool isAirMap)
        {
            if ((mapId == 47 || isAirMap) && cy <= minY + maxY && cx > minX && cx < maxX)
                return true;
            return cx >= minX && cx <= maxX && cy >= minY && cy <= maxY;
        }

        public static bool IsAtDropThreshold(int cx, int cy, int tx, int ty, int mapHeight, bool isAirMap)
            => (isAirMap && mapHeight > 48 && cy >= mapHeight - 48 && System.Math.Abs(cx - tx) <= 96)
               || (cx == tx && cy == ty);

        private static bool IsTdltActiveForNav()
        {
            if (GameScr.canAutoPlay) return true;
            if (Char.vItemTime != null)
            {
                for (int i = 0; i < Char.vItemTime.size(); i++)
                    if (Char.vItemTime.elementAt(i) is ItemTime it && it.idIcon == 4387)
                        return true;
            }
            return false;
        }

        private static bool FastNavMoveTo(int tx, int ty, bool snapFloor, int maxHopPx, long nowMs)
        {
            if (IsTdltActiveForNav() && !GameOps.IsTdltBlinkPaused(nowMs) && !GameOps.IsResetPointSettling(nowMs))
                return GameOps.InstantBlinkTo(tx, ty, snapFloor);
            return GameOps.TeleportTo(tx, ty, snapFloor, maxHopPx);
        }

        /// <summary>
        /// Chuyển cảnh atomic trong đúng 1 slot ActionChannel.Move:
        /// nếu chưa ở trong vùng kích hoạt thì bước MoveToward tự tiêu thụ 1 slot và gửi charMove();
        /// ngay khi đáp vào vùng kích hoạt ở bước cuối, gọi thẳng fireMapChange trên CÙNG tick (không gọi lại ActionGate,
        /// chặn hẳn cửa sổ 140ms bị trọng lực kéo lệch ở cổng treo / cổng isEnter).
        /// </summary>
        public static bool ExecuteAtomicTransition(bool isChangingMap, bool alreadyInside,
            Func<bool> moveTowardStep, Func<bool> isInsideNow,
            Func<bool> passMoveGate, Action sendCharMove, Action fireMapChange)
        {
            if (isChangingMap) return false;
            if (!alreadyInside)
            {
                if (!moveTowardStep()) return false;
                if (!isInsideNow()) return false;
                fireMapChange();
                return true;
            }
            if (!passMoveGate()) return false;
            sendCharMove();
            fireMapChange();
            return true;
        }

        public void MarkChangingMapByRouter(long nowMs)
        {
            Char.ischangingMap = true;
            setChangingMapByRouter = true;
            changingMapSetAtMs = nowMs;
        }

        public void ClearRouterChangingMapFlag()
        {
            if (!setChangingMapByRouter) return;
            Char.ischangingMap = false;
            setChangingMapByRouter = false;
            changingMapSetAtMs = 0;
        }

        public bool TryRecoverStaleChangingMap(long nowMs)
        {
            if (!setChangingMapByRouter) return false;
            if (changingMapSetAtMs > 0 && nowMs - changingMapSetAtMs < StepTimeoutMs) return false;
            ClearRouterChangingMapFlag();
            return true;
        }

        private void RecoverStuckEngineLocks(long nowMs)
        {
            Char me = GameOps.Me;
            if (!GameOps.InGame || me == null) { engineLockSinceMs = 0; return; }
            bool locked = Char.ischangingMap || me.isTeleport || me.isUsePlane;
            if (!locked) { engineLockSinceMs = 0; engineLockMapId = TileMap.mapID; return; }
            if (engineLockSinceMs == 0 || engineLockMapId != TileMap.mapID)
            {
                engineLockSinceMs = nowMs;
                engineLockMapId = TileMap.mapID;
                return;
            }
            long limit = (me.isTeleport || me.isUsePlane) ? 12000L : 5000L;
            if (nowMs - engineLockSinceMs >= limit)
            {
                bool wasChanging = Char.ischangingMap;
                Char.ischangingMap = false;
                Char.isLockKey = false;
                me.isTeleport = false;
                me.isUsePlane = false;
                setChangingMapByRouter = false;
                changingMapSetAtMs = 0;
                InfoDlg.hide();
                engineLockSinceMs = 0;
                // Tránh Char.update() (Char.cs:2433) lập tức khóa lại ischangingMap ở tick kế tiếp nếu đang đứng đè trong waypoint.
                if (wasChanging && me.isInWaypoint())
                {
                    int safeX = TileMap.pxw > 160
                        ? (me.cx < TileMap.pxw / 2 ? me.cx + 72 : me.cx - 72)
                        : (me.cx > 80 ? me.cx - 48 : me.cx + 48);
                    me.cx = System.Math.Clamp(safeX, 24, System.Math.Max(24, TileMap.pxw - 24));
                    me.cxSend = me.cx - 1;
                    Service.gI().charMove();
                }
            }
        }

        private static void ForceSendCharMove()
        {
            Char me = GameOps.Me;
            if (me != null && me.cx == me.cxSend && me.cy == me.cySend)
                me.cxSend = me.cx - 1;
            Service.gI().charMove();
        }

        private void TriggerMapChange(bool isOffline, long nowMs)
        {
            if (lastMapChangeReqMs > 0 && nowMs - lastMapChangeReqMs < 850L) return;
            lastMapChangeReqMs = nowMs;
            mapChangeAttempts++;
            if (isOffline) Service.gI().getMapOffline();
            else Service.gI().requestChangeMap();
            MarkChangingMapByRouter(nowMs);
        }

        private void ExecutePortalStep(RouteEdge edge, long nowMs)
        {
            Char me = GameOps.Me;
            if (me == null || Char.ischangingMap) return;
            if (lastMapChangeReqMs > 0 && nowMs - lastMapChangeReqMs < 850L) return;
            if (mapLoadedAtMs > 0 && nowMs - mapLoadedAtMs < MapLoadSettleMs) return;
            Waypoint wp = MatchWaypoint(edge);
            if (wp == null) return;
            bool isTraining = TileMap.isTrainingMap();
            bool isAir = TileMap.isInAirMap();
            int prelimX = ComputePortalTarget(wp.minX, wp.minY, wp.maxX, wp.maxY,
                wp.isEnter, wp.isOffline, TileMap.pxw, wp.maxY, portalProbeMode).x;
            int floorY = (!wp.isEnter && !wp.isOffline) ? GameOps.FindFloorY(prelimX, wp.maxY) : wp.maxY;
            (int tx, int ty) = ComputePortalTarget(wp.minX, wp.minY, wp.maxX, wp.maxY,
                wp.isEnter, wp.isOffline, TileMap.pxw, floorY, portalProbeMode);

            if (stepStalls >= 1 && mapChangeAttempts >= 1 && lastLoggedStallStep != stepStalls)
            {
                lastLoggedStallStep = stepStalls;
                ModIpc.Log($"NAV_STALL map={TileMap.mapID}->{edge.ToMap} wp=({wp.minX}..{wp.maxX},{wp.minY}..{wp.maxY},e={wp.isEnter},o={wp.isOffline},{ExtractPopupFolded(wp)}) me=({me.cx},{me.cy}) dst=({tx},{ty}) floor={floorY} m={portalProbeMode} rp={GameOps.ResetPointCountOnMap}");
            }

            bool inBox = IsInsideWaypoint(me.cx, me.cy, wp.minX, wp.minY, wp.maxX, wp.maxY, TileMap.mapID, isAir);
            bool fast = IsTdltActiveForNav() && !GameOps.IsTdltBlinkPaused(nowMs) && !GameOps.IsResetPointSettling(nowMs);
            long moveGap = fast ? 145L : 165L;
            if (!inBox && lastPortalMoveAtMs > 0 && nowMs - lastPortalMoveAtMs < moveGap)
                return;
            int distBefore = System.Math.Abs(me.cx - tx) + System.Math.Abs(me.cy - ty);
            bool nearPortal = System.Math.Abs(me.cx - tx) <= 96 && System.Math.Abs(me.cy - ty) <= 96;
            bool climbAir = ty < me.cy && System.Math.Abs(me.cx - tx) <= 48 && !isAir;
            int hopCap = climbAir ? 24 : ((GameOps.ResetPointCountOnMap >= 1 || nearPortal) ? 48 : 72);
            ExecuteAtomicTransition(
                Char.ischangingMap,
                inBox,
                () => { lastPortalMoveAtMs = nowMs; bool done = FastNavMoveTo(tx, ty, snapFloor: false, hopCap, nowMs); return done && !(fast && distBefore > 120); },
                () => IsInsideWaypoint(me.cx, me.cy, wp.minX, wp.minY, wp.maxX, wp.maxY, TileMap.mapID, isAir),
                () => ActionGate.TryPass(ActionChannel.Move),
                ForceSendCharMove,
                () => TriggerMapChange(wp.isOffline || isTraining, nowMs));
        }

        private static void ForceSendDropAnchorAndMove()
        {
            Char me = GameOps.Me;
            if (me == null) return;
            int baseY = me.cy;
            int bumpY = System.Math.Min(baseY + 1, System.Math.Max(24, TileMap.pxh - 1));
            me.cxSend = me.cx - 1;
            Service.gI().charMove();
            if (bumpY != baseY)
            {
                me.cy = bumpY;
                Service.gI().charMove();
                me.cy = baseY;
                Service.gI().charMove();
            }
        }

        private void ExecuteDropCoordStep(RouteEdge edge, long nowMs)
        {
            Char me = GameOps.Me;
            if (me == null || Char.ischangingMap) return;
            if (mapLoadedAtMs > 0 && nowMs - mapLoadedAtMs < MapLoadSettleMs) return;
            if (lastMapChangeReqMs > 0 && nowMs - lastMapChangeReqMs < 850L) return;

            bool isAir = TileMap.isInAirMap();
            if (isAir && me.cTypePk != 0 && stepStartedAtMs > 0 && nowMs - stepStartedAtMs < 2200L)
                return;

            (int baseTx, int ty) = ComputeDropTarget(edge.TargetX, edge.TargetY, TileMap.pxw, TileMap.pxh, isAir);
            if (baseTx < 0 || ty < 0) return;
            int tx = System.Math.Clamp(baseTx + dropNudgeDir * 28, 24, System.Math.Max(24, TileMap.pxw - 24));
            // Trên Tháp Karin / Thần Điện (map trên không): né trụ giữa sang ngang trước khi lao thẳng xuống đáy
            int moveTy = (isAir && System.Math.Abs(me.cx - tx) > 64 && me.cy < 360) ? System.Math.Min(me.cy, 240) : ty;

            bool reachedDrop = IsAtDropThreshold(me.cx, me.cy, tx, ty, TileMap.pxh, isAir);
            long dropGap = IsTdltActiveForNav() ? 145L : 165L;
            if (!reachedDrop && lastPortalMoveAtMs > 0 && nowMs - lastPortalMoveAtMs < dropGap)
                return;
            int dropHop = GameOps.ResetPointCountOnMap >= 1 ? 48 : 72;
            ExecuteAtomicTransition(
                Char.ischangingMap,
                reachedDrop,
                () => { lastPortalMoveAtMs = nowMs; return FastNavMoveTo(tx, moveTy, snapFloor: false, dropHop, nowMs); },
                () => IsAtDropThreshold(me.cx, me.cy, tx, ty, TileMap.pxh, isAir),
                () => ActionGate.TryPass(ActionChannel.Move),
                () => { },
                () => { ForceSendDropAnchorAndMove(); TriggerMapChange(isOffline: false, nowMs); });
        }

        private void ExecuteNpcStep(RouteEdge edge, long nowMs)
        {
            if (mapLoadedAtMs > 0 && nowMs - mapLoadedAtMs < MapLoadSettleMs) return;
            if (GameCanvas.menu != null && GameCanvas.menu.showMenu)
            {
                bool picked = edge.MenuHints != null && edge.MenuHints.Length > 0
                    && GameOps.SelectMenuContains(edge.MenuHints);
                if (!picked)
                {
                    MyVector items = GameCanvas.menu.menuItems;
                    if (items != null && items.size() == 1 && ModConfig.Fold(GameOps.GetCommandText(items.elementAt(0) as Command)) == "ok")
                    { GameOps.SelectMenuIndex(0); menuOpened = false; menuOpenedAtMs = 0; return; }
                    int fb = edge.GetFallbackMenuIndex(npcMenuStep);
                    if (items != null && fb >= 0 && fb < items.size()) picked = GameOps.SelectMenuIndex(fb);
                    else { GameOps.CloseMenu(); menuOpened = false; menuOpenedAtMs = 0; return; }
                }
                if (picked) { npcMenuStep++; menuOpenedAtMs = nowMs; }
                return;
            }
            if (menuOpened && menuOpenedAtMs > 0 && nowMs - menuOpenedAtMs >= 1600L)
            {
                menuOpened = false;
                menuOpenedAtMs = 0;
            }
            if (!menuOpened)
            {
                Npc npc = GameOps.FindNpc(edge.NpcId);
                if (npc == null)
                {
                    // NPC động không xuất hiện ở map hiện tại (vd Calick 38 trên 27/28/29) -> phạt cạnh ngay sau 950ms để đổi map kế tiếp!
                    if (mapLoadedAtMs > 0 && nowMs - mapLoadedAtMs >= MissingNpcFastFailMs)
                    {
                        ModIpc.Log($"NAV_NPC_MISSING map={TileMap.mapID}->{edge.ToMap} npc={edge.NpcId} -> phat canh 45s");
                        Graph.PenalizeEdge(edge.FromMap, edge.ToMap, nowMs, 45000);
                        activeRoute = null;
                        stepIndex = 0;
                        stepStalls = 0;
                        replanCount++;
                        if (replanCount > MaxReplans)
                        {
                            int failedGoal = targetMapId;
                            lastNavFailAtMs = nowMs;
                            lastNavFailGoal = failedGoal;
                            Cancel();
                            ModIpc.EmitSignal("NAV_STUCK", $"{TileMap.mapID}->{failedGoal}");
                        }
                    }
                    return;
                }
                Char me = GameOps.Me;
                bool isAir = TileMap.isInAirMap();
                if (me != null && (System.Math.Abs(me.cx - npc.cx) + System.Math.Abs(me.cy - npc.cy)) > 60)
                {
                    long npcGap = IsTdltActiveForNav() ? 145L : 165L;
                    if (lastPortalMoveAtMs == 0 || nowMs - lastPortalMoveAtMs >= npcGap)
                    {
                        lastPortalMoveAtMs = nowMs;
                        int hop = GameOps.ResetPointCountOnMap >= 1 ? 48 : 72;
                        FastNavMoveTo(npc.cx, npc.cy, snapFloor: !isAir, hop, nowMs);
                    }
                    return;
                }
                if (isAir && me != null)
                {
                    me.cvy = 0;
                    GameOps.SuspendPhysicsFor(850L, nowMs);
                }
                if (GameOps.ApproachAndOpenNpc(npc))
                {
                    menuOpened = true;
                    menuOpenedAtMs = nowMs;
                    npcMenuStep = 0;
                }
            }
        }

        private static Waypoint MatchWaypoint(RouteEdge edge)
        {
            MyVector gos = TileMap.vGo;
            if (gos == null || gos.size() == 0) return null;

            string goalName = (TileMap.mapNames != null && edge.ToMap >= 0 && edge.ToMap < TileMap.mapNames.Length)
                ? ModConfig.Fold(TileMap.mapNames[edge.ToMap])
                : "";
            if (goalName.Length > 0)
            {
                for (int i = 0; i < gos.size(); i++)
                {
                    Waypoint w = gos.elementAt(i) as Waypoint;
                    string label = ExtractPopupFolded(w);
                    if (label.Length > 0 && label.Contains(goalName, StringComparison.Ordinal))
                        return w;
                }
            }

            Waypoint best = null;
            int bestMetric = edge.Side == PortalSide.Left ? int.MaxValue : int.MinValue;
            int midX = TileMap.pxw / 2;
            for (int i = 0; i < gos.size(); i++)
            {
                Waypoint w = gos.elementAt(i) as Waypoint;
                if (w == null) continue;
                int cx = (w.minX + w.maxX) / 2;
                if (edge.Side == PortalSide.Left)
                {
                    if (cx < bestMetric) { bestMetric = cx; best = w; }
                }
                else if (edge.Side == PortalSide.Right)
                {
                    if (cx > bestMetric) { bestMetric = cx; best = w; }
                }
                else
                {
                    int distMid = -System.Math.Abs(cx - midX);
                    if (distMid > bestMetric) { bestMetric = distMid; best = w; }
                }
            }
            return best ?? (gos.elementAt(0) as Waypoint);
        }

        private static string ExtractPopupFolded(Waypoint wp)
        {
            if (wp?.popup?.says == null || wp.popup.says.Length == 0) return "";
            return ModConfig.Fold(string.Join(" ", wp.popup.says));
        }
    }
}
