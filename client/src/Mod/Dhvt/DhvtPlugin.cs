using System;
using System.Text.Json;
using Mod.Core;
using ModKit;

namespace Mod.Dhvt
{
    public sealed class DhvtPlugin : ModPluginBase
    {
        public static readonly DhvtPlugin Instance = new DhvtPlugin();

        private DhvtConfig _cfg;
        private DhvtBridge _bridge;
        private DhvtEngine _engine;
        private int _captchaSeq;
        private byte[] _lastCaptchaPng;
        private string _lastCaptchaHint = "";
        private long _captchaSentAtMs;
        private long _captchaAnswerReceivedAtMs;
        private long _captchaFatalErrorUntilMs;
        private int _captchaRetries;
        public const int MaxCaptchaRetries = 4;
        public const long CaptchaRetryAfterAnswerMs = 4500L;
        public const long CaptchaRetryNoAnswerMs = 7000L;
        public const long CaptchaFatalBackoffMs = 15000L;

        /// <summary>
        /// Pure gate 1-1 với UpSmPlugin.Captcha.ShouldRetryCaptcha (reg-up-vao-pt):
        /// chặn retry sớm khi vừa nhận đáp án (chờ 4.5s), retry sau 7s nếu chưa có phản hồi,
        /// tối đa 4 lần và nghỉ 15s nếu API báo lỗi key/403/hết lượt.
        /// </summary>
        public static bool ShouldRetryCaptcha(
            bool hasMobCaptcha,
            int pendingChars,
            bool hasCachedImage,
            int retryCount,
            long nowMs,
            long lastSentMs,
            long answerRecvMs,
            long fatalUntilMs)
        {
            if (!hasMobCaptcha || pendingChars > 0 || !hasCachedImage || retryCount >= MaxCaptchaRetries)
                return false;
            if (fatalUntilMs > 0 && nowMs < fatalUntilMs)
                return false;
            if (answerRecvMs > 0)
                return nowMs - answerRecvMs >= CaptchaRetryAfterAnswerMs;
            return lastSentMs > 0 && nowMs - lastSentMs >= CaptchaRetryNoAnswerMs;
        }

        public static bool IsFatalCaptchaError(string err)
        {
            if (string.IsNullOrWhiteSpace(err)) return false;
            string low = err.ToLowerInvariant();
            return low.Contains("403", StringComparison.Ordinal)
                || low.Contains("401", StringComparison.Ordinal)
                || low.Contains("key", StringComparison.Ordinal)
                || low.Contains("hết lượt", StringComparison.Ordinal);
        }

        public override string Name => "DhvtPlugin";

        public override void OnInit(Win32Host host)
        {
            _cfg = new DhvtConfig();
            string profilePath = ModConfig.GetExtra("profileFile", "");
            _cfg.LoadFromProfileFile(profilePath);
            if (string.IsNullOrEmpty(_cfg.ServerId))
                _cfg.ServerId = ModConfig.GetExtra("server", "");

            _bridge = new DhvtBridge();
            _engine = new DhvtEngine(_cfg, _bridge);
            _bridge.Start();
        }

        public override void OnTick(int frameTick, long nowMs)
        {
            if (_bridge == null || _engine == null) return;
            _bridge.DrainCommands((cmd, data) => HandleIpcCommand(cmd, data, nowMs));
            TickCaptchaRetry(nowMs);
            _engine.Tick(nowMs);
            _bridge.MaybeSendTelemetry(nowMs, _engine);
        }

        private void HandleIpcCommand(string cmd, JsonElement data, long nowMs)
        {
            switch (cmd)
            {
                case "config_sync":
                    _cfg?.ApplyElement(data);
                    _engine?.OnConfigUpdated();
                    break;
                case "reset_progress":
                    _engine?.ResetProgress();
                    break;
                case "pause":
                    ModHost.SetPaused(true);
                    break;
                case "resume":
                    ModHost.SetPaused(false);
                    break;
                case "captcha_answer":
                    if (data.ValueKind == JsonValueKind.Object)
                    {
                        if (data.TryGetProperty("answer", out var ap) && ap.ValueKind == JsonValueKind.String)
                        {
                            string ans = ap.GetString() ?? "";
                            if (!string.IsNullOrWhiteSpace(ans) && GameOps.SubmitCaptchaAnswer(ans.Trim()))
                            {
                                _captchaAnswerReceivedAtMs = nowMs;
                                break;
                            }
                        }
                        if (data.TryGetProperty("error", out var ep) && ep.ValueKind == JsonValueKind.String)
                        {
                            string err = ep.GetString() ?? "";
                            if (IsFatalCaptchaError(err))
                                _captchaFatalErrorUntilMs = nowMs + CaptchaFatalBackoffMs;
                            _captchaAnswerReceivedAtMs = 0;
                        }
                    }
                    break;
                case "exit":
                    _bridge.Stop();
                    Environment.Exit(0);
                    break;
            }
        }

        public override void OnMapLoaded(int mapId, int zoneId)
        {
            _engine?.OnMapLoaded(mapId, Environment.TickCount64);
        }

        public override void OnServerInfo(string text) => _engine?.OnServerMessage(text);
        public override void OnChatPopup(string text) => _engine?.OnServerMessage(text);

        public override void OnDialog(string text)
        {
            _engine?.OnServerMessage(text);
            if (string.IsNullOrEmpty(text)) return;
            if (DhvtRules.IsFatalAuthDialog(text))
                _bridge?.SendEvent("fatal_error", text);
            else if (!GameOps.IsInWorldSession)
                _bridge?.SendEvent("login_status", text);
        }

        private void TickCaptchaRetry(long nowMs)
        {
            if (_cfg != null && !_cfg.AutoCaptcha) return;
            if (_lastCaptchaPng == null || _lastCaptchaPng.Length == 0) return;
            bool active = GameScr.instance != null && GameScr.instance.mobCapcha != null;
            if (!active) { ClearCaptchaCache(); return; }
            if (!ShouldRetryCaptcha(
                active,
                CaptchaSender.Instance.PendingCount,
                _lastCaptchaPng.Length > 0,
                _captchaRetries,
                nowMs,
                _captchaSentAtMs,
                _captchaAnswerReceivedAtMs,
                _captchaFatalErrorUntilMs))
                return;

            _captchaRetries++;
            _captchaSentAtMs = nowMs;
            _captchaAnswerReceivedAtMs = 0;
            _bridge?.SendCaptcha($"cap_{_captchaSeq}_{_captchaRetries}", _lastCaptchaPng, _lastCaptchaHint);
        }

        private void ClearCaptchaCache()
        {
            _lastCaptchaPng = null;
            _lastCaptchaHint = "";
            _captchaSentAtMs = 0;
            _captchaAnswerReceivedAtMs = 0;
            _captchaRetries = 0;
        }

        public override void OnCaptchaImage(byte[] pngBytes, string challenge)
        {
            _captchaSeq++;
            _lastCaptchaPng = pngBytes;
            _lastCaptchaHint = challenge ?? "";
            _captchaRetries = 0;
            _captchaAnswerReceivedAtMs = 0;
            _captchaSentAtMs = Environment.TickCount64;
            if (_cfg == null || _cfg.AutoCaptcha)
                _bridge?.SendCaptcha($"cap_{_captchaSeq}_0", pngBytes, _lastCaptchaHint);
        }

        public override void OnCaptchaExploded() => ClearCaptchaCache();

        public override void OnDisconnected(bool isMainSession)
        {
            if (isMainSession)
            {
                ClearCaptchaCache();
                _engine?.OnDisconnected();
            }
        }

        public override void OnShutdown() => _bridge?.Stop();
    }
}
