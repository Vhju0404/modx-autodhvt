using System;
using System.Collections.Generic;
using ModKit;

namespace Mod.Core
{
    /// <summary>
    /// Plugin xả đáp án Captcha độc lập (tách khỏi SessionGuard), gửi giãn nhịp ~150ms/ký tự
    /// qua vòng lặp OnTick Main Thread thay vì dồn 5-7 gói (-85) trong 1 frame.
    /// Tự động xóa sạch hàng đợi khi captcha nổ, đổi ảnh mới hoặc mất kết nối.
    /// </summary>
    public sealed class CaptchaSender : ModPluginBase
    {
        public static readonly CaptchaSender Instance = new CaptchaSender();

        public const int MaxAnswerLength = 12;
        public const int DefaultCharIntervalMs = 150;

        private readonly object queueLock = new object();
        private readonly Queue<char> pendingChars = new Queue<char>(MaxAnswerLength);
        private long nextSendAtMs;

        public override string Name => "Core.CaptchaSender";

        public int PendingCount
        {
            get { lock (queueLock) return pendingChars.Count; }
        }

        public override void OnInit(Win32Host host)
        {
            ModHost.CaptchaAnswerHandler = code => EnqueueAnswer(code, requireActiveCaptcha: true);
        }

        public override void OnCaptchaImage(byte[] pngBytes, string challenge)
        {
            Clear();
        }

        public override void OnCaptchaExploded()
        {
            Clear();
        }

        public override void OnDisconnected(bool isMainSession)
        {
            if (isMainSession) Clear();
        }

        public override void OnShutdown()
        {
            Clear();
        }

        public void Clear()
        {
            lock (queueLock)
            {
                pendingChars.Clear();
                nextSendAtMs = 0;
            }
        }

        /// <summary>Đưa đáp án captcha vào hàng đợi xả dần theo tick. Trả false nếu rỗng hoặc không có captcha đang mở.</summary>
        public bool EnqueueAnswer(string code, bool requireActiveCaptcha = true)
        {
            if (string.IsNullOrWhiteSpace(code)) return false;
            if (requireActiveCaptcha && GameScr.instance?.mobCapcha == null) return false;

            lock (queueLock)
            {
                pendingChars.Clear();
                nextSendAtMs = 0;
                for (int i = 0; i < code.Length && pendingChars.Count < MaxAnswerLength; i++)
                {
                    char c = code[i];
                    if (char.IsWhiteSpace(c) || char.IsControl(c)) continue;
                    pendingChars.Enqueue(c);
                }
                return pendingChars.Count > 0;
            }
        }

        /// <summary>
        /// Xả tối đa 1 ký tự mỗi lần gọi nếu đã qua khoảng giãn intervalMs (mặc định 150ms).
        /// Tách pure logic nhận nowMs + hasActiveCaptcha + sendChar để test DST không cần socket thật.
        /// </summary>
        public bool StepDrain(long nowMs, bool hasActiveCaptcha, Action<char> sendChar, int intervalMs = DefaultCharIntervalMs)
        {
            char nextChar;
            lock (queueLock)
            {
                if (pendingChars.Count == 0) return false;
                if (!hasActiveCaptcha)
                {
                    pendingChars.Clear();
                    nextSendAtMs = 0;
                    return false;
                }

                int gap = System.Math.Clamp(intervalMs, 80, 500);
                if (nextSendAtMs > 0 && nowMs < nextSendAtMs) return false;

                nextChar = pendingChars.Dequeue();
                nextSendAtMs = nowMs + gap;
            }

            sendChar?.Invoke(nextChar);
            return true;
        }

        public override void OnTick(int frameTick, long nowMs)
        {
            if (ModConfig.Paused || PendingCount == 0) return;
            bool active = GameScr.instance != null && GameScr.instance.mobCapcha != null;
            int gap = ModConfig.GetExtraInt("captchaCharDelayMs", DefaultCharIntervalMs);
            StepDrain(nowMs, active, ch =>
            {
                if (GameScr.instance != null && !string.IsNullOrEmpty(GameScr.instance.keyInput) && GameScr.instance.keyInput.Length >= 2)
                    GameScr.instance.keyInput = GameScr.instance.keyInput.Substring(1) + char.ToUpperInvariant(ch);
                Service.gI().mobCapcha(ch);
            }, gap);
        }
    }
}
