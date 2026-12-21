using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ModKit
{
    public readonly struct ServerEntry
    {
        public readonly string Id;
        public readonly string Name;
        public readonly string Host;
        public readonly int Port;
        public readonly sbyte Language;

        public ServerEntry(string id, string name, string host, int port, sbyte language = 0)
        {
            Id = id;
            Name = name;
            Host = host;
            Port = port;
            Language = language;
        }
    }

    /// <summary>
    /// Cấu hình runtime cho client nền: hỗ trợ --stdin-launch (JSON không lộ mật khẩu trên CLI)
    /// và tham số CLI cho debug tay, kèm bảng 21 server chính thức và khóa mở rộng Extra cho từng mod.
    /// </summary>
    public static class ModConfig
    {
        public static readonly ServerEntry[] Servers = new ServerEntry[]
        {
            new ServerEntry("sv1", "Vũ trụ 1", "dragon1.teamobi.com", 14445, 0),
            new ServerEntry("sv2", "Vũ trụ 2", "dragon2.teamobi.com", 14445, 0),
            new ServerEntry("sv3", "Vũ trụ 3", "dragon3.teamobi.com", 14445, 0),
            new ServerEntry("sv4", "Vũ trụ 4", "dragon4.teamobi.com", 14445, 0),
            new ServerEntry("sv5", "Vũ trụ 5", "dragon5.teamobi.com", 14445, 0),
            new ServerEntry("sv6", "Vũ trụ 6", "dragon6.teamobi.com", 14445, 0),
            new ServerEntry("sv7", "Vũ trụ 7", "dragon7.teamobi.com", 14445, 0),
            new ServerEntry("sv8", "Vũ trụ 8", "dragon10.teamobi.com", 14446, 0),
            new ServerEntry("sv9", "Vũ trụ 9", "dragon10.teamobi.com", 14447, 0),
            new ServerEntry("sv10", "Vũ trụ 10", "dragon10.teamobi.com", 14445, 0),
            new ServerEntry("sv11", "Vũ trụ 11", "dragon11.teamobi.com", 14445, 0),
            new ServerEntry("sv12", "Vũ trụ 12", "dragon12.teamobi.com", 14445, 0),
            new ServerEntry("sv13", "Vũ trụ 13", "dragon13.teamobi.com", 14446, 0),
            new ServerEntry("sv14", "Vũ trụ 14", "dragon14.teamobi.com", 18001, 0),
            new ServerEntry("sv15", "Vũ trụ 15", "dragon15.teamobi.com", 14445, 0),
            new ServerEntry("super1", "Super 1", "dragon11.teamobi.com", 14446, 0),
            new ServerEntry("super2", "Super 2", "dragonsuper.teamobi.com", 17001, 0),
            new ServerEntry("super3", "Super 3", "dragonsuper3.teamobi.com", 17001, 0),
            new ServerEntry("vip2", "VIP 2", "dragon11.teamobi.com", 18001, 0),
            new ServerEntry("u1", "Universe 1", "dragon.indonaga.com", 14445, 1),
            new ServerEntry("naga", "Naga", "dragon.indonaga.com", 14446, 2),
        };

        // Trạng thái quản lý từ QLTK (khi bật: RMS per-account giữ trong RAM, không đè shared-cache)
        public static volatile bool ManagedMode = false;
        public static string AccountId = "";
        public static string Username = "";
        public static string Password = "";
        public static int ServerIndex = -1; // -1 = dùng cấu hình mặc định trong game
        public static string CustomHost = "";
        public static int CustomPort = 0;
        public static string ProxySpec = "";
        public static int IpcPort = 0;
        public static string WindowTitle = "NRO Client v250";
        public static int WindowWidth = 0;
        public static int WindowHeight = 0;

        // Hiệu năng, hiển thị & tự động phiên
        public static bool StartHidden = false;
        public static int EcoHiddenTickMs = 55;
        public static double GameSpeed = 1.0;
        public static volatile int TargetFps = 30;
        public static volatile bool LowGraphic = false;
        public static volatile bool ShowHud = true;
        public static volatile bool OverrideLoginTimer = false;
        public static volatile bool AutoRelog = true;
        public static volatile int RelogCooldownSec = 31;
        public static volatile bool Paused = false;
        public static volatile EcoMode InitialEcoMode = EcoMode.Full;

        // Khóa mở rộng tự do cho mọi mod plugin (vd "stopTask", "planet", "giftcodes"...)
        private static readonly object ExtraLock = new object();
        private static readonly Dictionary<string, string> Extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static bool HasPinnedServer => !string.IsNullOrWhiteSpace(CustomHost) && CustomPort > 0 || (ServerIndex >= 0 && ServerIndex < Servers.Length);

        public static ServerEntry GetServer()
        {
            if (!string.IsNullOrWhiteSpace(CustomHost) && CustomPort > 0)
            {
                for (int i = 0; i < Servers.Length; i++)
                {
                    if (Servers[i].Port == CustomPort && string.Equals(Servers[i].Host, CustomHost, StringComparison.OrdinalIgnoreCase))
                        return Servers[i];
                }
                return new ServerEntry("custom", CustomHost, CustomHost, CustomPort, 0);
            }
            int idx = ServerIndex >= 0 && ServerIndex < Servers.Length ? ServerIndex : 0;
            return Servers[idx];
        }

        public static string GetExtra(string key, string def = "")
        {
            if (string.IsNullOrEmpty(key)) return def;
            lock (ExtraLock) return Extra.TryGetValue(key, out string v) && v != null ? v : def;
        }

        public static int GetExtraInt(string key, int def = 0) => ParseInt(GetExtra(key, ""), def);
        public static bool GetExtraBool(string key, bool def = false) => ParseBool(GetExtra(key, ""), def);

        public static void SetExtra(string key, string value)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            lock (ExtraLock) Extra[key.Trim()] = value ?? "";
        }

        public static void ResetForTest()
        {
            ManagedMode = false;
            AccountId = "";
            Username = "";
            Password = "";
            ServerIndex = -1;
            CustomHost = "";
            CustomPort = 0;
            ProxySpec = "";
            IpcPort = 0;
            WindowTitle = "NRO Client v250";
            WindowWidth = 0;
            WindowHeight = 0;
            StartHidden = false;
            EcoHiddenTickMs = 55;
            GameSpeed = 1.0;
            TargetFps = 30;
            LowGraphic = false;
            ShowHud = true;
            OverrideLoginTimer = false;
            AutoRelog = true;
            RelogCooldownSec = 31;
            Paused = false;
            InitialEcoMode = EcoMode.Full;
            EcoRender.Mode = EcoMode.Full;
            EcoRender.MuteAudio = false;
            EcoRender.MaskCredentials = false;
            lock (ExtraLock) Extra.Clear();
        }

        public static void ParseArgs(string[] args)
        {
            if (args == null) return;
            bool readStdin = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--stdin-launch") { readStdin = true; ManagedMode = true; }
                else if (a == "--managed") ManagedMode = true;
                else if (a == "--hidden" || a == "--minimized") StartHidden = true;
                else if (a == "--account-id" && i + 1 < args.Length) { AccountId = args[++i]; ManagedMode = true; }
                else if (a == "--user" && i + 1 < args.Length) { Username = args[++i]; ManagedMode = true; }
                else if (a == "--pass" && i + 1 < args.Length) Password = args[++i];
                else if (a == "--server" && i + 1 < args.Length) ServerIndex = ParseInt(args[++i], -1);
                else if (a == "--host" && i + 1 < args.Length) CustomHost = args[++i];
                else if (a == "--port" && i + 1 < args.Length) CustomPort = ParseInt(args[++i], 0);
                else if (a == "--proxy" && i + 1 < args.Length) ProxySpec = args[++i];
                else if (a == "--ipc-port" && i + 1 < args.Length) { IpcPort = ParseInt(args[++i], 0); ManagedMode = true; }
                else if (a == "--title" && i + 1 < args.Length) WindowTitle = args[++i];
                else if (a == "--eco-ms" && i + 1 < args.Length) EcoHiddenTickMs = System.Math.Clamp(ParseInt(args[++i], 55), 16, 250);
                else if (a == "--speed" && i + 1 < args.Length) GameSpeed = System.Math.Clamp(ParseDouble(args[++i], 1.0), 1.0, 4.0);
                else if (a == "--fps" && i + 1 < args.Length) TargetFps = System.Math.Clamp(ParseInt(args[++i], 30), 10, 60);
                else if (a == "--low-gfx" && i + 1 < args.Length) LowGraphic = ParseBool(args[++i], false);
                else if (a == "--hud" && i + 1 < args.Length) ShowHud = ParseBool(args[++i], true);
                else if (a == "--eco-mode" && i + 1 < args.Length) InitialEcoMode = EcoRender.Parse(args[++i], EcoMode.Full);
                else if (a == "--auto-relog" && i + 1 < args.Length) AutoRelog = ParseBool(args[++i], true);
                else if (a == "--relog-cd" && i + 1 < args.Length) RelogCooldownSec = System.Math.Clamp(ParseInt(args[++i], 31), 5, 180);
                else if (a == "--mask-cred") EcoRender.MaskCredentials = true;
                else if (a == "--paused") Paused = true;
                else if (a == "--extra" && i + 1 < args.Length)
                {
                    string pair = args[++i];
                    int eq = pair.IndexOf('=');
                    if (eq > 0) SetExtra(pair.Substring(0, eq), pair.Substring(eq + 1));
                }
            }

            if (readStdin)
            {
                try
                {
                    using var sr = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
                    string payload = sr.ReadToEnd();
                    if (!string.IsNullOrWhiteSpace(payload))
                        ParseLaunchJson(payload);
                }
                catch { }
            }
        }

        /// <summary>Đọc gói JSON cấu hình khởi chạy từ STDIN (100% NativeAOT-safe dùng JsonDocument).</summary>
        public static bool ParseLaunchJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.Equals("extra", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty ep in prop.Value.EnumerateObject())
                        SetExtra(ep.Name, JsonValToString(ep.Value));
                    continue;
                }
                kv[prop.Name] = JsonValToString(prop.Value);
            }
            ManagedMode = true;
            ApplyPatch(kv);
            return true;
        }

        public static void ApplyPatch(Dictionary<string, string> kv)
        {
            if (kv == null) return;
            foreach (var pair in kv)
            {
                string k = pair.Key;
                string v = pair.Value ?? "";
                if (k.Equals("accountId", StringComparison.OrdinalIgnoreCase)) AccountId = v;
                else if (k.Equals("user", StringComparison.OrdinalIgnoreCase) || k.Equals("username", StringComparison.OrdinalIgnoreCase)) Username = v;
                else if (k.Equals("pass", StringComparison.OrdinalIgnoreCase) || k.Equals("password", StringComparison.OrdinalIgnoreCase)) Password = v;
                else if (k.Equals("server", StringComparison.OrdinalIgnoreCase) || k.Equals("serverIndex", StringComparison.OrdinalIgnoreCase)) ServerIndex = ParseInt(v, ServerIndex);
                else if (k.Equals("host", StringComparison.OrdinalIgnoreCase) || k.Equals("customHost", StringComparison.OrdinalIgnoreCase) || k.Equals("serverHost", StringComparison.OrdinalIgnoreCase)) CustomHost = v;
                else if (k.Equals("port", StringComparison.OrdinalIgnoreCase) || k.Equals("customPort", StringComparison.OrdinalIgnoreCase) || k.Equals("serverPort", StringComparison.OrdinalIgnoreCase)) CustomPort = ParseInt(v, CustomPort);
                else if (k.Equals("proxy", StringComparison.OrdinalIgnoreCase) || k.Equals("proxySpec", StringComparison.OrdinalIgnoreCase)) ProxySpec = v;
                else if (k.Equals("ipcPort", StringComparison.OrdinalIgnoreCase)) IpcPort = ParseInt(v, IpcPort);
                else if (k.Equals("title", StringComparison.OrdinalIgnoreCase) || k.Equals("windowTitle", StringComparison.OrdinalIgnoreCase)) WindowTitle = v;
                else if (k.Equals("windowW", StringComparison.OrdinalIgnoreCase) || k.Equals("width", StringComparison.OrdinalIgnoreCase)) WindowWidth = System.Math.Clamp(ParseInt(v, WindowWidth), 120, 1920);
                else if (k.Equals("windowH", StringComparison.OrdinalIgnoreCase) || k.Equals("height", StringComparison.OrdinalIgnoreCase)) WindowHeight = System.Math.Clamp(ParseInt(v, WindowHeight), 90, 1080);
                else if (k.Equals("hidden", StringComparison.OrdinalIgnoreCase) || k.Equals("startHidden", StringComparison.OrdinalIgnoreCase)) StartHidden = ParseBool(v, StartHidden);
                else if (k.Equals("ecoMs", StringComparison.OrdinalIgnoreCase) || k.Equals("ecoHiddenTickMs", StringComparison.OrdinalIgnoreCase)) EcoHiddenTickMs = System.Math.Clamp(ParseInt(v, EcoHiddenTickMs), 16, 250);
                else if (k.Equals("speed", StringComparison.OrdinalIgnoreCase) || k.Equals("gameSpeed", StringComparison.OrdinalIgnoreCase)) GameSpeed = System.Math.Clamp(ParseDouble(v, GameSpeed), 1.0, 4.0);
                else if (k.Equals("fps", StringComparison.OrdinalIgnoreCase) || k.Equals("targetFps", StringComparison.OrdinalIgnoreCase)) TargetFps = System.Math.Clamp(ParseInt(v, TargetFps), 10, 60);
                else if (k.Equals("lowGraphic", StringComparison.OrdinalIgnoreCase) || k.Equals("lowGfx", StringComparison.OrdinalIgnoreCase)) LowGraphic = ParseBool(v, LowGraphic);
                else if (k.Equals("showHud", StringComparison.OrdinalIgnoreCase) || k.Equals("hud", StringComparison.OrdinalIgnoreCase)) ShowHud = ParseBool(v, ShowHud);
                else if (k.Equals("ecoMode", StringComparison.OrdinalIgnoreCase)) { InitialEcoMode = EcoRender.Parse(v, InitialEcoMode); EcoRender.Apply(InitialEcoMode); }
                else if (k.Equals("autoRelog", StringComparison.OrdinalIgnoreCase)) AutoRelog = ParseBool(v, AutoRelog);
                else if (k.Equals("relogCooldownSec", StringComparison.OrdinalIgnoreCase)) RelogCooldownSec = System.Math.Clamp(ParseInt(v, RelogCooldownSec), 5, 180);
                else if (k.Equals("maskCred", StringComparison.OrdinalIgnoreCase) || k.Equals("maskCreds", StringComparison.OrdinalIgnoreCase) || k.Equals("privacy", StringComparison.OrdinalIgnoreCase)) EcoRender.MaskCredentials = ParseBool(v, EcoRender.MaskCredentials);
                else if (k.Equals("paused", StringComparison.OrdinalIgnoreCase)) Paused = ParseBool(v, Paused);
                else if (!k.Equals("type", StringComparison.OrdinalIgnoreCase)) SetExtra(k, v);
            }
        }

        private static string JsonValToString(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? "",
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            JsonValueKind.Number => el.GetRawText(),
            _ => ""
        };

        public static double ParseDouble(string s, double def)
        {
            if (string.IsNullOrWhiteSpace(s)) return def;
            return double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ? r : def;
        }

        public static int ParseInt(string s, int def)
        {
            if (string.IsNullOrWhiteSpace(s)) return def;
            return int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ? r : def;
        }

        public static bool ParseBool(string s, bool def)
        {
            if (string.IsNullOrWhiteSpace(s)) return def;
            string t = s.Trim().ToLowerInvariant();
            if (t == "1" || t == "true" || t == "yes" || t == "on") return true;
            if (t == "0" || t == "false" || t == "no" || t == "off") return false;
            return def;
        }

        /// <summary>Bỏ dấu tiếng Việt an toàn dưới InvariantGlobalization=true (gom về [a-z0-9]).</summary>
        public static string Fold(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = FoldViChar(s[i]);
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
                    sb.Append(ch);
            }
            return sb.ToString();
        }

        private static char FoldViChar(char c)
        {
            if (c >= 'a' && c <= 'z') return c;
            if (c >= 'A' && c <= 'Z') return (char)(c + 32);
            if (c >= '0' && c <= '9') return c;
            return c switch
            {
                'à' or 'á' or 'ả' or 'ã' or 'ạ' or 'ă' or 'ằ' or 'ắ' or 'ẳ' or 'ẵ' or 'ặ' or 'â' or 'ầ' or 'ấ' or 'ẩ' or 'ẫ' or 'ậ'
                or 'À' or 'Á' or 'Ả' or 'Ã' or 'Ạ' or 'Ă' or 'Ằ' or 'Ắ' or 'Ẳ' or 'Ẵ' or 'Ặ' or 'Â' or 'Ầ' or 'Ấ' or 'Ẩ' or 'Ẫ' or 'Ậ' => 'a',
                'đ' or 'Đ' => 'd',
                'è' or 'é' or 'ẻ' or 'ẽ' or 'ẹ' or 'ê' or 'ề' or 'ế' or 'ể' or 'ễ' or 'ệ'
                or 'È' or 'É' or 'Ẻ' or 'Ẽ' or 'Ẹ' or 'Ê' or 'Ề' or 'Ế' or 'Ể' or 'Ễ' or 'Ệ' => 'e',
                'ì' or 'í' or 'ỉ' or 'ĩ' or 'ị' or 'Ì' or 'Í' or 'Ỉ' or 'Ĩ' or 'Ị' => 'i',
                'ò' or 'ó' or 'ỏ' or 'õ' or 'ọ' or 'ô' or 'ồ' or 'ố' or 'ổ' or 'ỗ' or 'ộ' or 'ơ' or 'ờ' or 'ớ' or 'ở' or 'ỡ' or 'ợ'
                or 'Ò' or 'Ó' or 'Ỏ' or 'Õ' or 'Ọ' or 'Ô' or 'Ồ' or 'Ố' or 'Ổ' or 'Ỗ' or 'Ộ' or 'Ơ' or 'Ờ' or 'Ớ' or 'Ở' or 'Ỡ' or 'Ợ' => 'o',
                'ù' or 'ú' or 'ủ' or 'ũ' or 'ụ' or 'ư' or 'ừ' or 'ứ' or 'ử' or 'ữ' or 'ự'
                or 'Ù' or 'Ú' or 'Ủ' or 'Ũ' or 'Ụ' or 'Ư' or 'Ừ' or 'Ứ' or 'Ử' or 'Ữ' or 'Ự' => 'u',
                'ỳ' or 'ý' or 'ỷ' or 'ỹ' or 'ỵ' or 'Ỳ' or 'Ý' or 'Ỷ' or 'Ỹ' or 'Ỵ' => 'y',
                _ => '\0'
            };
        }
    }
}
