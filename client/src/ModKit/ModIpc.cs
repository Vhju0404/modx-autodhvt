using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace ModKit
{
    /// <summary>
    /// Cầu nối TCP NDJSON (127.0.0.1) NativeAOT-safe giữa Client và QLTK (Go / Java / C#).
    /// Áp dụng cận trên cứng cho khung dòng, hàng đợi và lệnh/tick; hỗ trợ cmd_ack, serverIndex và captcha bridge.
    /// </summary>
    public static class ModIpc
    {
        private const int MaxOutbound = 256;
        private const int MaxInbound = 256;
        private const int MaxLineChars = 16384;
        private const int MaxCommandsPerTick = 16;
        private const int MaxCaptchaBytes = 65536;

        private static readonly ConcurrentQueue<string> Outbound = new ConcurrentQueue<string>();
        private static readonly ConcurrentQueue<Dictionary<string, string>> Inbound = new ConcurrentQueue<Dictionary<string, string>>();
        private static volatile bool running;
        private static Thread worker;
        private static long lastStateAt;

        public static void Start()
        {
            if (running || ModConfig.IpcPort <= 0) return;
            running = true;
            worker = new Thread(WorkerLoop) { IsBackground = true, Name = "ModIpc" };
            worker.Start();
        }

        public static void Stop()
        {
            running = false;
            try { worker?.Join(300); } catch { }
            worker = null;
            while (Outbound.TryDequeue(out _)) { }
            while (Inbound.TryDequeue(out _)) { }
        }

        public static void SendEvent(string type, Action<Utf8JsonWriter> writeFields = null)
        {
            if (ModConfig.IpcPort <= 0 || string.IsNullOrEmpty(type)) return;
            if (Outbound.Count >= MaxOutbound) Outbound.TryDequeue(out _);
            using var ms = new MemoryStream(256);
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("accountId", ModConfig.AccountId ?? "");
                w.WriteString("type", type);
                writeFields?.Invoke(w);
                w.WriteEndObject();
            }
            Outbound.Enqueue(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public static void Log(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            CrashDiagnostics.Mark("mod " + message);
            SendEvent("log", w => w.WriteString("msg", message));
        }

        public static void EmitSignal(string code, string detail = "")
        {
            if (string.IsNullOrEmpty(code)) return;
            CrashDiagnostics.Mark("signal " + code + (string.IsNullOrEmpty(detail) ? "" : " " + detail));
            SendEvent("event", w =>
            {
                w.WriteString("code", code);
                w.WriteString("detail", detail ?? "");
            });
        }

        public static void EmitCaptcha(byte[] pngBytes, string challenge)
        {
            if (ModConfig.IpcPort <= 0) return;
            string b64 = (pngBytes != null && pngBytes.Length > 0 && pngBytes.Length <= MaxCaptchaBytes)
                ? Convert.ToBase64String(pngBytes)
                : "";
            SendEvent("captcha", w =>
            {
                w.WriteString("challenge", challenge ?? "");
                w.WriteNumber("imageBytes", pngBytes?.Length ?? 0);
                w.WriteString("imageBase64", b64);
            });
        }

        public static void SendCmdAck(string reqId, string cmd, bool ok, string err = "")
        {
            if (ModConfig.IpcPort <= 0) return;
            if (string.IsNullOrEmpty(reqId) && ok) return;
            SendEvent("cmd_ack", w =>
            {
                w.WriteString("reqId", reqId ?? "");
                w.WriteString("cmd", cmd ?? "");
                w.WriteBoolean("ok", ok);
                if (!string.IsNullOrEmpty(err)) w.WriteString("err", err);
            });
        }

        public static void MaybeSendTelemetry(long nowMs, string status)
        {
            if (ModConfig.IpcPort <= 0 || nowMs - lastStateAt < 1000) return;
            lastStateAt = nowMs;

            Char me = Char.myCharz();
            bool inGame = GameCanvas.currentScreen == GameScr.instance && me != null && !string.IsNullOrEmpty(me.cName);
            int tid = inGame && me.taskMaint != null ? me.taskMaint.taskId : -1;
            int tidx = inGame && me.taskMaint != null ? me.taskMaint.index : 0;
            int svIdx = ModConfig.ServerIndex >= 0 ? ModConfig.ServerIndex : ServerListScreen.ipSelect;

            SendEvent("state", w =>
            {
                w.WriteBoolean("inGame", inGame);
                w.WriteBoolean("visible", PresentationState.Active);
                w.WriteBoolean("paused", ModConfig.Paused);
                w.WriteNumber("serverIndex", svIdx);
                w.WriteString("ecoMode", EcoRender.Mode.ToString());
                w.WriteString("leaseOwner", ControlLease.CurrentOwner);
                w.WriteBoolean("captcha", GameScr.instance != null && GameScr.instance.mobCapcha != null);
                w.WriteString("charName", inGame ? (me.cName ?? "") : "");
                w.WriteNumber("planet", inGame ? me.cgender : -1);
                w.WriteNumber("taskId", tid);
                w.WriteNumber("taskIndex", tidx);
                w.WriteNumber("power", inGame ? me.cPower : 0);
                w.WriteNumber("tiemNang", inGame ? me.cTiemNang : 0);
                w.WriteNumber("hp", inGame ? me.cHP : 0);
                w.WriteNumber("hpMax", inGame ? me.cHPFull : 0);
                w.WriteNumber("mp", inGame ? me.cMP : 0);
                w.WriteNumber("mpMax", inGame ? me.cMPFull : 0);
                w.WriteNumber("gold", inGame ? me.xu : 0);
                w.WriteNumber("mapId", inGame ? TileMap.mapID : -1);
                w.WriteString("mapName", inGame ? (TileMap.mapName ?? "") : "");
                w.WriteNumber("zoneId", inGame ? TileMap.zoneID : -1);
                w.WriteString("status", status ?? "");
            });
        }

        public static void PumpCommands(Win32Host host)
        {
            int processed = 0;
            while (processed < MaxCommandsPerTick && Inbound.TryDequeue(out var kv))
            {
                processed++;
                if (!kv.TryGetValue("type", out string type) || string.IsNullOrEmpty(type)) continue;
                kv.TryGetValue("reqId", out string reqId);
                bool ok = true;
                string err = "";

                switch (type)
                {
                    case "show":
                        host?.ToggleWindowVisible(true);
                        break;
                    case "hide":
                        host?.ToggleWindowVisible(false);
                        break;
                    case "resize":
                        if (kv.TryGetValue("width", out string ws) && kv.TryGetValue("height", out string hs))
                            host?.ResizeWindow(ModConfig.ParseInt(ws, 480), ModConfig.ParseInt(hs, 320));
                        else { ok = false; err = "missing width/height"; }
                        break;
                    case "stop":
                        host?.RequestQuit();
                        break;
                    case "pause":
                        ModHost.SetPaused(true);
                        break;
                    case "resume":
                        ModHost.SetPaused(false);
                        break;
                    case "eco":
                        if (kv.TryGetValue("mode", out string em) && !string.IsNullOrWhiteSpace(em))
                            EcoRender.Apply(EcoRender.Parse(em, EcoRender.Mode));
                        else { ok = false; err = "missing eco mode"; }
                        break;
                    case "cmd":
                        if (kv.TryGetValue("text", out string cmdText) && !string.IsNullOrWhiteSpace(cmdText))
                        {
                            ok = ModHost.OnChatCommand(cmdText);
                            if (!ok) err = "unknown command: " + cmdText;
                        }
                        else { ok = false; err = "empty cmd text"; }
                        break;
                    case "captcha_answer":
                        if (kv.TryGetValue("code", out string code) && !string.IsNullOrWhiteSpace(code))
                        {
                            ok = ModHost.SubmitCaptchaAnswer(code);
                            if (!ok) err = "captcha answer rejected or no active captcha";
                        }
                        else { ok = false; err = "empty captcha code"; }
                        break;
                    case "relog":
                        ModHost.RequestManualRelog();
                        break;
                    case "config":
                        ModConfig.ApplyPatch(kv);
                        GameCanvas.lowGraphic = ModConfig.LowGraphic;
                        ModHost.DispatchIpcCommand(type, kv);
                        break;
                    default:
                        ModHost.DispatchIpcCommand(type, kv);
                        break;
                }
                SendCmdAck(reqId, type, ok, err);
            }
        }

        private static void WorkerLoop()
        {
            while (running)
            {
                TcpClient client = null;
                try
                {
                    client = new TcpClient { NoDelay = true };
                    client.Connect("127.0.0.1", ModConfig.IpcPort);
                    using NetworkStream stream = client.GetStream();
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                    using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);

                    SendEvent("hello", w =>
                    {
                        w.WriteNumber("pid", Environment.ProcessId);
                        w.WriteNumber("serverIndex", ModConfig.ServerIndex);
                    });

                    Thread readThread = new Thread(() =>
                    {
                        try
                        {
                            while (running)
                            {
                                string line = ReadBoundedLine(reader, MaxLineChars, out bool eof);
                                if (eof) break;
                                if (line == null) continue;
                                var parsed = ParseFlatJsonObject(line);
                                if (parsed != null)
                                {
                                    if (Inbound.Count >= MaxInbound) Inbound.TryDequeue(out _);
                                    Inbound.Enqueue(parsed);
                                }
                            }
                        }
                        catch { }
                    }) { IsBackground = true, Name = "ModIpcRead" };
                    readThread.Start();

                    while (running && client.Connected && readThread.IsAlive)
                    {
                        bool sent = false;
                        while (Outbound.TryDequeue(out string msg))
                        {
                            writer.WriteLine(msg);
                            sent = true;
                        }
                        if (!sent) Thread.Sleep(40);
                    }
                }
                catch { }
                finally
                {
                    try { client?.Close(); } catch { }
                }
                if (running) Thread.Sleep(1000);
            }
        }

        /// <summary>Đọc 1 dòng có giới hạn cứng chống tràn bộ nhớ; dòng quá dài bị bỏ qua sạch tới ký tự '\n'.</summary>
        internal static string ReadBoundedLine(StreamReader reader, int maxChars, out bool eof)
        {
            eof = false;
            var sb = new StringBuilder(128);
            bool overflow = false;
            int ch;
            while ((ch = reader.Read()) != -1)
            {
                if (ch == '\n') return overflow ? null : sb.ToString();
                if (ch == '\r') continue;
                if (!overflow)
                {
                    if (sb.Length < maxChars) sb.Append((char)ch);
                    else overflow = true;
                }
            }
            eof = sb.Length == 0 && !overflow;
            return overflow || sb.Length == 0 ? null : sb.ToString();
        }

        internal static Dictionary<string, string> ParseFlatJsonObject(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.Length > MaxLineChars) return null;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                {
                    map[p.Name] = p.Value.ValueKind switch
                    {
                        JsonValueKind.String => p.Value.GetString() ?? "",
                        JsonValueKind.True => "1",
                        JsonValueKind.False => "0",
                        JsonValueKind.Number => p.Value.GetRawText(),
                        _ => ""
                    };
                }
                return map;
            }
            catch { return null; }
        }
    }
}
