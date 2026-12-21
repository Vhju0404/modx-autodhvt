using System;
using ModKit;

namespace Mod.Core
{
    public enum SurvivalAction
    {
        None = 0,
        ReviveHome = 1,
        EatBean = 2
    }

    /// <summary>
    /// Plugin sinh tồn dùng chung ở tầng LeaseTier.Survival (ưu tiên cao hơn Navigation & Task, nhường Critical).
    /// Tắt mặc định để không can thiệp chơi tay; bật bằng Extra: autoBean=1, beanHp=35, beanMp=20, autoRevive=1, autoPick=1.
    /// </summary>
    public sealed class SurvivalGuard : ModPluginBase
    {
        public static readonly SurvivalGuard Instance = new SurvivalGuard();
        private const string LeaseName = "core.survival";
        private const string LootLeaseName = "core.loot";

        private long lastBeanAtMs;
        private long lastReviveAtMs;

        public override string Name => "Core.SurvivalGuard";

        public static bool AutoBean => ModConfig.GetExtraBool("autoBean", false);
        public static int BeanHpThreshold => System.Math.Clamp(ModConfig.GetExtraInt("beanHp", 35), 5, 95);
        public static int BeanMpThreshold => System.Math.Clamp(ModConfig.GetExtraInt("beanMp", 20), 5, 95);
        public static bool AutoReviveHome => ModConfig.GetExtraBool("autoRevive", false);
        public static bool AutoPickItem => ModConfig.GetExtraBool("autoPick", false);

        /// <summary>Hàm quyết định thuần (Brain) tách khỏi game state — test DST trực tiếp.</summary>
        public static SurvivalAction DecideAction(bool isDead, int hpPct, int mpPct,
            bool autoBean, int beanHp, int beanMp, bool autoRevive, bool canUseBean = true)
        {
            if (isDead)
                return autoRevive ? SurvivalAction.ReviveHome : SurvivalAction.None;
            if (autoBean && canUseBean && (hpPct <= beanHp || mpPct <= beanMp))
                return SurvivalAction.EatBean;
            return SurvivalAction.None;
        }

        /// <summary>
        /// AutoPickItem chỉ chạy song song khi lease đang trống hoặc ở tầng Task trở xuống (>= LeaseTier.Task);
        /// luôn nhường Critical (0), Survival (20) và Navigation (50) mà không cướp lease của Task.
        /// </summary>
        public static bool CanAutoPick(long nowMs)
            => ControlLease.CanRun(LootLeaseName, LeaseTier.Task - 1, nowMs);

        public override bool OnChatCommand(string text)
        {
            string low = text.Trim().ToLowerInvariant();
            if (low == "/surv")
            {
                ModHost.Notify($"Surv: bean={(AutoBean ? "ON" : "OFF")}({BeanHpThreshold}%/{BeanMpThreshold}%) rev={(AutoReviveHome ? "ON" : "OFF")} pick={(AutoPickItem ? "ON" : "OFF")}");
                return true;
            }
            if (low == "/surv bean")
            {
                bool next = !AutoBean;
                ModConfig.SetExtra("autoBean", next ? "1" : "0");
                ModHost.Notify("AutoBean: " + (next ? "BẬT" : "TẮT"));
                return true;
            }
            if (low == "/surv revive")
            {
                bool next = !AutoReviveHome;
                ModConfig.SetExtra("autoRevive", next ? "1" : "0");
                ModHost.Notify("AutoRevive: " + (next ? "BẬT" : "TẮT"));
                return true;
            }
            if (low == "/surv pick")
            {
                bool next = !AutoPickItem;
                ModConfig.SetExtra("autoPick", next ? "1" : "0");
                ModHost.Notify("AutoPick: " + (next ? "BẬT" : "TẮT"));
                return true;
            }
            return false;
        }

        public override void OnTick(int frameTick, long nowMs)
        {
            if (ModConfig.Paused || !GameOps.InGame) return;

            bool canBean = AutoBean && GameOps.CanUseBeanNow();
            SurvivalAction act = DecideAction(
                GameOps.IsDead, GameOps.HpPercent, GameOps.MpPercent,
                AutoBean, BeanHpThreshold, BeanMpThreshold, AutoReviveHome, canBean);

            if (act == SurvivalAction.ReviveHome)
            {
                if (lastReviveAtMs > 0 && nowMs - lastReviveAtMs < 2500) return;
                if (!ControlLease.TryAcquire(LeaseName, LeaseTier.Survival, 1500, nowMs)) return;
                if (GameOps.ReviveToHome())
                {
                    lastReviveAtMs = nowMs;
                    ModHost.HudStatus = "Survival: ReviveHome";
                    ModIpc.EmitSignal("SURV_REVIVE", $"map{TileMap.mapID}");
                }
                return;
            }

            if (ControlLease.IsHeldBy(LeaseName, nowMs))
                ControlLease.Release(LeaseName);

            if (act == SurvivalAction.EatBean)
            {
                if (lastBeanAtMs > 0 && nowMs - lastBeanAtMs < GameOps.BeanCooldownMs) return;
                // Ăn đậu là 1 gói ActionChannel.Item tức thì: nhường Critical, không cướp/khóa lease của Navigation hay Task.
                if (!ControlLease.CanRun(LeaseName, LeaseTier.Survival, nowMs)) return;
                if (GameOps.UseBean())
                {
                    lastBeanAtMs = nowMs;
                    ModHost.HudStatus = $"Survival: Bean (HP {GameOps.HpPercent}% KI {GameOps.MpPercent}%)";
                }
                return;
            }

            if (AutoPickItem && !GameOps.IsDead && !GameOps.IsBagFull() && CanAutoPick(nowMs))
                GameOps.PickNearestItem(180);
        }
    }
}
