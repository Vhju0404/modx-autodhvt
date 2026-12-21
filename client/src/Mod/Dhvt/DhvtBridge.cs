using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using Mod.Core;
using ModKit;

namespace Mod.Dhvt
{
    public sealed class DhvtBridge
    {
        private const string BrandTitle = "MOD X";
        private const string BrandTeam = "H TEAM";
        private const string BrandKey = "HX9#2026!HTEAM@MODX";

        private readonly object _writeLock = new object();
        private readonly ConcurrentQueue<string> _incoming = new ConcurrentQueue<string>();
        private volatile bool _running;
        private volatile bool _connected;
        private TcpClient _client;
        private StreamWriter _writer;
        private Thread _worker;
        private long _lastTelemMs;

        public bool IsConnected => _connected;

        public static string ComputeSessionSig(string accountId)
        {
            string s = BrandTitle + ":" + BrandTeam + ":" + BrandKey + ":DHVT:" + (accountId ?? "").Trim();
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < s.Length; i++)
            {
                h ^= (byte)s[i];
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }

        public void Start()
        {
            if (_running || ModConfig.IpcPort <= 0) return;
            _running = true;
            _worker = new Thread(NetLoop) { IsBackground = true, Name = "DhvtBridge" };
            _worker.Start();
        }

        public void Stop()
        {
            _running = false;
            CloseConn();
        }

        private void CloseConn()
        {
            _connected = false;
            lock (_writeLock)
            {
                try { _writer?.Dispose(); } catch { }
                _writer = null;
                try { _client?.Close(); } catch { }
                _client = null;
            }
        }

        private void NetLoop()
        {
            while (_running)
            {
                try
                {
                    var cli = new TcpClient { NoDelay = true };
                    cli.Connect("127.0.0.1", ModConfig.IpcPort);
                    var ns = cli.GetStream();
                    var w = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true };
                    var r = new StreamReader(ns, Encoding.UTF8);

                    lock (_writeLock) { _client = cli; _writer = w; _connected = true; }
                    SendHello();

                    while (_running && cli.Connected)
                    {
                        string line = r.ReadLine();
                        if (line == null) break;
                        if (line.Length > 0) _incoming.Enqueue(line);
                    }
                }
                catch { }
                finally { CloseConn(); }

                for (int i = 0; i < 20 && _running; i++) Thread.Sleep(100);
            }
        }

        private void SendLine(string json)
        {
            if (!_connected || string.IsNullOrEmpty(json)) return;
            lock (_writeLock)
            {
                if (!_connected || _writer == null) return;
                try { _writer.WriteLine(json); }
                catch { _connected = false; }
            }
        }

        private void SendHello()
        {
            string accId = ModConfig.AccountId ?? "";
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "hello");
                w.WriteString("account_id", accId);
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteNumber("pid", Process.GetCurrentProcess().Id);
                w.WriteString("sig", ComputeSessionSig(accId));
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendEvent(string kind, string message)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "event");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteString("kind", kind ?? "log");
                w.WriteString("message", message ?? "");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendCaptcha(string reqId, byte[] pngBytes, string hint)
        {
            if (pngBytes == null || pngBytes.Length == 0) return;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "captcha_request");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteString("request_id", reqId ?? "");
                w.WriteString("image_b64", Convert.ToBase64String(pngBytes));
                w.WriteString("hint", hint ?? "");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendDhvtEvent(string kind, string slot, int tournamentType, int round, int wins, int losses, string message)
        {
            Char me = GameOps.Me;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "dhvt_event");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteNumber("char_id", me?.charID ?? 0);
                w.WriteString("char_name", me?.cName ?? "");
                w.WriteString("kind", kind ?? "");
                w.WriteString("slot", slot ?? "");
                w.WriteNumber("tournament_type", tournamentType);
                w.WriteNumber("round", round);
                w.WriteNumber("wins", wins);
                w.WriteNumber("losses", losses);
                w.WriteString("message", message ?? "");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendAccountDone(string reason, int wins, int losses, int rounds, string message)
        {
            Char me = GameOps.Me;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "account_done");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteNumber("char_id", me?.charID ?? 0);
                w.WriteString("char_name", me?.cName ?? "");
                w.WriteNumber("wins", wins);
                w.WriteNumber("losses", losses);
                w.WriteNumber("rounds", rounds);
                w.WriteString("reason", reason ?? "");
                w.WriteString("message", message ?? "");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void MaybeSendTelemetry(long nowMs, DhvtEngine eng)
        {
            if (!_connected || nowMs - _lastTelemMs < 900L) return;
            _lastTelemMs = nowMs;

            Char me = GameOps.Me;
            Task t = me?.taskMaint;
            string taskSub = (t?.subNames != null && t.index >= 0 && t.index < t.subNames.Length) ? (t.subNames[t.index] ?? "") : "";

            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "telemetry");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteNumber("char_id", me?.charID ?? 0);
                w.WriteString("char_name", me?.cName ?? "");
                w.WriteNumber("gender", me?.cgender ?? 0);
                w.WriteNumber("power", me?.cPower ?? 0);
                w.WriteNumber("gold", me?.xu ?? 0);
                w.WriteNumber("map_id", TileMap.mapID);
                w.WriteString("map_name", TileMap.mapName ?? "");
                w.WriteNumber("zone_id", TileMap.zoneID);
                w.WriteNumber("cx", me?.cx ?? 0);
                w.WriteNumber("cy", me?.cy ?? 0);
                w.WriteNumber("hp", me?.cHP ?? 0);
                w.WriteNumber("hp_max", me?.cHPFull ?? 0);
                w.WriteNumber("mp", me?.cMP ?? 0);
                w.WriteNumber("mp_max", me?.cMPFull ?? 0);
                w.WriteNumber("task_id", t?.taskId ?? 0);
                w.WriteNumber("task_index", t?.index ?? 0);
                w.WriteNumber("task_count", t?.count ?? 0);
                w.WriteString("task_sub", taskSub);
                w.WriteString("dhvt_role", eng.Role);
                w.WriteNumber("tournament_type", eng.TournamentType);
                w.WriteString("registered_slot", eng.RegisteredSlot);
                w.WriteNumber("round", eng.CurrentRound);
                w.WriteNumber("wins", eng.Wins);
                w.WriteNumber("losses", eng.Losses);
                w.WriteBoolean("champion_today", eng.IsChampionToday);
                w.WriteBoolean("in_ring", eng.InRing);
                w.WriteString("fsm_state", eng.StateName);
                w.WriteString("status_text", eng.StatusText);
                w.WriteBoolean("paused", ModConfig.Paused);
                w.WriteBoolean("black_screen", EcoRender.Mode == EcoMode.Blackout);
                w.WriteString("active_proxy", MaskProxyLabel(ModConfig.ProxySpec));
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void DrainCommands(Action<string, JsonElement> onCommand)
        {
            int count = 0;
            while (count < 16 && _incoming.TryDequeue(out string line))
            {
                count++;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    string cmd = root.TryGetProperty("cmd", out var cp) ? (cp.GetString() ?? "") : "";
                    JsonElement data = root.TryGetProperty("data", out var dp) ? dp : default;
                    if (!string.IsNullOrEmpty(cmd)) onCommand?.Invoke(cmd, data);
                }
                catch { }
            }
        }

        private static string MaskProxyLabel(string spec)
        {
            if (string.IsNullOrWhiteSpace(spec)) return "Mạng gốc";
            string raw = spec.Trim();
            int schemeIdx = raw.IndexOf("://", StringComparison.Ordinal);
            if (schemeIdx >= 0) raw = raw.Substring(schemeIdx + 3);
            int atIdx = raw.LastIndexOf('@');
            if (atIdx < 0) return raw;
            string hostPort = raw.Substring(atIdx + 1);
            string auth = raw.Substring(0, atIdx);
            int sessIdx = auth.IndexOf("-session-", StringComparison.OrdinalIgnoreCase);
            if (sessIdx >= 0)
            {
                string tail = auth.Substring(sessIdx + 9);
                int end = tail.IndexOfAny(new[] { '-', ':', '@' });
                string tok = end > 0 ? tail.Substring(0, end) : tail;
                if (tok.Length > 4) tok = tok.Substring(tok.Length - 4);
                return $"{hostPort} [s:{tok}]";
            }
            return hostPort;
        }
    }
}
