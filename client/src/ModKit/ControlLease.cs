using System;

namespace ModKit
{
    /// <summary>Các tầng ưu tiên chuẩn: số càng nhỏ quyền càng cao.</summary>
    public static class LeaseTier
    {
        public const int Critical = 0;    // Captcha, mất kết nối, hồi sinh
        public const int Survival = 20;   // Ăn đậu, cứu đệ tử, né PK, dọn rương
        public const int Navigation = 50; // Di chuyển liên map, đổi khu
        public const int Task = 80;       // Nghiệp vụ riêng của từng tool
        public const int Idle = 100;
    }

    /// <summary>
    /// Trọng tài cấp quyền điều khiển tổng quát theo ưu tiên số + thời hạn TTL.
    /// Không viết cứng tên mod — bất kỳ plugin nào cũng đăng ký bằng owner string và mức ưu tiên.
    /// </summary>
    public static class ControlLease
    {
        private static readonly object LeaseLock = new object();
        private static string activeOwner = "";
        private static int activePriority = int.MaxValue;
        private static long expiresAtMs;
        private static Action<string> activePreemptCb;

        public static string CurrentOwner
        {
            get { lock (LeaseLock) { PurgeExpiredUnlocked(Environment.TickCount64); return activeOwner; } }
        }

        public static int CurrentPriority
        {
            get { lock (LeaseLock) { PurgeExpiredUnlocked(Environment.TickCount64); return activePriority; } }
        }

        public static bool TryAcquire(string owner, int priority, int ttlMs, Action<string> onPreempt = null)
            => TryAcquire(owner, priority, ttlMs, Environment.TickCount64, onPreempt);

        public static bool TryAcquire(string owner, int priority, int ttlMs, long nowMs, Action<string> onPreempt = null)
        {
            if (string.IsNullOrWhiteSpace(owner)) return false;
            int clampedTtl = System.Math.Clamp(ttlMs, 100, 60000);
            Action<string> preemptToInvoke = null;

            lock (LeaseLock)
            {
                PurgeExpiredUnlocked(nowMs);
                if (activeOwner.Length == 0 || string.Equals(activeOwner, owner, StringComparison.Ordinal))
                {
                    activeOwner = owner;
                    activePriority = priority;
                    expiresAtMs = nowMs + clampedTtl;
                    if (onPreempt != null) activePreemptCb = onPreempt;
                    return true;
                }

                // Quyền cao hơn (số nhỏ hơn) được phép chiếm quyền
                if (priority < activePriority)
                {
                    preemptToInvoke = activePreemptCb;
                    activeOwner = owner;
                    activePriority = priority;
                    expiresAtMs = nowMs + clampedTtl;
                    activePreemptCb = onPreempt;
                }
                else
                {
                    return false;
                }
            }

            if (preemptToInvoke != null)
            {
                try { preemptToInvoke(owner); }
                catch { }
            }
            return true;
        }

        public static bool Renew(string owner, int ttlMs) => Renew(owner, ttlMs, Environment.TickCount64);

        public static bool Renew(string owner, int ttlMs, long nowMs)
        {
            if (string.IsNullOrWhiteSpace(owner)) return false;
            lock (LeaseLock)
            {
                PurgeExpiredUnlocked(nowMs);
                if (!string.Equals(activeOwner, owner, StringComparison.Ordinal)) return false;
                expiresAtMs = nowMs + System.Math.Clamp(ttlMs, 100, 60000);
                return true;
            }
        }

        public static bool CanRun(string owner, int priority) => CanRun(owner, priority, Environment.TickCount64);

        public static bool CanRun(string owner, int priority, long nowMs)
        {
            lock (LeaseLock)
            {
                PurgeExpiredUnlocked(nowMs);
                if (activeOwner.Length == 0) return true;
                if (string.Equals(activeOwner, owner, StringComparison.Ordinal)) return true;
                return priority < activePriority;
            }
        }

        public static bool IsHeldBy(string owner) => IsHeldBy(owner, Environment.TickCount64);

        public static bool IsHeldBy(string owner, long nowMs)
        {
            if (string.IsNullOrWhiteSpace(owner)) return false;
            lock (LeaseLock)
            {
                PurgeExpiredUnlocked(nowMs);
                return string.Equals(activeOwner, owner, StringComparison.Ordinal);
            }
        }

        public static void Release(string owner)
        {
            if (string.IsNullOrWhiteSpace(owner)) return;
            lock (LeaseLock)
            {
                if (string.Equals(activeOwner, owner, StringComparison.Ordinal))
                    ClearUnlocked();
            }
        }

        public static void PurgeExpired(long nowMs)
        {
            lock (LeaseLock) PurgeExpiredUnlocked(nowMs);
        }

        public static void Reset()
        {
            lock (LeaseLock) ClearUnlocked();
        }

        private static void PurgeExpiredUnlocked(long nowMs)
        {
            if (activeOwner.Length > 0 && nowMs >= expiresAtMs)
                ClearUnlocked();
        }

        private static void ClearUnlocked()
        {
            activeOwner = "";
            activePriority = int.MaxValue;
            expiresAtMs = 0;
            activePreemptCb = null;
        }
    }
}
