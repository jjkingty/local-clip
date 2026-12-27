using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LocalClip
{
    internal static class Program
    {
        private const string MutexName = @"Local\LocalClip_SingleInstance_Mutex";
        private const int ATTACH_PARENT_PROCESS = -1;

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            AppConfig config = AppConfig.LoadOrCreate();

            if (args != null && args.Length > 0)
            {
                foreach (string a in args)
                {
                    if (string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase))
                    {
                        EnsureConsoleForCli();
                        return RunSelfTest();
                    }
                    if (string.Equals(a, "--trigger", StringComparison.OrdinalIgnoreCase))
                    {
                        EnsureConsoleForCli();
                        return RunTrigger(config.obs);
                    }
                }
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                if (!createdNew)
                {
                    MessageBox.Show(
                        "local-clip is already running in the system tray.",
                        "local-clip",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return 0;
                }

                Application.Run(new TrayAppContext(config));
                return 0;
            }
        }

        private static void EnsureConsoleForCli()
        {
            try
            {
                if (!Console.IsOutputRedirected)
                    AttachConsole(ATTACH_PARENT_PROCESS);
            }
            catch
            {
            }
        }

        private static int RunTrigger(ObsConfig obsCfg)
        {
            ObsWsResult res = ObsWsClient.SaveReplayBuffer(obsCfg);
            if (res.Success)
            {
                Console.WriteLine("OK: " + res.Message);
                Console.Out.Flush();
                return 0;
            }
            Console.Error.WriteLine("ERROR: " + res.Message);
            Console.Error.Flush();
            return 1;
        }

        private static int RunSelfTest()
        {
            int passed = 0;
            int failed = 0;

            Action<string, bool> check = (name, ok) =>
            {
                if (ok) { passed++; Console.WriteLine("[PASS] " + name); }
                else { failed++; Console.WriteLine("[FAIL] " + name); }
            };

            DateTime now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            string kbA = @"\\?\HID#VID_1234&PID_5678#1";
            string kbB = @"\\?\ACPI#MSFT0001#2";

            // 1. Default Ctrl+Alt+F10 on any keyboard
            var defFilter = new KeyboardFilter(new HotkeyConfig(), null, () => now);
            defFilter.ProcessKeyEvent(kbA, 0xA2, false); // LControl
            defFilter.ProcessKeyEvent(kbA, 0xA4, false); // LMenu (Alt)
            bool hitDefault = defFilter.ProcessKeyEvent(kbA, 0x79, false); // F10
            check("Default Ctrl+Alt+F10 triggers on any keyboard", hitDefault);

            // 2. Holding key does not retrigger
            now = now.AddSeconds(5);
            bool repeat = defFilter.ProcessKeyEvent(kbA, 0x79, false);
            check("Holding trigger key does not repeat-fire", !repeat);
            defFilter.ProcessKeyEvent(kbA, 0x79, true);

            // 3. Cooldown debounce (fresh trigger at current timestamp)
            defFilter.ResetState();
            defFilter.ProcessKeyEvent(kbA, 0xA2, false);
            defFilter.ProcessKeyEvent(kbA, 0xA4, false);
            bool firstHit = defFilter.ProcessKeyEvent(kbA, 0x79, false);
            defFilter.ProcessKeyEvent(kbA, 0x79, true);
            now = now.AddSeconds(1);
            bool debounced = defFilter.ProcessKeyEvent(kbA, 0x79, false);
            defFilter.ProcessKeyEvent(kbA, 0x79, true);
            now = now.AddSeconds(2.1); // total +3.1s since firstHit
            bool afterCooldown = defFilter.ProcessKeyEvent(kbA, 0x79, false);
            check("Cooldown blocks early re-trigger and allows after 3s", firstHit && !debounced && afterCooldown);

            // 4. Device filter restricts cleanly
            var lockedFilter = new KeyboardFilter(new HotkeyConfig(), new[] { "ACPI#MSFT0001" }, () => now);
            lockedFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_CONTROL, false);
            lockedFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_MENU, false);
            bool blocked = lockedFilter.ProcessKeyEvent(kbA, 0x79, false);
            lockedFilter.ProcessKeyEvent(kbB, KeyboardFilter.VK_CONTROL, false);
            lockedFilter.ProcessKeyEvent(kbB, KeyboardFilter.VK_MENU, false);
            bool allowed = lockedFilter.ProcessKeyEvent(kbB, 0x79, false);
            check("Optional deviceFilter ignores non-matching keyboard", !blocked && allowed);

            // 5. Missing modifier does not trigger
            var modFilter = new KeyboardFilter(new HotkeyConfig(), null, () => now);
            modFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_CONTROL, false);
            bool missingAlt = modFilter.ProcessKeyEvent(kbA, 0x79, false);
            check("Missing required modifier does not trigger", !missingAlt);

            // 6. Rollover accepts quick modifier tap then trigger within 400ms
            modFilter.ResetState();
            modFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_CONTROL, false);
            modFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_MENU, false);
            modFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_MENU, true);
            modFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_CONTROL, true);
            now = now.AddMilliseconds(200);
            bool rolloverHit = modFilter.ProcessKeyEvent(kbA, 0x79, false);
            modFilter.ProcessKeyEvent(kbA, 0x79, true);
            now = now.AddSeconds(4);
            modFilter.ResetState();
            modFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_CONTROL, false);
            modFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_MENU, false);
            modFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_MENU, true);
            modFilter.ProcessKeyEvent(kbA, KeyboardFilter.VK_CONTROL, true);
            now = now.AddMilliseconds(700);
            bool rolloverMiss = modFilter.ProcessKeyEvent(kbA, 0x79, false);
            check("Rollover window accepts +200ms and rejects +700ms", rolloverHit && !rolloverMiss);

            // 7. OBS WebSocket v5 SHA256-Base64 auth check
            string token = ObsWsClient.ComputeAuthToken("pw", "salt", "chal");
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                string secret = Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes("pwsalt")));
                string expected = Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(secret + "chal")));
                check("OBS WebSocket v5 auth token matches spec", token == expected && token.Length == 44);
            }

            // 8. GameWatcher lifecycle
            DateTime wt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var watcher = new GameWatcher(null, TimeSpan.FromSeconds(30));
            watcher.SetGames(GameWatcher.ParseGamesText("# comment\ncs2.exe\n"));
            var dLaunch = watcher.Evaluate(new[] { "CS2" }, false, wt);
            var dWait = watcher.Evaluate(new[] { "explorer" }, true, wt.AddSeconds(20));
            var dStop = watcher.Evaluate(new[] { "explorer" }, true, wt.AddSeconds(50));
            check("GameWatcher launches on game start & stops after grace period",
                dLaunch.Action == WatcherAction.LaunchObs &&
                dWait.Action == WatcherAction.None &&
                dStop.Action == WatcherAction.StopObs);

            // 9. EnumWindows check
            bool enumOk = false;
            try
            {
                List<string> vis = TrayAppContext.EnumerateVisibleProcessNames();
                enumOk = vis != null;
            }
            catch
            {
                enumOk = false;
            }
            check("Single-pass EnumWindows succeeds cleanly", enumOk);

            Console.WriteLine(string.Format("Self-test: {0} passed, {1} failed.", passed, failed));
            Console.Out.Flush();
            return failed == 0 ? 0 : 1;
        }
    }
}
