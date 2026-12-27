using System;
using System.Drawing;
using System.Windows.Forms;

namespace LocalClip
{
    public sealed class DeviceInspectorForm : Form
    {
        private const int MaxRows = 200;
        private readonly ListView _list;
        private readonly Label _statusLabel;
        private readonly CheckBox _pauseBox;
        private bool _paused;

        public DeviceInspectorForm(string hotkeyLabel)
        {
            Text = "local-clip - Device Inspector";
            Size = new Size(860, 440);
            MinimumSize = new Size(640, 320);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(18, 20, 24);
            ForeColor = Color.FromArgb(230, 234, 240);
            Font = new Font("Segoe UI", 9f);

            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 56,
                Padding = new Padding(12, 8, 12, 6),
                BackColor = Color.FromArgb(24, 27, 33)
            };

            var title = new Label
            {
                Dock = DockStyle.Top,
                Height = 20,
                Text = "Press keys on any keyboard to inspect its Raw Input device ID for config.json deviceFilter.",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(130, 185, 255)
            };

            var subtitle = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 20,
                Text = "Active hotkey: " + hotkeyLabel + "   (double-click a row to copy its device ID)",
                ForeColor = Color.FromArgb(170, 178, 190)
            };

            topPanel.Controls.Add(title);
            topPanel.Controls.Add(subtitle);

            var bottomPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 40,
                Padding = new Padding(12, 6, 12, 6),
                BackColor = Color.FromArgb(24, 27, 33)
            };

            _statusLabel = new Label
            {
                AutoSize = true,
                Location = new Point(12, 11),
                Text = "Waiting for keyboard events...",
                ForeColor = Color.FromArgb(180, 188, 200)
            };

            _pauseBox = new CheckBox
            {
                AutoSize = true,
                Text = "Pause",
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(660, 10),
                ForeColor = Color.FromArgb(230, 234, 240)
            };
            _pauseBox.CheckedChanged += (s, e) => { _paused = _pauseBox.Checked; };

            var clearBtn = new Button
            {
                Text = "Clear",
                Width = 80,
                Height = 26,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(745, 7),
                BackColor = Color.FromArgb(40, 46, 56),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            clearBtn.FlatAppearance.BorderColor = Color.FromArgb(72, 82, 98);
            clearBtn.Click += (s, e) => { _list.Items.Clear(); };

            bottomPanel.Controls.Add(_statusLabel);
            bottomPanel.Controls.Add(_pauseBox);
            bottomPanel.Controls.Add(clearBtn);

            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = false,
                BackColor = Color.FromArgb(13, 15, 19),
                ForeColor = Color.FromArgb(230, 234, 240),
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 9f)
            };
            _list.Columns.Add("Time", 92);
            _list.Columns.Add("Status", 100);
            _list.Columns.Add("Key", 110);
            _list.Columns.Add("Action", 62);
            _list.Columns.Add("Device ID", 460);
            _list.DoubleClick += (s, e) =>
            {
                if (_list.SelectedItems.Count > 0)
                {
                    string id = _list.SelectedItems[0].SubItems[4].Text;
                    try
                    {
                        Clipboard.SetText(id);
                        _statusLabel.Text = "Copied device ID to clipboard.";
                    }
                    catch
                    {
                    }
                }
            };

            Controls.Add(_list);
            Controls.Add(bottomPanel);
            Controls.Add(topPanel);
        }

        public void AppendEvent(KeyboardInputEventArgs e)
        {
            if (IsDisposed || !IsHandleCreated || _paused) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<KeyboardInputEventArgs>(AppendEvent), e); } catch { }
                return;
            }

            string status = e.IsAccepted ? "ACCEPTED" : "IGNORED";
            var item = new ListViewItem(e.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff"));
            item.SubItems.Add(status);
            item.SubItems.Add(e.KeyName);
            item.SubItems.Add(e.IsKeyUp ? "UP" : "DOWN");
            item.SubItems.Add(e.DeviceName);

            item.ForeColor = e.IsAccepted ? Color.FromArgb(110, 225, 165) : Color.FromArgb(145, 152, 164);

            _list.BeginUpdate();
            try
            {
                _list.Items.Insert(0, item);
                while (_list.Items.Count > MaxRows)
                    _list.Items.RemoveAt(_list.Items.Count - 1);
            }
            finally
            {
                _list.EndUpdate();
            }

            _statusLabel.Text = string.Format("Last: {0} | {1} {2}", status, e.KeyName, e.IsKeyUp ? "UP" : "DOWN");
        }

        public void NotifyHotkeyFired(string hotkeyLabel)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(NotifyHotkeyFired), hotkeyLabel); } catch { }
                return;
            }

            var item = new ListViewItem(DateTime.Now.ToString("HH:mm:ss.fff"));
            item.SubItems.Add("TRIGGER");
            item.SubItems.Add(hotkeyLabel);
            item.SubItems.Add("SAVE");
            item.SubItems.Add("Sent SaveReplayBuffer to OBS WebSocket");
            item.ForeColor = Color.FromArgb(255, 220, 100);
            item.BackColor = Color.FromArgb(44, 36, 16);

            _list.Items.Insert(0, item);
            while (_list.Items.Count > MaxRows)
                _list.Items.RemoveAt(_list.Items.Count - 1);
        }
    }
}
