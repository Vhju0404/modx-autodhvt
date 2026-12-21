using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ModKit
{
    /// <summary>Tự kiểm tra lõi ModKit + Mod.Core (--selftest).</summary>
    public static class ModSelfTest
    {
        private static int fails;
        public static Action<Action<string, bool>> ExtraPluginTests { get; set; }

        private static void Check(string name, bool ok)
        {
            Console.WriteLine((ok ? "  OK   " : "  FAIL ") + name);
            if (!ok) fails++;
        }

        public static int Run()
        {
            fails = 0;
            ModConfig.ResetForTest();
            ControlLease.Reset();
            FrameQueue.Clear();
            ActionGate.ResetDefaults();

            // 1. Fold TV an toan duoi InvariantGlobalization=true
            Check("ModConfig.Fold bo dau Tieng Viet", ModConfig.Fold("Ông Moori — Nhận quà Tân Thủ 123!") == "ongmoorinhanquatanthu123");

            // 2. ParseLaunchJson (--stdin-launch) AOT-safe + extra keys + ecoMode
            bool parsed = ModConfig.ParseLaunchJson("{\"accountId\":\"acc1\",\"user\":\"u01\",\"pass\":\"sec!9\",\"server\":5,\"speed\":2.5,\"fps\":45,\"ecoMode\":\"grid\",\"proxy\":\"http://a:b@1.2.3.4:8080\",\"extra\":{\"mode\":\"skh\",\"maxTask\":12}}");
            Check("ParseLaunchJson core fields + ecoMode", parsed && ModConfig.ManagedMode && ModConfig.AccountId == "acc1"
                && ModConfig.Username == "u01" && ModConfig.Password == "sec!9" && ModConfig.ServerIndex == 5
                && System.Math.Abs(ModConfig.GameSpeed - 2.5) < 0.01 && ModConfig.TargetFps == 45
                && EcoRender.Mode == EcoMode.Grid && !EcoRender.DrawMobs && !EcoRender.AllowAudio);
            Check("ParseLaunchJson extra mod keys", ModConfig.GetExtra("mode") == "skh" && ModConfig.GetExtraInt("maxTask") == 12);

            // 3. ModProxy FAIL-CLOSED
            bool threwBad = false;
            try
            {
                using var tc = new TcpClient();
                ModProxy.Connect(tc, "127.0.0.1", 1, "bad-proxy-format");
            }
            catch (IOException) { threwBad = true; }
            Check("ModProxy fail-closed khi sai dinh dang", threwBad);

            // 4-5. ModProxy HTTP CONNECT & SOCKS5
            TestHttpConnectMock();
            TestSocks5Mock();

            // 6. Rms per-account RAM isolation
            ModConfig.ManagedMode = true;
            Rms.saveRMSString(Rms.RMS_acc, "isolated_user");
            Rms.saveRMSString(Rms.RMS_pass, "isolated_pass");
            Rms.saveRMSInt(ServerListScreen.RMS_svselect, 7);
            Check("Rms per-account doc/ghi trong RAM", Rms.loadRMSString(Rms.RMS_acc) == "isolated_user"
                && Rms.loadRMSString(Rms.RMS_pass) == "isolated_pass"
                && Rms.loadRMSInt(ServerListScreen.RMS_svselect) == 7);

            // 7. FrameQueue FIFO + budget cap
            var seq = new StringBuilder();
            FrameQueue.Enqueue(() => seq.Append('A'));
            FrameQueue.Enqueue(() => seq.Append('B'));
            FrameQueue.Enqueue(() => seq.Append('C'));
            int d1 = FrameQueue.Drain(2);
            int d2 = FrameQueue.Drain(4);
            Check("FrameQueue FIFO va gioi han ngan sach/tick", d1 == 2 && d2 == 1 && seq.ToString() == "ABC" && FrameQueue.Count == 0);

            // 8. ActionGate min-gap + burst window
            ActionGate.Configure(ActionChannel.Combat, 100, 1000, 2);
            bool g1 = ActionGate.TryPass(ActionChannel.Combat, 1000);
            bool gTooFast = ActionGate.TryPass(ActionChannel.Combat, 1050);
            bool g2 = ActionGate.TryPass(ActionChannel.Combat, 1150);
            bool gBurstCap = ActionGate.TryPass(ActionChannel.Combat, 1300);
            bool gNextWin = ActionGate.TryPass(ActionChannel.Combat, 2050);
            Check("ActionGate chan spam goi (minGap + burst)", g1 && !gTooFast && g2 && !gBurstCap && gNextWin);
            ActionGate.ResetDefaults();

            // 9. ControlLease preemption + lower-priority denial + TTL expiry
            string preemptedBy = "";
            bool acqTask = ControlLease.TryAcquire("tool.farm", LeaseTier.Task, 1000, 5000, by => preemptedBy = by);
            bool denyIdle = ControlLease.TryAcquire("tool.idle", LeaseTier.Idle, 1000, 5100);
            bool acqSurv = ControlLease.TryAcquire("core.bean", LeaseTier.Survival, 500, 5200);
            bool expiredFree = ControlLease.CanRun("tool.farm", LeaseTier.Task, 5800) && ControlLease.CurrentOwner == "";
            Check("ControlLease uu tien so + callback nhuong quyen + TTL", acqTask && !denyIdle && acqSurv && preemptedBy == "core.bean" && expiredFree);
            ControlLease.Reset();

            // 10. EcoRender presets + mac dinh tat am thanh cho nhe
            EcoRender.Apply(EcoMode.Blackout);
            bool ecoBlack = EcoRender.IsBlackout && !EcoRender.DrawMobs && !EcoRender.DrawSkillEffects && !EcoRender.AllowAudio && !EcoRender.DrawMapArt;
            EcoRender.Apply(EcoMode.MapOnly);
            bool ecoMap = EcoRender.IsMapOnly && !EcoRender.DrawMapArt && !EcoRender.DrawAmbientEffects && !EcoRender.DrawSkillEffects && EcoRender.DrawMobs && EcoRender.DrawNpcs && EcoRender.DrawOtherCharacters && !EcoRender.AllowAudio && EcoRender.Parse("wireframe") == EcoMode.MapOnly;
            EcoRender.Apply(EcoMode.Full);
            bool ecoFull = !EcoRender.IsBlackout && !EcoRender.IsMapOnly && EcoRender.DrawMapArt && EcoRender.DrawAmbientEffects && EcoRender.DrawMobs && EcoRender.DrawSkillEffects && EcoRender.AllowAudio;
            Check("EcoRender 5 che do (Full/Lite/Grid/Blackout/MapOnly)", ecoBlack && ecoMap && ecoFull);

            // 10b. Contract stdin-launch JSON (serverHost/serverPort/windowW/windowH/maskCreds/ecoMode)
            ModConfig.ResetForTest();
            bool parsedLaunch = ModConfig.ParseLaunchJson("{\"accountId\":\"a1\",\"serverHost\":\"dragon4.teamobi.com\",\"serverPort\":14445,\"windowW\":380,\"windowH\":240,\"maskCreds\":true,\"ecoMode\":\"maponly\"}");
            Check("ModConfig.ParseLaunchJson khop hop dong QLTK (serverHost/Port/window/maskCreds/maponly)",
                parsedLaunch && ModConfig.HasPinnedServer && ModConfig.CustomHost == "dragon4.teamobi.com"
                && ModConfig.CustomPort == 14445 && ModConfig.WindowWidth == 380 && ModConfig.WindowHeight == 240
                && EcoRender.MaskCredentials && EcoRender.IsMapOnly);
            ModConfig.ResetForTest();

            ModConfig.ManagedMode = true;
            Check("Audio mac dinh tat (Volume=0, isPlaySound=false)",
                new GameSettings().Volume == 0 && !GameCanvas.isPlaySound);
            ModConfig.ManagedMode = false;

            // 11. ModIpc NDJSON roundtrip (hello + serverIndex + config + cmd_ack + bounded line)
            TestIpcRoundtrip();

            // 12. CaptchaImageTransport hidden-mode raw byte roundtrip (khong mat anh khi --hidden)
            TestCaptchaHiddenTransport();

            // 13. Clean-room Mod.Core tests (SessionGuard + MapGraph + MapRouter + GameOps + SurvivalGuard + CaptchaSender)
            Mod.Core.CoreSelfTest.Run(Check);

            // 14. Tool plugin extra selftests (optional)
            Mod.ModRegistry.RegisterSelfTests();
            ExtraPluginTests?.Invoke(Check);

            ModConfig.ResetForTest();
            ControlLease.Reset();
            FrameQueue.Clear();
            Console.WriteLine(fails == 0 ? "MODKIT_SELFTEST: ALL PASS" : "MODKIT_SELFTEST: FAIL (" + fails + ")");
            return fails == 0 ? 0 : 1;
        }

        private static void TestHttpConnectMock()
        {
            var lnOk = new TcpListener(IPAddress.Loopback, 0);
            var ln407 = new TcpListener(IPAddress.Loopback, 0);
            lnOk.Start();
            ln407.Start();
            try
            {
                string seenAuth = "";
                var t1 = new Thread(() =>
                {
                    try
                    {
                        using var s = lnOk.AcceptTcpClient();
                        using var ns = s.GetStream();
                        byte[] buf = new byte[512];
                        int n = ns.Read(buf, 0, buf.Length);
                        seenAuth = Encoding.ASCII.GetString(buf, 0, n);
                        byte[] ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                        ns.Write(ok, 0, ok.Length);
                    }
                    catch { }
                }) { IsBackground = true };
                var t2 = new Thread(() =>
                {
                    try
                    {
                        using var s = ln407.AcceptTcpClient();
                        using var ns = s.GetStream();
                        byte[] buf = new byte[512];
                        _ = ns.Read(buf, 0, buf.Length);
                        byte[] rej = Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n");
                        ns.Write(rej, 0, rej.Length);
                    }
                    catch { }
                }) { IsBackground = true };
                t1.Start(); t2.Start();

                bool ok200 = false;
                try
                {
                    using var c1 = new TcpClient();
                    int p1 = ((IPEndPoint)lnOk.LocalEndpoint).Port;
                    ModProxy.Connect(c1, "1.1.1.1", 443, "http://u1:p1@127.0.0.1:" + p1);
                    ok200 = true;
                }
                catch { }

                bool rej407 = false;
                try
                {
                    using var c2 = new TcpClient();
                    int p2 = ((IPEndPoint)ln407.LocalEndpoint).Port;
                    ModProxy.Connect(c2, "1.1.1.1", 443, "http://u1:bad@127.0.0.1:" + p2);
                }
                catch (IOException) { rej407 = true; }

                t1.Join(1000); t2.Join(1000);
                Check("ModProxy HTTP CONNECT 200 + Basic Auth", ok200 && seenAuth.Contains("Proxy-Authorization: Basic "));
                Check("ModProxy HTTP CONNECT tu choi 407", rej407);
            }
            finally { lnOk.Stop(); ln407.Stop(); }
        }

        private static void TestSocks5Mock()
        {
            var ln = new TcpListener(IPAddress.Loopback, 0);
            ln.Start();
            try
            {
                var t = new Thread(() =>
                {
                    try
                    {
                        using var s = ln.AcceptTcpClient();
                        using var ns = s.GetStream();
                        byte[] buf = new byte[64];
                        _ = ns.Read(buf, 0, 4);
                        ns.Write(new byte[] { 0x05, 0x02 }, 0, 2);
                        _ = ns.Read(buf, 0, buf.Length);
                        ns.Write(new byte[] { 0x01, 0x00 }, 0, 2);
                        _ = ns.Read(buf, 0, buf.Length);
                        ns.Write(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0, 80 }, 0, 10);
                    }
                    catch { }
                }) { IsBackground = true };
                t.Start();

                bool ok = false;
                try
                {
                    using var c = new TcpClient();
                    int port = ((IPEndPoint)ln.LocalEndpoint).Port;
                    ModProxy.Connect(c, "1.1.1.1", 443, "socks5://su:sp@127.0.0.1:" + port);
                    ok = true;
                }
                catch { }
                t.Join(1000);
                Check("ModProxy SOCKS5 auth + connect", ok);
            }
            finally { ln.Stop(); }
        }

        private static void TestIpcRoundtrip()
        {
            var ln = new TcpListener(IPAddress.Loopback, 0);
            ln.Start();
            try
            {
                int port = ((IPEndPoint)ln.LocalEndpoint).Port;
                string helloLine = "";
                string ackErrLine = "";
                var srv = new Thread(() =>
                {
                    try
                    {
                        using var s = ln.AcceptTcpClient();
                        s.ReceiveTimeout = 2500;
                        using var sr = new StreamReader(s.GetStream(), Encoding.UTF8);
                        using var sw = new StreamWriter(s.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
                        helloLine = sr.ReadLine() ?? "";
                        sw.WriteLine("{\"type\":\"config\",\"gameSpeed\":\"3.0\",\"targetFps\":\"50\"}");
                        sw.WriteLine("{\"type\":\"eco\",\"mode\":\"lite\"}");
                        sw.WriteLine("{\"type\":\"cmd\",\"reqId\":\"r1\",\"text\":\"/lenh_khong_ton_tai\"}");
                        sw.WriteLine("{\"type\":\"pause\"}");
                        ackErrLine = sr.ReadLine() ?? "";
                        Thread.Sleep(150);
                    }
                    catch { }
                }) { IsBackground = true };
                srv.Start();

                ModConfig.AccountId = "acc_test";
                ModConfig.ServerIndex = 4;
                ModConfig.IpcPort = port;
                ModIpc.Start();
                long deadline = Environment.TickCount64 + 2500;
                while (Environment.TickCount64 < deadline && (!ModConfig.Paused || EcoRender.Mode != EcoMode.Lite))
                {
                    ModIpc.PumpCommands(null);
                    Thread.Sleep(30);
                }
                Thread.Sleep(120);
                ModIpc.Stop();
                srv.Join(1000);

                // Kiem tra ReadBoundedLine bo qua dong qua dai va doc tiep dong hop le
                using var ms = new MemoryStream(Encoding.UTF8.GetBytes(new string('x', 120) + "\n{\"ok\":1}\n"));
                using var br = new StreamReader(ms, Encoding.UTF8);
                string dropped = ModIpc.ReadBoundedLine(br, 64, out bool eof1);
                string nextOk = ModIpc.ReadBoundedLine(br, 64, out bool eof2);

                Check("ModIpc NDJSON hello(serverIndex) + config + cmd_ack ERR + bounded line",
                    helloLine.Contains("\"type\":\"hello\"") && helloLine.Contains("\"serverIndex\":4")
                    && ackErrLine.Contains("\"type\":\"cmd_ack\"") && ackErrLine.Contains("\"reqId\":\"r1\"") && ackErrLine.Contains("\"ok\":false")
                    && System.Math.Abs(ModConfig.GameSpeed - 3.0) < 0.01
                    && ModConfig.TargetFps == 50
                    && EcoRender.Mode == EcoMode.Lite
                    && ModConfig.Paused
                    && dropped == null && !eof1 && nextOk == "{\"ok\":1}" && !eof2);
            }
            finally { ln.Stop(); }
        }

        private static void TestCaptchaHiddenTransport()
        {
            byte[] sample = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8 };
            using var transport = CaptchaImageTransport.FromBytes(sample);
            byte[] readBack = transport?.ReadRawBytes();
            bool match = readBack != null && readBack.Length == sample.Length;
            if (match)
                for (int i = 0; i < sample.Length; i++)
                    if (readBack[i] != sample[i]) { match = false; break; }
            Check("CaptchaImageTransport giu tron byte anh PNG o che do an (--hidden)", match);
        }
    }
}
