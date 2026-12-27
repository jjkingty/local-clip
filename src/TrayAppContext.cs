using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LocalClip
{
    public sealed class TrayAppContext : ApplicationContext
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        private readonly AppConfig _config;
        private readonly RawInputSinkForm _sinkForm;
        private readonly KeyboardFilter _filter;
        private readonly GameWatcher _gameWatcher;
        private readonly System.Windows.Forms.Timer _watcherTimer;
        private readonly ToolStripMenuItem _autoWatchItem;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _customIcon;
        private readonly IntPtr _hIconToDestroy;
        private DeviceInspectorForm _inspectorForm;
        private int _saveInFlight;
        private int _watcherTickInFlight;
        private bool _autoWatchEnabled;
        private bool _disposed;

        public TrayAppContext(AppConfig config)
        {
            _config = config ?? new AppConfig();
            _autoWatchEnabled = _config.obs.autoStartForGames;

            _filter = new KeyboardFilter(_config.hotkey, _config.deviceFilter);
            _filter.HotkeyTriggered += OnHotkeyTriggered;
            _filter.RawKeyObserved += OnRawKeyObserved;

            _gameWatcher = new GameWatcher(
                GameWatcher.DefaultGamesFilePath,
                TimeSpan.FromSeconds(_config.obs.exitGraceSeconds));

            _sinkForm = new RawInputSinkForm(_filter);
            KeyboardFilter.RegisterForRawKeyboard(_sinkForm.Handle);

            _customIcon = CreateTrayIcon(out _hIconToDestroy);

            _autoWatchItem = new ToolStripMenuItem("Auto-Start OBS for Games", null, (s, e) =>
            {
                _autoWatchEnabled = !_autoWatchEnabled;
                _autoWatchItem.Checked = _autoWatchEnabled;
            })
            {
                Checked = _autoWatchEnabled
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem("Start Replay Buffer (OBS)", null, OnStartObsClick));
            menu.Items.Add(new ToolStripMenuItem("Stop Replay Buffer", null, OnStopObsClick));
            menu.Items.Add(_autoWatchItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Save Clip Now (" + _filter.HotkeyLabel + ")", null, (s, e) => TriggerSaveClipAsync()));
            menu.Items.Add(new ToolStripMenuItem("Open Clips Folder", null, OnOpenClipsClick));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Device Inspector", null, OnOpenInspectorClick));
            menu.Items.Add(new ToolStripMenuItem("Edit games.txt", null, OnOpenGamesTxtClick));
            menu.Items.Add(new ToolStripMenuItem("Edit config.json", null, OnOpenConfigClick));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (s, e) => ExitThread()));

            _trayIcon = new NotifyIcon
            {
                Icon = _customIcon,
                Text = "local-clip (" + _filter.HotkeyLabel + ")",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += OnOpenInspectorClick;

            _watcherTimer = new System.Windows.Forms.Timer
            {
                Interval = _config.obs.watcherIntervalSeconds * 1000
            };
            _watcherTimer.Tick += OnWatcherTimerTick;
            _watcherTimer.Start();
        }

        public static List<string> EnumerateVisibleProcessNames()
        {
            var seenPids = new HashSet<uint>();
            var names = new List<string>(16);

            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd) || GetWindowTextLength(hWnd) == 0)
                    return true;

                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == 0 || !seenPids.Add(pid))
                    return true;

                string name = GetProcessBaseName(pid);
                if (!string.IsNullOrEmpty(name))
                    names.Add(name);

                return true;
            }, IntPtr.Zero);

            return names;
        }

        private static string GetProcessBaseName(uint pid)
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(512);
                int cap = sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref cap) && cap > 0)
                    return Path.GetFileNameWithoutExtension(sb.ToString(0, cap));
                return null;
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        private void OnRawKeyObserved(object sender, KeyboardInputEventArgs e)
        {
            var form = _inspectorForm;
            if (form != null && !form.IsDisposed)
                form.AppendEvent(e);
        }

        private void OnHotkeyTriggered(object sender, EventArgs e)
        {
            var form = _inspectorForm;
            if (form != null && !form.IsDisposed)
                form.NotifyHotkeyFired(_filter.HotkeyLabel);

            TriggerSaveClipAsync();
        }

        private void TriggerSaveClipAsync()
        {
            if (Interlocked.Exchange(ref _saveInFlight, 1) == 1)
                return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    ObsWsResult res = ObsWsClient.SaveReplayBuffer(_config.obs);
                    if (res.Success)
                    {
                        if (_config.notifications.sound)
                        {
                            try { SystemSounds.Asterisk.Play(); } catch { }
                        }
                        if (_config.notifications.balloon)
                            ShowBalloon("Clip Saved", "Saved replay clip to " + _config.ResolvedClipsDir, ToolTipIcon.Info, 2800);
                    }
                    else if (_config.notifications.sound)
                    {
                        try { SystemSounds.Exclamation.Play(); } catch { }
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _saveInFlight, 0);
                }
            });
        }

        private void OnWatcherTimerTick(object sender, EventArgs e)
        {
            if (!_autoWatchEnabled || _disposed) return;
            if (Interlocked.Exchange(ref _watcherTickInFlight, 1) == 1) return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    _gameWatcher.ReloadGamesFileIfNeeded();
                    List<string> visible = EnumerateVisibleProcessNames();
                    bool obsRunning = IsObsRunning();

                    WatcherDecision decision = _gameWatcher.Evaluate(visible, obsRunning, DateTime.UtcNow);
                    if (decision.Action == WatcherAction.LaunchObs)
                    {
                        if (!LaunchObs())
                            _gameWatcher.NotifyAutoLaunchFailed();
                    }
                    else if (decision.Action == WatcherAction.StopObs)
                    {
                        StopObsGracefully();
                    }
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _watcherTickInFlight, 0);
                }
            });
        }

        private static bool IsObsRunning()
        {
            Process[] obs = Process.GetProcessesByName("obs64");
            bool running = obs.Length > 0;
            for (int i = 0; i < obs.Length; i++) obs[i].Dispose();
            return running;
        }

        private bool LaunchObs()
        {
            string exe = _config.obs.exePath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                return false;

            try
            {
                string clipsDir = _config.ResolvedClipsDir;
                if (!Directory.Exists(clipsDir))
                    Directory.CreateDirectory(clipsDir);

                string args = string.Format(
                    "--profile \"{0}\" --collection \"{1}\" --startreplaybuffer --minimize-to-tray",
                    _config.obs.profile,
                    _config.obs.collection);

                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    WorkingDirectory = Path.GetDirectoryName(exe),
                    UseShellExecute = true
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void StopObsGracefully()
        {
            try { ObsWsClient.StopReplayBuffer(_config.obs, 3000); } catch { }

            Process[] obsProcs = Process.GetProcessesByName("obs64");
            foreach (Process proc in obsProcs)
            {
                try { SendWmCloseToProcess(proc.Id); } catch { }
                finally { proc.Dispose(); }
            }
        }

        private void OnStartObsClick(object sender, EventArgs e)
        {
            if (IsObsRunning())
            {
                _gameWatcher.NotifyManualObsStart();
                return;
            }
            if (LaunchObs())
                _gameWatcher.NotifyManualObsStart();
        }

        private void OnStopObsClick(object sender, EventArgs e)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (!IsObsRunning()) return;
                _gameWatcher.NotifyManualObsStop();
                ObsWsClient.StopReplayBuffer(_config.obs, 3000);
                StopObsGracefully();
            });
        }

        private void OnOpenClipsClick(object sender, EventArgs e)
        {
            try
            {
                string dir = _config.ResolvedClipsDir;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch
            {
            }
        }

        private void OnOpenGamesTxtClick(object sender, EventArgs e)
        {
            try
            {
                string path = _gameWatcher.GamesFilePath;
                if (!File.Exists(path))
                    File.WriteAllText(path, "# Add one process name per line (without .exe)\r\n");
                Process.Start("notepad.exe", "\"" + path + "\"");
            }
            catch
            {
            }
        }

        private void OnOpenConfigClick(object sender, EventArgs e)
        {
            try
            {
                string path = AppConfig.DefaultConfigPath;
                if (!File.Exists(path)) AppConfig.LoadOrCreate(path);
                Process.Start("notepad.exe", "\"" + path + "\"");
            }
            catch
            {
            }
        }

        private void OnOpenInspectorClick(object sender, EventArgs e)
        {
            if (_inspectorForm == null || _inspectorForm.IsDisposed)
            {
                _inspectorForm = new DeviceInspectorForm(_filter.HotkeyLabel);
                _inspectorForm.FormClosed += (s, args) => { _inspectorForm = null; };
            }
            if (!_inspectorForm.Visible) _inspectorForm.Show();
            _inspectorForm.WindowState = FormWindowState.Normal;
            _inspectorForm.Activate();
        }

        private void ShowBalloon(string title, string text, ToolTipIcon icon, int timeoutMs)
        {
            if (_disposed || _sinkForm == null || _sinkForm.IsDisposed) return;
            Action show = () =>
            {
                if (!_disposed && _trayIcon != null)
                    _trayIcon.ShowBalloonTip(timeoutMs, title, text, icon);
            };
            if (_sinkForm.InvokeRequired)
            {
                try { _sinkForm.BeginInvoke(show); } catch { }
            }
            else
            {
                show();
            }
        }

        protected override void ExitThreadCore()
        {
            if (!_disposed)
            {
                _disposed = true;
                if (_watcherTimer != null)
                {
                    _watcherTimer.Stop();
                    _watcherTimer.Dispose();
                }
                if (_inspectorForm != null && !_inspectorForm.IsDisposed)
                {
                    _inspectorForm.Close();
                    _inspectorForm.Dispose();
                }
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                if (_customIcon != null) _customIcon.Dispose();
                if (_hIconToDestroy != IntPtr.Zero) DestroyIcon(_hIconToDestroy);
                _sinkForm.Close();
                _sinkForm.Dispose();
            }
            base.ExitThreadCore();
        }

        private static Icon CreateTrayIcon(out IntPtr rawHandle)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var bg = new SolidBrush(Color.FromArgb(20, 24, 32)))
                using (var border = new Pen(Color.FromArgb(90, 140, 220), 2f))
                {
                    g.FillEllipse(bg, 2, 2, 28, 28);
                    g.DrawEllipse(border, 2, 2, 28, 28);
                }

                using (var dot = new SolidBrush(Color.FromArgb(228, 72, 82)))
                {
                    g.FillEllipse(dot, 10, 10, 12, 12);
                }

                rawHandle = bmp.GetHicon();
                return Icon.FromHandle(rawHandle);
            }
        }

        private static void SendWmCloseToProcess(int pid)
        {
            EnumWindows((hWnd, lParam) =>
            {
                uint wndPid;
                GetWindowThreadProcessId(hWnd, out wndPid);
                if ((int)wndPid == pid)
                    PostMessage(hWnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private sealed class RawInputSinkForm : Form
        {
            private readonly KeyboardFilter _filter;

            public RawInputSinkForm(KeyboardFilter filter)
            {
                _filter = filter;
                ShowInTaskbar = false;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(-32000, -32000);
                Size = new Size(1, 1);
                Opacity = 0;
                var unused = Handle;
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    cp.ExStyle |= 0x00000080;
                    return cp;
                }
            }

            protected override void SetVisibleCore(bool value)
            {
                base.SetVisibleCore(false);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == KeyboardFilter.WM_INPUT)
                {
                    _filter.ProcessWmInput(m.LParam);
                    return;
                }
                base.WndProc(ref m);
            }
        }
    }
}
