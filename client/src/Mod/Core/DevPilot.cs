using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ModKit;

namespace Mod.Core
{
    /// <summary>
    /// Cổng quan sát và điều khiển trực tiếp dành riêng cho môi trường phát triển (opt-in qua NRO_DEVPILOT_DIR).
    /// Khi biến môi trường không được đặt (bản phát hành), plugin tắt hoàn toàn và không thực hiện bất kỳ I/O nào.
    /// </summary>
    public sealed class DevPilot : ModPluginBase
    {
        public static readonly DevPilot Instance = new DevPilot();

        private Win32Host hostRef;
        private bool enabled;
        private string accountDir = "";
        private string statePath = "";
        private string tracePath = "";
        private string cmdPath = "";
        private string outPath = "";
        private string shotPath = "";

        private long lastStateWriteMs;
        private long lastCmdPollMs;
        private int pktTraceCount;
        private int traceAllRxRemaining;
        private string prevScreen = "";
        private string prevMapSig = "";
        private string prevTaskSig = "";
        private string prevPopup = "";
        private string prevMenuSig = "";
        private string prevDialog = "";

        public override string Name => "Core.DevPilot";
        public bool IsEnabled => enabled;

        public override void OnInit(Win32Host host)
        {
            hostRef = host;
            string root = Environment.GetEnvironmentVariable("NRO_DEVPILOT_DIR");
            if (string.IsNullOrWhiteSpace(root)) root = ModConfig.GetExtra("devDir", "");
            if (string.IsNullOrWhiteSpace(root)) { enabled = false; return; }
            string tag = SanitizeFolderTag(!string.IsNullOrWhiteSpace(ModConfig.AccountId)
                ? ModConfig.AccountId
                : (!string.IsNullOrWhiteSpace(ModConfig.Username) ? ModConfig.Username : "pid_" + Environment.ProcessId));
            accountDir = Path.Combine(root.Trim(), tag);
            try
            {
                Directory.CreateDirectory(accountDir);
                statePath = Path.Combine(accountDir, "state.txt");
                tracePath = Path.Combine(accountDir, "trace.log");
                cmdPath = Path.Combine(accountDir, "cmd.txt");
                outPath = Path.Combine(accountDir, "out.log");
                shotPath = Path.Combine(accountDir, "shot.png");
                enabled = true;
                AppendTrace($"INIT pid={Environment.ProcessId} user={ModConfig.Username} acc={ModConfig.AccountId}");
            }
            catch { enabled = false; }
        }

        public override void OnShutdown() { if (!enabled) return; AppendTrace("SHUTDOWN"); enabled = false; }
        public override void OnDialog(string text) { if (enabled && !string.IsNullOrWhiteSpace(text)) AppendTrace("DLG " + OneLine(text)); }
        public override void OnServerInfo(string text) { if (enabled && !string.IsNullOrWhiteSpace(text)) AppendTrace("INFO " + OneLine(text)); }
        public override void OnMapLoaded(int mapId, int zoneId) { if (enabled) AppendTrace($"MAP_LOAD id={mapId} name={TileMap.mapName ?? ""} zone={zoneId}"); }
        public override void OnDisconnected(bool isMainSession) { if (enabled) AppendTrace($"DISC main={isMainSession} screen={GameCanvas.currentScreen?.GetType().Name ?? "null"}"); }
        public override void OnClientInput(string title, TField[] fields) { if (enabled) AppendTrace($"CLIENT_INPUT title={OneLine(title)} f0={OneLine(fields != null && fields.Length > 0 ? fields[0]?.name : "")}"); }
        public override void OnTransportReceived(short maxTime, sbyte transportType) { if (enabled) AppendTrace($"TRANSPORT maxTime={maxTime} type={transportType} w={GameCanvas.w}"); }

        public void TracePacket(string dir, sbyte cmd, sbyte[] buf, int len)
        {
            if (!enabled || pktTraceCount >= 300) return;
            bool forceAll = traceAllRxRemaining > 0;
            if (!forceAll && GameOps.InGame && cmd != -33 && cmd != -23 && cmd != -24 && cmd != -26 && cmd != -38 && cmd != -7) return;
            if (cmd == -74 || cmd == -67 || cmd == -66 || cmd == -32 || cmd == 66 || cmd == 11) return;
            if (forceAll) traceAllRxRemaining--;
            pktTraceCount++;
            string sub = (len > 0 && buf != null && (cmd == -28 || cmd == -29 || cmd == -30)) ? $" sub={buf[0]}" : "";
            AppendTrace($"{dir} cmd={cmd}{sub} len={len} scr={GameCanvas.currentScreen?.GetType().Name ?? "null"}");
        }

        public override void OnTick(int frameTick, long nowMs)
        {
            if (!enabled) return;

            TrackTransitions();
            if (nowMs - lastCmdPollMs >= 250L)
            {
                lastCmdPollMs = nowMs;
                PollAndExecuteCommands();
            }
            if (nowMs - lastStateWriteMs >= 1500L)
            {
                lastStateWriteMs = nowMs;
                WriteStateSnapshot();
            }
        }

        public static bool TryParseCommandLine(string rawLine, out string verb, out string arg)
        {
            verb = ""; arg = "";
            if (string.IsNullOrWhiteSpace(rawLine)) return false;
            string line = rawLine.Trim();
            if (line.StartsWith("#", StringComparison.Ordinal)) return false;
            int sp = line.IndexOf(' ');
            if (sp < 0) { verb = line.ToLowerInvariant(); return true; }
            verb = line.Substring(0, sp).Trim().ToLowerInvariant();
            arg = line.Substring(sp + 1).Trim();
            return verb.Length > 0;
        }

        private void TrackTransitions()
        {
            string scr = GameCanvas.currentScreen?.GetType().Name ?? "null";
            if (scr != prevScreen) { prevScreen = scr; AppendTrace("SCREEN " + scr); }

            if (GameOps.InGame)
            {
                string mapSig = $"{TileMap.mapID}:{TileMap.zoneID}";
                if (mapSig != prevMapSig)
                {
                    prevMapSig = mapSig;
                    AppendTrace($"WORLD map={TileMap.mapID}({TileMap.mapName ?? ""}) zone={TileMap.zoneID} pos=({GameOps.Me?.cx ?? 0},{GameOps.Me?.cy ?? 0})");
                }
                Task t = GameOps.Me?.taskMaint;
                string taskSig = t == null ? "none" : $"{t.taskId}.{t.index}:{t.count}/{GetTaskTarget(t)}";
                if (taskSig != prevTaskSig)
                {
                    prevTaskSig = taskSig;
                    AppendTrace($"TASK {taskSig} title={JoinLines(t?.names)} sub={GetCurrentSub(t)}");
                }
            }

            string pop = ReadActiveChatPopup();
            if (pop != prevPopup) { prevPopup = pop; if (pop.Length > 0) AppendTrace("POPUP " + pop); }
            string menuSig = ReadActiveMenuSummary();
            if (menuSig != prevMenuSig) { prevMenuSig = menuSig; if (menuSig.Length > 0) AppendTrace("MENU " + menuSig); }
            string dlg = ReadActiveDialogSummary();
            if (dlg != prevDialog) { prevDialog = dlg; if (dlg.Length > 0) AppendTrace("CUR_DLG " + dlg); }
        }

        private void PollAndExecuteCommands()
        {
            if (!File.Exists(cmdPath)) return;
            string[] lines;
            try
            {
                lines = File.ReadAllLines(cmdPath, Encoding.UTF8);
                bool hasEnd = false;
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    string t = lines[i].Trim();
                    if (t.Length == 0) continue;
                    hasEnd = string.Equals(t, "end", StringComparison.OrdinalIgnoreCase);
                    break;
                }
                if (!hasEnd) return;
                File.Delete(cmdPath);
            }
            catch
            {
                return;
            }

            var sb = new StringBuilder(256);
            string ts = DateTime.Now.ToString("HH:mm:ss.fff");
            for (int i = 0; i < lines.Length; i++)
            {
                if (!TryParseCommandLine(lines[i], out string verb, out string arg)) continue;
                if (verb == "end") break;
                string res = ExecuteOne(verb, arg);
                sb.Append(ts).Append(" [").Append(verb);
                if (arg.Length > 0) sb.Append(' ').Append(arg);
                sb.Append("] => ").AppendLine(res);
                AppendTrace($"CMD {verb} {arg} => {res}");
            }
            if (sb.Length > 0)
            {
                try { File.AppendAllText(outPath, sb.ToString(), new UTF8Encoding(false)); } catch { }
            }
            WriteStateSnapshot();
        }

        private string ExecuteOne(string verb, string arg)
        {
            try
            {
                switch (verb)
                {
                    case "state": return "snapshot updated";
                    case "shot":
                    {
                        string dst = string.IsNullOrWhiteSpace(arg) ? shotPath : Path.Combine(accountDir, Path.GetFileName(arg));
                        if (hostRef == null) return "no host";
                        hostRef.SaveShot(dst);
                        return File.Exists(dst) ? "saved " + dst : "shot skipped (hidden/inactive)";
                    }
                    case "goto":
                        if (!int.TryParse(arg, out int mapId)) return "bad mapId";
                        MapRouter.Instance.GoTo(mapId);
                        return "routing -> " + mapId;
                    case "stop": MapRouter.Instance.Cancel(); return "router stopped";
                    case "move":
                    {
                        string[] p = arg.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length < 2 || !int.TryParse(p[0], out int mx) || !int.TryParse(p[1], out int my)) return "usage: move x y";
                        return $"move({mx},{my})={GameOps.MoveToward(mx, my, exact: true)}";
                    }
                    case "walk":
                    {
                        string[] wp = arg.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                        if (wp.Length < 2 || !int.TryParse(wp[0], out int wx) || !int.TryParse(wp[1], out int wy)) return "usage: walk x y";
                        Char m = GameOps.Me;
                        if (m == null) return "no char";
                        traceAllRxRemaining = 20;
                        m.currentMovePoint = new MovePoint(wx, wy);
                        m.cdir = wx >= m.cx ? 1 : -1;
                        return $"walk({wx},{wy})";
                    }
                    case "npc":
                    {
                        if (!int.TryParse(arg, out int npcId)) return "bad npcId";
                        Npc n = GameOps.FindNpc(npcId);
                        return n == null ? "npc not found: " + npcId : "npc=" + GameOps.ApproachAndOpenNpc(n);
                    }
                    case "menu": return int.TryParse(arg, out int idx) ? "menu=" + GameOps.SelectMenuIndex(idx) : "bad index";
                    case "menutext": return "menutext=" + GameOps.SelectMenuContains(arg);
                    case "popup": return AdvancePopup();
                    case "dlg": return ConfirmDialog();
                    case "zone": return int.TryParse(arg, out int zid) ? "zone=" + GameOps.ChangeZone(zid) : "bad zoneId";
                    case "zonelist": return "zonelist=" + GameOps.RequestZoneList();
                    case "use": return int.TryParse(arg, out int bi) ? "use=" + GameOps.UseBagItem(bi) : "bad bagIdx";
                    case "pause": ModHost.SetPaused(true); return "paused";
                    case "resume": ModHost.SetPaused(false); return "resumed";
                    case "chat": return "chat=" + ModHost.OnChatCommand(arg);
                    case "unlock": Char.ischangingMap = false; Char.isLockKey = false; InfoDlg.hide(); return "unlocked";
                    case "quit": hostRef?.RequestQuit(); return "quit requested";
                    default: return "unknown verb: " + verb;
                }
            }
            catch (Exception ex) { return "ERR " + ex.GetType().Name + ": " + ex.Message; }
        }

        private static string AdvancePopup()
        {
            ChatPopup cp = ChatPopup.serverChatPopUp ?? ChatPopup.currChatPopup;
            if (cp == null) return "no popup";
            ChatPopup.performDelay = 0;
            if (cp.cmdNextLine != null) cp.cmdNextLine.performAction();
            else if (cp.cmdMsg2 != null) cp.cmdMsg2.performAction();
            else if (cp.cmdMsg1 != null && cp.cmdMsg1.idAction != 1000) cp.cmdMsg1.performAction();
            else { ChatPopup.currChatPopup = null; ChatPopup.serverChatPopUp = null; Char.isLockKey = false; }
            return "popup advanced";
        }

        private static string ConfirmDialog()
        {
            if (GameCanvas.currentDialog == null) return "no dialog";
            if (GameCanvas.currentDialog.center != null) GameCanvas.currentDialog.center.performAction();
            else if (GameCanvas.currentDialog.left != null) GameCanvas.currentDialog.left.performAction();
            else GameCanvas.endDlg();
            return "dialog confirmed";
        }

        private void WriteStateSnapshot()
        {
            var sb = new StringBuilder(2048);
            Char me = GameOps.Me;
            bool inGame = GameOps.InGame && me != null;

            sb.AppendLine($"TIME={DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} PID={Environment.ProcessId} USER={ModConfig.Username} ACC={ModConfig.AccountId}");
            sb.AppendLine($"SCREEN={GameCanvas.currentScreen?.GetType().Name ?? "null"} INGAME={inGame} CONN={Session_ME.gI().isConnected()} HS={Session_ME.HandshakeComplete} HOST={Session_ME.ConnectedHost}:{Session_ME.ConnectedPort} CONN2={Session_ME2.gI().isConnected()} PHASE={SessionGuard.Instance.Phase} REASON={SessionGuard.Instance.LastReason}");
            sb.AppendLine($"HUD={ModHost.HudStatus} ROUTER_BUSY={MapRouter.Instance.IsBusy} ROUTER_DST={MapRouter.Instance.TargetMapId} PAUSED={ModConfig.Paused}");
            sb.AppendLine($"DIALOG={ReadActiveDialogSummary()} INFODLG={InfoDlg.isShow}");
            sb.AppendLine($"POPUP={ReadActiveChatPopup()}");
            sb.AppendLine($"MENU={ReadActiveMenuSummary()}");
            sb.AppendLine($"PANEL show={GameCanvas.panel?.isShow == true} type={GameCanvas.panel?.type ?? -1} tab={GameCanvas.panel?.currentTabIndex ?? -1}");

            if (inGame)
            {
                sb.AppendLine($"CHAR name={me.cName} gender={me.cgender} power={me.cPower} tn={me.cTiemNang} hp={me.cHP}/{me.cHPFull} mp={me.cMP}/{me.cMPFull} stam={me.cStamina}/{me.cMaxStamina} xu={me.xu} luong={me.luong} lock={me.luongKhoa} status={me.statusMe} pos=({me.cx},{me.cy}) send=({me.cxSend},{me.cySend}) chg={Char.ischangingMap} tele={me.isTeleport} plane={me.isUsePlane} lkey={Char.isLockKey} clan={me.clan?.name ?? ""}");
                sb.AppendLine($"MAP id={TileMap.mapID} name={TileMap.mapName ?? ""} zone={TileMap.zoneID} size={TileMap.pxw}x{TileMap.pxh}");
                Task t = me.taskMaint;
                if (t != null)
                {
                    sb.AppendLine($"TASK id={t.taskId} idx={t.index} prog={t.count}/{GetTaskTarget(t)} title={JoinLines(t.names)} sub={GetCurrentSub(t)}");
                    if (t.subNames != null)
                    {
                        for (int i = 0; i < t.subNames.Length; i++)
                            sb.AppendLine($"  STEP[{i}]={(i == t.index ? "*" : " ")}{OneLine(t.subNames[i])}");
                    }
                }
                AppendNpcs(sb);
                AppendMobs(sb);
                AppendWaypoints(sb);
                AppendGroundItems(sb);
                AppendBagAndBody(sb, me);
            }

            try
            {
                string tmp = statePath + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                File.Move(tmp, statePath, true);
            }
            catch { }
        }

        private static void AppendNpcs(StringBuilder sb)
        {
            if (GameScr.vNpc == null || GameScr.vNpc.size() == 0) return;
            sb.Append("NPCS:");
            for (int i = 0; i < GameScr.vNpc.size(); i++)
            {
                if (GameScr.vNpc.elementAt(i) is Npc n)
                    sb.Append($" [{n.template?.npcTemplateId ?? -1}:{OneLine(n.template?.name)}@({n.cx},{n.cy}) st={n.statusMe}]");
            }
            sb.AppendLine();
        }

        private static void AppendMobs(StringBuilder sb)
        {
            if (GameScr.vMob == null || GameScr.vMob.size() == 0) return;
            sb.Append("MOBS:");
            int shown = 0;
            for (int i = 0; i < GameScr.vMob.size() && shown < 16; i++)
            {
                if (GameScr.vMob.elementAt(i) is Mob m)
                {
                    string mName = (Mob.arrMobTemplate != null && m.templateId >= 0 && m.templateId < Mob.arrMobTemplate.Length)
                        ? Mob.arrMobTemplate[m.templateId]?.name : "";
                    sb.Append($" [#{m.mobId} tpl={m.templateId}({OneLine(mName)}) hp={m.hp}/{m.maxHp} die={m.isDie} @({m.x},{m.y})]");
                    shown++;
                }
            }
            sb.AppendLine();
        }

        private static void AppendWaypoints(StringBuilder sb)
        {
            if (TileMap.vGo == null || TileMap.vGo.size() == 0) return;
            sb.Append("PORTALS:");
            for (int i = 0; i < TileMap.vGo.size(); i++)
            {
                if (TileMap.vGo.elementAt(i) is Waypoint w)
                {
                    string wName = w.popup?.says != null ? JoinLines(w.popup.says) : "";
                    sb.Append($" [{wName} ({w.minX},{w.minY})-({w.maxX},{w.maxY}) enter={w.isEnter} off={w.isOffline}]");
                }
            }
            sb.AppendLine();
        }

        private static void AppendGroundItems(StringBuilder sb)
        {
            if (GameScr.vItemMap == null || GameScr.vItemMap.size() == 0) return;
            sb.Append("GROUND:");
            for (int i = 0; i < GameScr.vItemMap.size() && i < 16; i++)
            {
                if (GameScr.vItemMap.elementAt(i) is ItemMap im)
                    sb.Append($" [id={im.itemMapID} tpl={im.template?.id ?? -1}({OneLine(im.template?.name)}) @({im.x},{im.y}) owner={im.playerId}]");
            }
            sb.AppendLine();
        }

        private static void AppendBagAndBody(StringBuilder sb, Char me)
        {
            if (me.arrItemBody != null)
            {
                sb.Append("BODY:");
                for (int i = 0; i < me.arrItemBody.Length; i++)
                    if (me.arrItemBody[i]?.template != null)
                        sb.Append($" [{i}:{me.arrItemBody[i].template.id}({OneLine(me.arrItemBody[i].template.name)})]");
                sb.AppendLine();
            }
            if (me.arrItemBag != null)
            {
                sb.Append("BAG:");
                for (int i = 0; i < me.arrItemBag.Length; i++)
                    if (me.arrItemBag[i]?.template != null)
                        sb.Append($" [{i}:{me.arrItemBag[i].template.id}({OneLine(me.arrItemBag[i].template.name)})x{me.arrItemBag[i].quantity}]");
                sb.AppendLine();
            }
        }

        private void AppendTrace(string line)
        {
            if (string.IsNullOrEmpty(tracePath)) return;
            try
            {
                File.AppendAllText(tracePath, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}", new UTF8Encoding(false));
            }
            catch { }
        }

        private static int GetTaskTarget(Task t)
            => t?.counts != null && t.index >= 0 && t.index < t.counts.Length ? t.counts[t.index] : 0;

        private static string GetCurrentSub(Task t)
            => t?.subNames != null && t.index >= 0 && t.index < t.subNames.Length ? OneLine(t.subNames[t.index]) : "";

        private static string ReadActiveChatPopup()
        {
            ChatPopup cp = ChatPopup.serverChatPopUp ?? ChatPopup.currChatPopup;
            if (cp?.says == null || cp.says.Length == 0) return "";
            return JoinLines(cp.says);
        }

        private static string ReadActiveMenuSummary()
        {
            if (GameCanvas.menu == null || !GameCanvas.menu.showMenu || GameCanvas.menu.menuItems == null) return "";
            var sb = new StringBuilder(128);
            for (int i = 0; i < GameCanvas.menu.menuItems.size(); i++)
            {
                if (GameCanvas.menu.menuItems.elementAt(i) is Command c)
                {
                    if (sb.Length > 0) sb.Append(" | ");
                    string cap = !string.IsNullOrEmpty(c.caption) ? c.caption : JoinLines(c.subCaption);
                    sb.Append(i).Append(':').Append(OneLine(cap));
                }
            }
            return sb.ToString();
        }

        private static string ReadActiveDialogSummary()
        {
            if (GameCanvas.currentDialog == null) return "";
            string type = GameCanvas.currentDialog.GetType().Name;
            string info = "";
            if (GameCanvas.currentDialog == GameCanvas.msgdlg && GameCanvas.msgdlg?.info != null)
                info = JoinLines(GameCanvas.msgdlg.info);
            return string.IsNullOrEmpty(info) ? type : $"{type}: {info}";
        }

        private static string JoinLines(string[] arr)
        {
            if (arr == null || arr.Length == 0) return "";
            var sb = new StringBuilder(64);
            for (int i = 0; i < arr.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(arr[i])) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(OneLine(arr[i]));
            }
            return sb.ToString();
        }

        private static string OneLine(string s)
            => string.IsNullOrEmpty(s) ? "" : s.Replace('\r', ' ').Replace('\n', ' ').Trim();

        private static string SanitizeFolderTag(string raw)
        {
            var sb = new StringBuilder(32);
            foreach (char c in raw ?? "acc")
                sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
            return sb.Length > 0 ? sb.ToString() : "acc";
        }
    }
}
