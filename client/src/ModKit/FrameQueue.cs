using System;
using System.Collections.Concurrent;

namespace ModKit
{
    /// <summary>
    /// Hàng đợi không khóa (lock-free) đưa thao tác từ luồng IPC / mạng / giải captcha
    /// về đúng main game tick theo ngân sách cố định mỗi frame.
    /// </summary>
    public static class FrameQueue
    {
        private const int MaxPending = 256;
        private static readonly ConcurrentQueue<Action> Pending = new ConcurrentQueue<Action>();

        public static int Count => Pending.Count;

        public static bool Enqueue(Action work)
        {
            if (work == null) return false;
            if (Pending.Count >= MaxPending) return false;
            Pending.Enqueue(work);
            return true;
        }

        public static int Drain(int maxBudget = 16)
        {
            if (maxBudget <= 0) maxBudget = 1;
            int executed = 0;
            while (executed < maxBudget && Pending.TryDequeue(out Action work))
            {
                try { work(); }
                catch (Exception ex) { ModIpc.Log("FrameQueue error: " + ex.Message); }
                executed++;
            }
            return executed;
        }

        public static void Clear()
        {
            while (Pending.TryDequeue(out _)) { }
        }
    }
}
