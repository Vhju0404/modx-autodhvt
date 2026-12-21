using System;

namespace ModKit
{
    public enum ActionChannel
    {
        Move = 0,
        Combat = 1,
        Npc = 2,
        Zone = 3,
        Item = 4,
        Chat = 5,
        Login = 6
    }

    /// <summary>
    /// Bộ điều tiết tần suất gói gửi theo từng kênh (token-bucket + min-interval).
    /// Chặn tool gửi dồn gói Service.gI() gây disconnect khi chạy tốc độ cao.
    /// </summary>
    public static class ActionGate
    {
        private const int ChannelCount = 7;

        private struct ChannelBucket
        {
            public int MinGapMs;
            public int WindowMs;
            public int MaxBurst;
            public long LastAtMs;
            public long WindowStartMs;
            public int WindowCount;
        }

        private static readonly object GateLock = new object();
        private static readonly ChannelBucket[] Buckets = new ChannelBucket[ChannelCount];

        static ActionGate()
        {
            ResetDefaults();
        }

        public static void ResetDefaults()
        {
            lock (GateLock)
            {
                SetPolicyUnlocked(ActionChannel.Move, 90, 1000, 9);
                SetPolicyUnlocked(ActionChannel.Combat, 150, 1000, 7);
                SetPolicyUnlocked(ActionChannel.Npc, 280, 2000, 5);
                SetPolicyUnlocked(ActionChannel.Zone, 1100, 10000, 4);
                SetPolicyUnlocked(ActionChannel.Item, 180, 2000, 7);
                SetPolicyUnlocked(ActionChannel.Chat, 900, 5000, 3);
                SetPolicyUnlocked(ActionChannel.Login, 1500, 15000, 3);
            }
        }

        public static void Configure(ActionChannel channel, int minGapMs, int windowMs, int maxBurst)
        {
            lock (GateLock)
            {
                SetPolicyUnlocked(channel, minGapMs, windowMs, maxBurst);
            }
        }

        public static bool TryPass(ActionChannel channel) => TryPass(channel, Environment.TickCount64);

        public static bool TryPass(ActionChannel channel, long nowMs)
        {
            int idx = (int)channel;
            if (idx < 0 || idx >= ChannelCount) return false;
            lock (GateLock)
            {
                ref ChannelBucket b = ref Buckets[idx];
                if (b.LastAtMs > 0 && nowMs - b.LastAtMs < b.MinGapMs)
                    return false;
                if (b.WindowStartMs == 0 || nowMs - b.WindowStartMs >= b.WindowMs)
                {
                    b.WindowStartMs = nowMs;
                    b.WindowCount = 0;
                }
                if (b.WindowCount >= b.MaxBurst)
                    return false;
                b.LastAtMs = nowMs;
                b.WindowCount++;
                return true;
            }
        }

        public static long CooldownRemainingMs(ActionChannel channel, long nowMs)
        {
            int idx = (int)channel;
            if (idx < 0 || idx >= ChannelCount) return 0;
            lock (GateLock)
            {
                ref ChannelBucket b = ref Buckets[idx];
                long gapRem = b.LastAtMs > 0 ? (b.LastAtMs + b.MinGapMs) - nowMs : 0;
                long winRem = (b.WindowStartMs > 0 && b.WindowCount >= b.MaxBurst)
                    ? (b.WindowStartMs + b.WindowMs) - nowMs
                    : 0;
                long rem = gapRem > winRem ? gapRem : winRem;
                return rem > 0 ? rem : 0;
            }
        }

        private static void SetPolicyUnlocked(ActionChannel channel, int minGapMs, int windowMs, int maxBurst)
        {
            Buckets[(int)channel] = new ChannelBucket
            {
                MinGapMs = System.Math.Max(0, minGapMs),
                WindowMs = System.Math.Max(100, windowMs),
                MaxBurst = System.Math.Max(1, maxBurst),
                LastAtMs = 0,
                WindowStartMs = 0,
                WindowCount = 0
            };
        }
    }
}
