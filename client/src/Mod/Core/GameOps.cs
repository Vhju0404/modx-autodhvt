using System;
using ModKit;

namespace Mod.Core
{
    /// <summary>
    /// Bộ API thao tác game clean-room đã xác minh thân hàm callee.
    /// Mọi lệnh gửi mạng đều đi qua ActionGate; di chuyển chia bước chống kéo ngược server.
    /// </summary>
    public static class GameOps
    {
        private static long lastResetPointAtMs;
        private static int resetPointCountOnMap;
        private static int recentResetPointCount;
        private static long suspendPhysicsUntilMs;

        public static int ResetPointCountOnMap => resetPointCountOnMap;
        public static void NotifyResetPoint()
        {
            long now = Environment.TickCount64;
            recentResetPointCount = (lastResetPointAtMs > 0 && now - lastResetPointAtMs <= 15_000L)
                ? recentResetPointCount + 1
                : 1;
            lastResetPointAtMs = now;
            resetPointCountOnMap++;
            suspendPhysicsUntilMs = 0;
        }
        public static void ResetMapMoveCounters()
        {
            resetPointCountOnMap = 0;
            recentResetPointCount = 0;
            lastResetPointAtMs = 0;
            suspendPhysicsUntilMs = 0;
        }
        public static bool IsResetPointSettling(long nowMs)
            => lastResetPointAtMs > 0 && nowMs - lastResetPointAtMs < 350L;
        public static bool IsTdltBlinkPaused(long nowMs)
            => lastResetPointAtMs > 0 && recentResetPointCount >= 2 && nowMs - lastResetPointAtMs < 8_000L;
        public static void SuspendPhysicsFor(long durationMs, long nowMs = 0)
        {
            long t = nowMs > 0 ? nowMs : Environment.TickCount64;
            suspendPhysicsUntilMs = t + System.Math.Max(0L, durationMs);
        }
        public static bool IsPhysicsSuspended(long nowMs = 0)
        {
            long until = suspendPhysicsUntilMs;
            if (until <= 0) return false;
            long t = nowMs > 0 ? nowMs : Environment.TickCount64;
            return t < until;
        }
        public static (int nx, int ny, bool arrived) ComputeClampedHop(int curX, int curY, int dstX, int dstY, int maxHopPx, int maxW, int maxH)
        {
            int hop = System.Math.Clamp(maxHopPx, 24, 144);
            int nx = System.Math.Clamp(System.Math.Clamp(dstX, curX - hop, curX + hop), 2, maxW);
            int ny = System.Math.Clamp(System.Math.Clamp(dstY, curY - hop, curY + hop), 2, maxH);
            return (nx, ny, nx == dstX && ny == dstY);
        }

        public static Char Me => Char.myCharz();

        public static bool IsInWorldSession
        {
            get
            {
                Char me = Char.myCharz();
                return GameCanvas.currentScreen == GameScr.instance
                    && Session_ME.gI().isConnected()
                    && me != null
                    && !string.IsNullOrEmpty(me.cName);
            }
        }

        public static bool InGame
        {
            get => IsInWorldSession && !Char.isLoadingMap;
        }

        public static bool IsDead
        {
            get
            {
                Char me = Me;
                return me != null && (me.isDie || me.cHP <= 0 || me.statusMe == 14);
            }
        }

        public static int HpPercent
        {
            get
            {
                Char me = Me;
                if (me == null || me.cHPFull <= 0) return 0;
                return (int)System.Math.Clamp(me.cHP * 100L / me.cHPFull, 0, 100);
            }
        }

        public static int MpPercent
        {
            get
            {
                Char me = Me;
                if (me == null || me.cMPFull <= 0) return 0;
                return (int)System.Math.Clamp(me.cMP * 100L / me.cMPFull, 0, 100);
            }
        }

        public static int FreeBagSlots()
        {
            Item[] bag = Me?.arrItemBag;
            if (bag == null) return 0;
            int free = 0;
            for (int i = 0; i < bag.Length; i++)
                if (bag[i] == null) free++;
            return free;
        }

        public static bool IsBagFull() => FreeBagSlots() == 0 && Me?.arrItemBag != null;

        public static int FindBagIndexByTemplate(int templateId)
        {
            Item[] bag = Me?.arrItemBag;
            if (bag == null) return -1;
            for (int i = 0; i < bag.Length; i++)
                if (bag[i]?.template != null && bag[i].template.id == templateId)
                    return i;
            return -1;
        }

        public static int CountItemByTemplate(int templateId)
        {
            Item[] bag = Me?.arrItemBag;
            if (bag == null) return 0;
            int total = 0;
            for (int i = 0; i < bag.Length; i++)
                if (bag[i]?.template != null && bag[i].template.id == templateId)
                    total += System.Math.Max(1, bag[i].quantity);
            return total;
        }

        public static int FindBagIndexByName(string foldedNeedle)
        {
            Item[] bag = Me?.arrItemBag;
            if (bag == null || string.IsNullOrEmpty(foldedNeedle)) return -1;
            string needle = ModConfig.Fold(foldedNeedle);
            for (int i = 0; i < bag.Length; i++)
            {
                string name = bag[i]?.template?.name;
                if (!string.IsNullOrEmpty(name) && ModConfig.Fold(name).Contains(needle, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        public static bool UseBagItem(int bagIndex)
        {
            if (bagIndex < 0 || !InGame || IsDead) return false;
            if (!ActionGate.TryPass(ActionChannel.Item)) return false;
            Service.gI().useItem(0, 1, (sbyte)bagIndex, -1);
            return true;
        }

        public static int FindCapsuleBagIndex()
        {
            int special = FindBagIndexByTemplate(MapCapsule.SpecialCapsuleId);
            if (special >= 0) return special;
            return FindBagIndexByTemplate(MapCapsule.NormalCapsuleId);
        }

        public static bool UseItemByTemplate(int templateId)
        {
            int idx = FindBagIndexByTemplate(templateId);
            return idx >= 0 && UseBagItem(idx);
        }

        public const long BeanCooldownMs = 10000L;

        public static bool HasBeanInBag()
        {
            Item[] bag = Me?.arrItemBag;
            if (bag == null) return false;
            for (int i = 0; i < bag.Length; i++)
                if (bag[i]?.template != null && bag[i].template.type == 6)
                    return true;
            return false;
        }

        /// <summary>Kiểm tra thuần điều kiện ăn đậu khớp GameScr.doUseHP() (10s cooldown, không bị choáng/mù/trói, có đậu type 6).</summary>
        public static bool EvaluateBeanReady(bool isDead, bool isCrowdControlled, bool hasBean, long gameNowMs, long lastUsePotionMs)
        {
            if (isDead || isCrowdControlled || !hasBean) return false;
            return gameNowMs - lastUsePotionMs >= BeanCooldownMs;
        }

        public static bool CanUseBeanNow()
        {
            Char me = Me;
            GameScr gs = GameScr.instance;
            if (!InGame || me == null || gs == null) return false;
            bool cc = me.stone || me.blindEff || me.holdEffID > 0;
            return EvaluateBeanReady(IsDead, cc, HasBeanInBag(), mSystem.currentTimeMillis(), gs.LastUsePotionMs);
        }

        public static bool UseBean()
        {
            if (!CanUseBeanNow()) return false;
            if (!ActionGate.TryPass(ActionChannel.Item)) return false;
            GameScr.gI().doUseHP();
            return true;
        }

        public static bool IsSkhItem(Item item)
        {
            if (item?.itemOption == null) return false;
            for (int i = 0; i < item.itemOption.Length; i++)
            {
                ItemOption opt = item.itemOption[i];
                if (opt?.optionTemplate == null) continue;
                int id = opt.optionTemplate.id;
                if ((id >= 127 && id <= 144) || (id >= 210 && id <= 215))
                    return true;
                string fn = ModConfig.Fold(opt.optionTemplate.name ?? "");
                if (fn.Contains("set", StringComparison.Ordinal) && fn.Contains("kichhoat", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static int FindFloorY(int x, int startY)
        {
            int y = System.Math.Clamp(startY, 24, System.Math.Max(24, TileMap.pxh - 24));
            for (int probe = y; probe < TileMap.pxh; probe += 24)
                if (TileMap.tileTypeAt(x, probe, TileMap.T_TOP))
                    return probe - (probe % 24);
            for (int probe = 24; probe < TileMap.pxh; probe += 24)
                if (TileMap.tileTypeAt(x, probe, TileMap.T_TOP))
                    return probe - (probe % 24);
            return y;
        }

        /// <summary>
        /// Tính 1 bước di chuyển bị chặn tối đa maxStepPx để tránh bị server kéo ngược.
        /// Khi exact = true (chui cổng / rơi tọa độ), chỉ báo arrived khi đã đúng tọa độ đích (dx==0, dy==0)
        /// để bước cuối vẫn chốt charMove() vào bên trong hitbox [minX..maxX, minY..maxY] của Char.isInWaypoint().
        /// </summary>
        public static (int nextX, int nextY, bool arrived) ComputeStep(int curX, int curY, int dstX, int dstY,
            int maxStepPx = 180, bool exact = false)
        {
            int dx = dstX - curX;
            int dy = dstY - curY;
            if (exact)
            {
                if (dx == 0 && dy == 0)
                    return (dstX, dstY, true);
            }
            else if (System.Math.Abs(dx) <= 24 && System.Math.Abs(dy) <= 36)
            {
                return (dstX, dstY, true);
            }

            int step = System.Math.Clamp(maxStepPx, 48, 360);
            int nx = curX + System.Math.Clamp(dx, -step, step);
            int ny = curY + System.Math.Clamp(dy, -step, step);
            return (nx, ny, false);
        }

        public static int AlignStepYAboveSolidTop(int ny, bool insideTopTile)
            => (insideTopTile && ny > 24 && (ny % 24) != 0) ? ny - (ny % 24) : ny;

        public static int ComputeSafeStepY(int rawY, int surfaceY, bool isFinalExact, bool isAirMap)
            => (!isFinalExact && !isAirMap && surfaceY > 0 && surfaceY < rawY) ? surfaceY : rawY;

        /// <summary>
        /// Giới hạn bước Y không bao giờ nhảy vượt quá maxStepPx so với curY (tránh RESET_POINT trên map nhiều tầng
        /// như Căn cứ Raspberry 71 hay Thung lũng chết 73 khi FindFloorY(nx, 24) bắt nhầm mái trần phía trên).
        /// </summary>
        public static int ComputeBoundedStepY(int curY, int rawY, int surfaceY, int maxStepPx, bool isFinalExact, bool isAirMap)
        {
            int step = System.Math.Max(24, maxStepPx);
            int y = rawY;
            if (!isFinalExact && !isAirMap && surfaceY > 0 && surfaceY < rawY && curY - surfaceY <= step)
                y = surfaceY;
            return System.Math.Clamp(y, curY - step, curY + step);
        }

        public static bool MoveToward(int targetX, int targetY, int maxStepPx = 180, bool snapFloor = false, bool exact = false)
        {
            Char me = Me;
            if (!InGame || me == null) return false;
            int maxW = System.Math.Max(20, TileMap.pxw - 2);
            int maxH = System.Math.Max(20, TileMap.pxh - 2);
            int dstX = System.Math.Clamp(targetX, 2, maxW);
            int dstY = snapFloor ? FindFloorY(dstX, targetY) : System.Math.Clamp(targetY, 2, maxH);
            (int nx, int ny, bool arrived) = ComputeStep(me.cx, me.cy, dstX, dstY, maxStepPx, exact);
            if (arrived) return true;
            if (!ActionGate.TryPass(ActionChannel.Move)) return false;
            nx = System.Math.Clamp(nx, 2, maxW);
            bool isFinalExact = exact && nx == dstX && ny == dstY;
            bool isAir = TileMap.isInAirMap();
            if (!isFinalExact && TileMap.pxh > 48 && !isAir)
            {
                if (snapFloor)
                {
                    int snapY = FindFloorY(nx, System.Math.Max(24, System.Math.Min(me.cy, dstY) - 48));
                    ny = System.Math.Clamp(snapY, me.cy - System.Math.Clamp(maxStepPx, 48, 360), me.cy + System.Math.Clamp(maxStepPx, 48, 360));
                }
                else
                {
                    int surf = System.Math.Min(FindFloorY(nx, 24), FindFloorY((me.cx + nx) / 2, 24));
                    int safeY = ComputeBoundedStepY(me.cy, ny, surf, System.Math.Clamp(maxStepPx, 48, 360), false, false);
                    ny = AlignStepYAboveSolidTop(safeY, TileMap.tileTypeAt(nx, safeY, TileMap.T_TOP));
                }
            }
            me.cx = nx;
            me.cy = System.Math.Clamp(ny, 2, maxH);
            if (!snapFloor && !isAir) me.cvy = 0;
            Service.gI().charMove();
            return exact ? (me.cx == dstX && me.cy == dstY) : (System.Math.Abs(me.cx - dstX) <= 24 && System.Math.Abs(me.cy - dstY) <= 36);
        }

        public static bool MoveTo(int targetX, int targetY, bool snapFloor = true)
            => MoveToward(targetX, targetY, 180, snapFloor);

        /// <summary>
        /// Dịch chuyển tốc độ cao chuẩn TeaMobi v250 (chặn nhảy > 220px gây RESET_POINT):
        /// nếu cách đích > 220px thì lướt từng bước 220px (né vách đá bằng ComputeSafeStepY, trả false để tick kế tiếp đi nốt);
        /// khi còn <= 220px thì đáp thẳng đích bằng 3-shot settle (x,y)->(x,y+1)->(x,y) và trả true.
        /// </summary>
        public static bool TeleportTo(int targetX, int targetY, bool snapFloor = false, int maxHopPx = 96)
        {
            Char me = Me;
            if (!InGame || me == null) return false;
            if (me.statusMe == 16) return false;
            int maxW = System.Math.Max(20, TileMap.pxw - 2);
            int maxH = System.Math.Max(20, TileMap.pxh - 2);
            int dstX = System.Math.Clamp(targetX, 2, maxW);
            bool isAir = TileMap.isInAirMap();
            int dstY = (snapFloor && !isAir && TileMap.pxh > 48)
                ? System.Math.Clamp(FindFloorY(dstX, targetY), 2, maxH)
                : System.Math.Clamp(targetY, 2, maxH);

            me.currentMovePoint = null;
            me.cvx = 0;
            me.cvy = 0;
            me.cp1 = 0;
            me.cp2 = 0;
            me.cp3 = 0;
            int dx = dstX - me.cx;
            int dy = dstY - me.cy;
            int adx = System.Math.Abs(dx);
            int ady = System.Math.Abs(dy);
            if (adx == 0 && ady == 0)
            {
                SuspendPhysicsFor(260L);
                me.statusMe = 1;
                if (me.cx == me.cxSend && me.cy == me.cySend)
                    me.cxSend = me.cx > 2 ? me.cx - 1 : me.cx + 1;
                Service.gI().charMove();
                return true;
            }
            if (!ActionGate.TryPass(ActionChannel.Move)) return false;

            int effectiveHop = System.Math.Clamp(maxHopPx, 24, 120);
            if (IsTdltBlinkPaused(Environment.TickCount64))
                effectiveHop = System.Math.Min(effectiveHop, 64);
            int MaxSafeHopPx = effectiveHop;
            if (me.cy > maxH || me.cx > maxW)
            {
                int escX = me.cx > maxW ? System.Math.Max(maxW, me.cx - MaxSafeHopPx) : me.cx;
                int escY = me.cy > maxH ? System.Math.Max(maxH, me.cy - MaxSafeHopPx) : me.cy;
                me.cdir = escX >= me.cx ? 1 : -1;
                me.cx = escX;
                me.cy = escY;
                me.statusMe = 1;
                SuspendPhysicsFor(260L);
                Service.gI().charMove();
                return false;
            }
            if (!isAir && TileMap.types != null && TileMap.tmw > 0 && TileMap.tmh > 0
                && TilePathfinder.TryComputeNextHop(TileMap.tmw, TileMap.tmh, TileMap.types, me.cx, me.cy, dstX, dstY, MaxSafeHopPx, out int bfsX, out int bfsY, out bool bfsReached))
            {
                if (!bfsReached)
                {
                    (int nxBfs, int nyBfs, _) = ComputeClampedHop(me.cx, me.cy, bfsX, bfsY, MaxSafeHopPx, maxW, maxH);
                    if (System.Math.Abs(nxBfs - me.cx) > 2 || System.Math.Abs(nyBfs - me.cy) > 2)
                    {
                        me.cdir = nxBfs >= me.cx ? 1 : -1;
                        me.cx = nxBfs;
                        me.cy = nyBfs;
                        me.statusMe = 1;
                        SuspendPhysicsFor(260L);
                        Service.gI().charMove();
                        return false;
                    }
                }
            }
            else if (adx > MaxSafeHopPx || ady > MaxSafeHopPx)
            {
                int nx = System.Math.Clamp(me.cx + System.Math.Clamp(dx, -MaxSafeHopPx, MaxSafeHopPx), 2, maxW);
                int ny = System.Math.Clamp(me.cy + System.Math.Clamp(dy, -MaxSafeHopPx, MaxSafeHopPx), 2, maxH);
                if (!isAir && TileMap.pxh > 48)
                {
                    if (snapFloor)
                    {
                        int snapY = FindFloorY(nx, System.Math.Max(24, System.Math.Min(me.cy, dstY) - 48));
                        ny = System.Math.Clamp(snapY, me.cy - MaxSafeHopPx, me.cy + MaxSafeHopPx);
                    }
                    else
                    {
                        int surf = System.Math.Min(FindFloorY(nx, 24), FindFloorY((me.cx + nx) / 2, 24));
                        int safeY = ComputeBoundedStepY(me.cy, ny, surf, MaxSafeHopPx, false, false);
                        ny = AlignStepYAboveSolidTop(safeY, TileMap.tileTypeAt(nx, safeY, TileMap.T_TOP));
                    }
                }
                me.cdir = nx >= me.cx ? 1 : -1;
                me.cx = nx;
                me.cy = System.Math.Clamp(ny, 2, maxH);
                me.statusMe = 1;
                SuspendPhysicsFor(260L);
                Service.gI().charMove();
                return false;
            }

            (int finX, int finY, bool arrived) = ComputeClampedHop(me.cx, me.cy, dstX, dstY, MaxSafeHopPx, maxW, maxH);
            me.cdir = finX >= me.cx ? 1 : -1;
            me.cx = finX;
            me.cy = finY;
            me.statusMe = 1;
            SuspendPhysicsFor(260L);
            if (me.cx == me.cxSend && me.cy == me.cySend)
                me.cxSend = me.cx > 2 ? me.cx - 1 : me.cx + 1;
            Service.gI().charMove();
            return arrived;
        }

        /// <summary>
        /// Dịch chuyển 1 gói thẳng đích chuẩn cơ chế TĐLT gốc (GameScr.autoPlay: cx/cy -> charMove).
        /// Chỉ bật khi có buff TĐLT (4387 / canAutoPlay) và chưa dính RESET_POINT; tự lùi về TeleportTo an toàn nếu server kéo ngược.
        /// </summary>
        public static bool InstantBlinkTo(int targetX, int targetY, bool snapFloor = false)
        {
            Char me = Me;
            if (!InGame || me == null || me.statusMe == 16) return false;
            long now = Environment.TickCount64;
            if (IsTdltBlinkPaused(now) || IsResetPointSettling(now))
                return TeleportTo(targetX, targetY, snapFloor, maxHopPx: 108);

            int maxW = System.Math.Max(20, TileMap.pxw - 2);
            int maxH = System.Math.Max(20, TileMap.pxh - 2);
            int dstX = System.Math.Clamp(targetX, 2, maxW);
            bool isAir = TileMap.isInAirMap();
            int dstY = (snapFloor && !isAir && TileMap.pxh > 48)
                ? System.Math.Clamp(FindFloorY(dstX, targetY), 2, maxH)
                : System.Math.Clamp(targetY, 2, maxH);

            me.currentMovePoint = null;
            me.endMovePointCommand = null;
            me.cvx = 0;
            me.cvy = 0;
            me.cp1 = 0;
            me.cp2 = 0;
            me.cp3 = 0;
            if (me.cx == dstX && me.cy == dstY)
            {
                SuspendPhysicsFor(850L);
                me.statusMe = 1;
                if (me.cx != me.cxSend || me.cy != me.cySend)
                    Service.gI().charMove();
                return true;
            }
            if (!ActionGate.TryPass(ActionChannel.Move)) return false;

            me.cdir = dstX >= me.cx ? 1 : -1;
            me.cx = dstX;
            me.cy = dstY;
            me.statusMe = 1;
            SuspendPhysicsFor(850L);
            Service.gI().charMove();
            return true;
        }

        public static Npc FindNpc(int templateId)
        {
            if (GameScr.vNpc == null) return null;
            for (int i = 0; i < GameScr.vNpc.size(); i++)
            {
                Npc n = GameScr.vNpc.elementAt(i) as Npc;
                if (n?.template != null && n.template.npcTemplateId == templateId)
                    return n;
            }
            return null;
        }

        public static Npc FindNpcByName(string foldedNeedle)
        {
            if (GameScr.vNpc == null || string.IsNullOrEmpty(foldedNeedle)) return null;
            string needle = ModConfig.Fold(foldedNeedle);
            for (int i = 0; i < GameScr.vNpc.size(); i++)
            {
                Npc n = GameScr.vNpc.elementAt(i) as Npc;
                string name = n?.template?.name;
                if (!string.IsNullOrEmpty(name) && ModConfig.Fold(name).Contains(needle, StringComparison.Ordinal))
                    return n;
            }
            return null;
        }

        public static bool ApproachAndOpenNpc(Npc npc)
        {
            Char me = Me;
            if (!InGame || me == null || npc == null) return false;
            int dist = System.Math.Abs(me.cx - npc.cx) + System.Math.Abs(me.cy - npc.cy);
            if (dist > 60)
            {
                TeleportTo(npc.cx, npc.cy, snapFloor: true);
                return false;
            }
            if (!ActionGate.TryPass(ActionChannel.Npc)) return false;
            me.npcFocus = npc;
            Service.gI().openMenu(npc.template != null ? npc.template.npcTemplateId : npc.npcId);
            return true;
        }

        public static bool ConfirmNpcMenu(short npcId, sbyte select)
        {
            if (!InGame) return false;
            if (!ActionGate.TryPass(ActionChannel.Npc)) return false;
            Service.gI().confirmMenu(npcId, select);
            return true;
        }

        public static string GetCommandText(Command cmd)
        {
            if (cmd == null) return "";
            if (!string.IsNullOrEmpty(cmd.caption)) return cmd.caption;
            return cmd.subCaption != null && cmd.subCaption.Length > 0 ? string.Join(" ", cmd.subCaption) : "";
        }

        public static int FindMenuIndexContains(params string[] foldedHints)
        {
            Menu menu = GameCanvas.menu;
            if (menu == null || !menu.showMenu || menu.menuItems == null || foldedHints == null)
                return -1;

            for (int h = 0; h < foldedHints.Length; h++)
            {
                string needle = ModConfig.Fold(foldedHints[h]);
                if (needle.Length == 0) continue;
                for (int i = 0; i < menu.menuItems.size(); i++)
                {
                    Command cmd = menu.menuItems.elementAt(i) as Command;
                    if (cmd == null) continue;
                    string cap = ModConfig.Fold(GetCommandText(cmd));
                    if (cap.Contains(needle, StringComparison.Ordinal)) return i;
                }
            }
            return -1;
        }

        public static bool SelectMenuContains(params string[] foldedHints)
        {
            int idx = FindMenuIndexContains(foldedHints);
            return idx >= 0 && SelectMenuIndex(idx);
        }

        public static bool SelectMenuIndex(int index)
            => SelectMenuIndexCore(GameCanvas.menu, index, cmd => cmd?.performAction());

        public static bool SelectMenuIndexCore(Menu menu, int index, Action<Command> invokeCmd)
        {
            if (menu == null || !menu.showMenu || menu.menuItems == null) return false;
            if (index < 0 || index >= menu.menuItems.size()) return false;
            if (!ActionGate.TryPass(ActionChannel.Npc)) return false;
            Command cmd = menu.menuItems.elementAt(index) as Command;
            // Đóng menu trước khi gọi performAction() (khớp Menu.doCloseMenu): tránh Menu.startAt() drop menu kế tiếp
            // khi showMenu vẫn true và tránh spam confirmMenu lặp lại cùng 1 menu cũ.
            menu.menuSelectedItem = index;
            menu.showMenu = false;
            InfoDlg.hide();
            if (GameCanvas.panel != null) GameCanvas.panel.cp = null;
            if (GameCanvas.panel2 != null) GameCanvas.panel2.cp = null;
            ChatPopup.currChatPopup = null;
            Char.chatPopup = null;
            invokeCmd?.Invoke(cmd);
            return true;
        }

        public static void CloseMenu()
        {
            Menu menu = GameCanvas.menu;
            if (menu == null || !menu.showMenu) return;
            menu.showMenu = false;
            InfoDlg.hide();
            if (GameCanvas.panel != null) GameCanvas.panel.cp = null;
            if (GameCanvas.panel2 != null) GameCanvas.panel2.cp = null;
            ChatPopup.currChatPopup = null;
            Char.chatPopup = null;
        }

        public static bool RequestZoneList()
        {
            if (!InGame) return false;
            if (!ActionGate.TryPass(ActionChannel.Zone)) return false;
            Service.gI().openUIZone();
            return true;
        }

        public static int PickBestZone(int maxPlayersAllowed = -1, bool excludeCurrent = true)
        {
            GameScr gs = GameScr.gI();
            if (gs?.zones == null || gs.numPlayer == null) return -1;

            int bestZone = -1;
            int bestCount = int.MaxValue;
            int len = System.Math.Min(gs.zones.Length, gs.numPlayer.Length);
            for (int i = 0; i < len; i++)
            {
                int z = gs.zones[i];
                if (excludeCurrent && z == TileMap.zoneID) continue;
                int count = gs.numPlayer[i];
                int cap = (gs.maxPlayer != null && i < gs.maxPlayer.Length) ? gs.maxPlayer[i] : 15;
                if (count >= cap) continue;
                if (maxPlayersAllowed >= 0 && count > maxPlayersAllowed) continue;
                if (count < bestCount) { bestCount = count; bestZone = z; }
            }
            return bestZone;
        }

        public static int PickResyncZone(int currentZone, int bestAvailableZone)
        {
            if (bestAvailableZone >= 0 && bestAvailableZone != currentZone) return bestAvailableZone;
            return currentZone == 0 ? 1 : 0;
        }

        public static bool ChangeZone(int zoneId)
        {
            if (!InGame || zoneId < 0 || zoneId == TileMap.zoneID) return false;
            if (!ActionGate.TryPass(ActionChannel.Zone)) return false;
            Service.gI().requestChangeZone(zoneId, -1);
            return true;
        }

        public static Mob FindNearestAliveMob(int templateId = -1)
        {
            Char me = Me;
            if (me == null || GameScr.vMob == null) return null;
            Mob best = null;
            int bestDist = int.MaxValue;
            for (int i = 0; i < GameScr.vMob.size(); i++)
            {
                Mob m = GameScr.vMob.elementAt(i) as Mob;
                if (m == null || m.isDie || m.hp <= 0 || m.status == 0 || m.status == 1) continue;
                if (templateId >= 0 && m.templateId != templateId) continue;
                int d = System.Math.Abs(me.cx - m.x) + System.Math.Abs(me.cy - m.y);
                if (d < bestDist) { bestDist = d; best = m; }
            }
            return best;
        }

        public static bool PickNearestItem(int maxDistPx = 180)
        {
            Char me = Me;
            if (!InGame || IsDead || me == null || GameScr.vItemMap == null) return false;
            ItemMap best = null;
            int bestDist = int.MaxValue;
            for (int i = 0; i < GameScr.vItemMap.size(); i++)
            {
                ItemMap it = GameScr.vItemMap.elementAt(i) as ItemMap;
                if (it == null) continue;
                if (it.playerId != -1 && it.playerId != me.charID) continue;
                int d = System.Math.Abs(me.cx - it.x) + System.Math.Abs(me.cy - it.y);
                if (d <= maxDistPx && d < bestDist) { bestDist = d; best = it; }
            }
            if (best == null) return false;
            if (!ActionGate.TryPass(ActionChannel.Item)) return false;
            Service.gI().pickItem(best.itemMapID);
            return true;
        }

        public static bool IsSkillReady(Skill s)
        {
            Char me = Me;
            if (s == null || me == null || s.paintCanNotUseSkill) return false;
            if (me.cMP < s.manaUse) return false;
            return mSystem.currentTimeMillis() - s.lastTimeUseThisSkill >= s.coolDown;
        }

        public static bool SelectSkillByTemplate(int skillTemplateId)
        {
            Char me = Me;
            if (me?.vSkill == null) return false;
            for (int i = 0; i < me.vSkill.size(); i++)
            {
                Skill s = me.vSkill.elementAt(i) as Skill;
                if (s?.template != null && s.template.id == skillTemplateId)
                {
                    GameScr.gI().doSelectSkill(s, isShortcut: true);
                    return true;
                }
            }
            return false;
        }

        public static bool AttackMob(Mob mob)
        {
            Char me = Me;
            if (!InGame || IsDead || me == null || mob == null || mob.isDie || mob.hp <= 0) return false;
            if (me.myskill != null && !IsSkillReady(me.myskill)) return false;
            if (!ActionGate.TryPass(ActionChannel.Combat)) return false;

            me.mobFocus = mob;
            var targets = new MyVector();
            targets.addElement(mob);
            Service.gI().sendPlayerAttack(targets, new MyVector(), -1);
            if (me.myskill != null) me.myskill.lastTimeUseThisSkill = mSystem.currentTimeMillis();
            return true;
        }

        public static bool ReviveToHome()
        {
            if (!IsDead) return false;
            if (!ActionGate.TryPass(ActionChannel.Npc)) return false;
            Service.gI().returnTownFromDead();
            return true;
        }

        public static bool SubmitCaptchaAnswer(string code)
            => CaptchaSender.Instance.EnqueueAnswer(code, requireActiveCaptcha: true);
    }
}
