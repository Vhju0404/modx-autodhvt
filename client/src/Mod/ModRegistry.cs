using Mod.Core;
using Mod.Dhvt;
using ModKit;

namespace Mod
{
    /// <summary>
    /// Điểm đăng ký tập trung các plugin chạy trên NroClient250 — Auto Đại Hội Võ Thuật (ĐHVT).
    /// </summary>
    public static class ModRegistry
    {
        public static void RegisterAll()
        {
            ModHost.Register(SessionGuard.Instance);
            ModHost.Register(MapRouter.Instance);
            ModHost.Register(CaptchaSender.Instance);
#if DEBUG
            ModHost.Register(DevPilot.Instance);
#endif
            ModHost.Register(DhvtPlugin.Instance);
        }

        public static void RegisterSelfTests()
        {
            ModSelfTest.ExtraPluginTests = DhvtSelfTest.Run;
        }
    }
}
