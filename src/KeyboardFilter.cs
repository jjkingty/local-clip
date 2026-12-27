using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalClip
{
    public sealed class KeyboardInputEventArgs : EventArgs
    {
        public DateTime Timestamp { get; set; }
        public string DeviceName { get; set; }
        public bool IsAccepted { get; set; }
        public int VirtualKey { get; set; }
        public string KeyName { get; set; }
        public bool IsKeyUp { get; set; }
        public bool IsExtended { get; set; }
    }

    public sealed class KeyboardFilter
    {
        public const int WM_INPUT = 0x00FF;
        public const int RIM_TYPEKEYBOARD = 1;
        public const int RID_INPUT = 0x10000003;
        public const uint RIDI_DEVICENAME = 0x20000007;
        public const uint RIDEV_INPUTSINK = 0x00000100;

        public const ushort RI_KEY_BREAK = 0x0001;
        public const ushort RI_KEY_E0 = 0x0002;

        public const int VK_RETURN = 0x0D;
        public const int VK_SHIFT = 0x10;
        public const int VK_CONTROL = 0x11;
        public const int VK_MENU = 0x12;
        public const int VK_ADD = 0x6B;
        public const int VK_OEM_PLUS = 0xBB;

        private readonly List<string> _deviceTokens = new List<string>();
        private readonly bool _requireCtrl;
        private readonly bool _requireAlt;
        private readonly bool _requireShift;
        private readonly int _triggerVk;
        private readonly TimeSpan _rollover;
        private readonly TimeSpan _cooldown;
        private readonly Func<DateTime> _clock;
        private readonly Dictionary<IntPtr, string> _deviceNameCache = new Dictionary<IntPtr, string>();
        private readonly object _stateLock = new object();

        private bool _ctrlDown;
        private bool _altDown;
        private bool _shiftDown;
        private bool _triggerDown;
        private DateTime _lastTriggerUtc = DateTime.MinValue;
        private DateTime _lastModifierReadyUtc = DateTime.MinValue;
        private bool _latched;

        public event EventHandler HotkeyTriggered;
        public event EventHandler<KeyboardInputEventArgs> RawKeyObserved;

        public int TriggerVirtualKey { get { return _triggerVk; } }
        public string HotkeyLabel { get; private set; }

        public KeyboardFilter(HotkeyConfig hotkey, IEnumerable<string> deviceFilterTokens, Func<DateTime> clock = null)
        {
            _clock = clock ?? (() => DateTime.UtcNow);
            if (hotkey == null) hotkey = new HotkeyConfig();

            bool ctrl = false, alt = false, shift = false;
            var parts = new List<string>();
            if (hotkey.modifiers != null)
            {
                foreach (string rawMod in hotkey.modifiers)
                {
                    string mod = (rawMod ?? string.Empty).Trim().ToLowerInvariant();
                    if (mod == "ctrl" || mod == "control") { ctrl = true; parts.Add("Ctrl"); }
                    else if (mod == "alt" || mod == "menu") { alt = true; parts.Add("Alt"); }
                    else if (mod == "shift") { shift = true; parts.Add("Shift"); }
                }
            }

            _requireCtrl = ctrl;
            _requireAlt = alt;
            _requireShift = shift;
            _triggerVk = ParseKeyName(hotkey.key);
            if (_triggerVk <= 0) _triggerVk = 0x79; // F10 fallback
            _rollover = TimeSpan.FromMilliseconds(Math.Max(0, hotkey.rolloverMs));
            _cooldown = TimeSpan.FromMilliseconds(Math.Max(0, hotkey.cooldownMs));

            parts.Add(string.IsNullOrWhiteSpace(hotkey.key) ? "F10" : hotkey.key.Trim());
            HotkeyLabel = string.Join(" + ", parts.ToArray());

            if (deviceFilterTokens != null)
            {
                foreach (string tok in deviceFilterTokens)
                {
                    if (!string.IsNullOrWhiteSpace(tok))
                        _deviceTokens.Add(tok.Trim());
                }
            }
        }

        public bool IsDeviceAllowed(string deviceName)
        {
            if (_deviceTokens.Count == 0)
                return true;

            if (string.IsNullOrEmpty(deviceName))
                return false;

            for (int i = 0; i < _deviceTokens.Count; i++)
            {
                if (deviceName.IndexOf(_deviceTokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        public static bool RegisterForRawKeyboard(IntPtr hwndTarget)
        {
            RAWINPUTDEVICE[] rid = new RAWINPUTDEVICE[1];
            rid[0].usUsagePage = 0x01;
            rid[0].usUsage = 0x06;
            rid[0].dwFlags = RIDEV_INPUTSINK;
            rid[0].hwndTarget = hwndTarget;

            return RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
        }

        public void ProcessWmInput(IntPtr lParam)
        {
            uint size = 0;
            uint headerSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));

            if (GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize) != 0 || size < headerSize)
                return;

            byte[] buffer = new byte[size];
            GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                IntPtr ptr = handle.AddrOfPinnedObject();
                uint read = GetRawInputData(lParam, RID_INPUT, ptr, ref size, headerSize);
                if (read == unchecked((uint)-1) || read < headerSize + 16)
                    return;

                RAWINPUTHEADER header = (RAWINPUTHEADER)Marshal.PtrToStructure(ptr, typeof(RAWINPUTHEADER));
                if (header.dwType != RIM_TYPEKEYBOARD)
                    return;

                IntPtr kbPtr = new IntPtr(ptr.ToInt64() + headerSize);
                RAWKEYBOARD kb = (RAWKEYBOARD)Marshal.PtrToStructure(kbPtr, typeof(RAWKEYBOARD));

                if (kb.VKey == 0xFF || kb.VKey == 0)
                    return;

                bool isKeyUp = (kb.Flags & RI_KEY_BREAK) != 0;
                bool isExtended = (kb.Flags & RI_KEY_E0) != 0;
                string deviceName = ResolveDeviceName(header.hDevice);

                ProcessKeyEvent(deviceName, kb.VKey, isKeyUp, isExtended);
            }
            finally
            {
                handle.Free();
            }
        }

        public bool ProcessKeyEvent(string deviceName, int vKey, bool isKeyUp, bool isExtended = false)
        {
            int normalizedVk = NormalizeModifierVk(vKey);
            bool accepted = IsDeviceAllowed(deviceName);
            bool triggered = false;

            var observer = RawKeyObserved;
            if (observer != null)
            {
                observer(this, new KeyboardInputEventArgs
                {
                    Timestamp = _clock(),
                    DeviceName = string.IsNullOrEmpty(deviceName) ? "<unknown>" : deviceName,
                    IsAccepted = accepted,
                    VirtualKey = normalizedVk,
                    KeyName = DescribeKey(normalizedVk, isExtended),
                    IsKeyUp = isKeyUp,
                    IsExtended = isExtended
                });
            }

            if (!accepted)
                return false;

            lock (_stateLock)
            {
                DateTime now = _clock();

                if (normalizedVk == VK_CONTROL) _ctrlDown = !isKeyUp;
                else if (normalizedVk == VK_MENU) _altDown = !isKeyUp;
                else if (normalizedVk == VK_SHIFT) _shiftDown = !isKeyUp;
                else if (normalizedVk == _triggerVk) _triggerDown = !isKeyUp;

                bool modsHeld = (!_requireCtrl || _ctrlDown)
                             && (!_requireAlt || _altDown)
                             && (!_requireShift || _shiftDown);

                bool hasModifiers = _requireCtrl || _requireAlt || _requireShift;
                if (modsHeld && hasModifiers)
                    _lastModifierReadyUtc = now;

                bool modsWithinRollover = !hasModifiers
                    || modsHeld
                    || (_lastModifierReadyUtc != DateTime.MinValue && (now - _lastModifierReadyUtc) <= _rollover);

                bool active = _triggerDown && modsWithinRollover && !isKeyUp && normalizedVk == _triggerVk;

                if (!_triggerDown)
                    _latched = false;

                if (active && !_latched)
                {
                    bool outsideCooldown = (_lastTriggerUtc == DateTime.MinValue) || ((now - _lastTriggerUtc) >= _cooldown);
                    _latched = true;
                    if (outsideCooldown)
                    {
                        _lastTriggerUtc = now;
                        _lastModifierReadyUtc = DateTime.MinValue;
                        triggered = true;
                    }
                }
            }

            if (triggered)
            {
                var handler = HotkeyTriggered;
                if (handler != null)
                    handler(this, EventArgs.Empty);
            }

            return triggered;
        }

        public void ResetState()
        {
            lock (_stateLock)
            {
                _ctrlDown = false;
                _altDown = false;
                _shiftDown = false;
                _triggerDown = false;
                _latched = false;
                _lastModifierReadyUtc = DateTime.MinValue;
                _lastTriggerUtc = DateTime.MinValue;
            }
        }

        private static int NormalizeModifierVk(int vk)
        {
            if (vk == 0xA2 || vk == 0xA3) return VK_CONTROL;
            if (vk == 0xA4 || vk == 0xA5) return VK_MENU;
            if (vk == 0xA0 || vk == 0xA1) return VK_SHIFT;
            return vk;
        }

        public static int ParseKeyName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0x79; // F10
            string k = name.Trim().ToUpperInvariant();

            if (k.Length == 1)
            {
                char c = k[0];
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                    return (int)c;
            }

            if (k.StartsWith("F") && k.Length <= 3)
            {
                int fn;
                if (int.TryParse(k.Substring(1), out fn) && fn >= 1 && fn <= 24)
                    return 0x6F + fn;
            }

            switch (k)
            {
                case "ENTER":
                case "RETURN":
                case "NUMPADENTER": return VK_RETURN;
                case "NUMPADADD":
                case "NUMPAD+":
                case "NUMPLUS":
                case "ADD": return VK_ADD;
                case "OEMPLUS":
                case "PLUS":
                case "=": return VK_OEM_PLUS;
                case "SPACE": return 0x20;
                case "TAB": return 0x09;
                case "ESC":
                case "ESCAPE": return 0x1B;
                case "INSERT":
                case "INS": return 0x2D;
                case "DELETE":
                case "DEL": return 0x2E;
                case "HOME": return 0x24;
                case "END": return 0x23;
                case "PAGEUP":
                case "PGUP": return 0x21;
                case "PAGEDOWN":
                case "PGDN": return 0x22;
                case "PAUSE": return 0x13;
                case "SCROLLLOCK": return 0x91;
                case "OEMMINUS":
                case "MINUS":
                case "-": return 0xBD;
                case "SUBTRACT":
                case "NUMPADSUBTRACT": return 0x6D;
                case "MULTIPLY":
                case "NUMPADMULTIPLY": return 0x6A;
                case "DIVIDE":
                case "NUMPADDIVIDE": return 0x6F;
                default:
                    if (k.StartsWith("0X"))
                    {
                        int hex;
                        if (int.TryParse(k.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out hex))
                            return hex;
                    }
                    return 0x79;
            }
        }

        private string ResolveDeviceName(IntPtr hDevice)
        {
            if (hDevice == IntPtr.Zero) return string.Empty;

            lock (_deviceNameCache)
            {
                string cached;
                if (_deviceNameCache.TryGetValue(hDevice, out cached))
                    return cached;
            }

            uint charCount = 0;
            uint res = GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, IntPtr.Zero, ref charCount);
            if (res == unchecked((uint)-1) || charCount == 0)
                return string.Empty;

            var sb = new StringBuilder((int)charCount + 2);
            res = GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, sb, ref charCount);
            if (res == unchecked((uint)-1) || res == 0)
                return string.Empty;

            string name = sb.ToString();
            lock (_deviceNameCache)
            {
                if (_deviceNameCache.Count > 64) _deviceNameCache.Clear();
                _deviceNameCache[hDevice] = name;
            }
            return name;
        }

        public static string DescribeKey(int vKey, bool isExtended)
        {
            if (vKey == VK_RETURN) return isExtended ? "NumpadEnter" : "Enter";
            if (vKey == VK_ADD) return "Numpad+";
            if (vKey == VK_OEM_PLUS) return "OemPlus(=/+)";
            if (vKey >= 0x41 && vKey <= 0x5A) return ((char)vKey).ToString();
            if (vKey >= 0x30 && vKey <= 0x39) return ((char)vKey).ToString();
            if (vKey >= 0x70 && vKey <= 0x87) return "F" + (vKey - 0x6F);
            switch (vKey)
            {
                case 0x08: return "Backspace";
                case 0x09: return "Tab";
                case 0x10: return "Shift";
                case 0x11: return "Ctrl";
                case 0x12: return "Alt";
                case 0x1B: return "Esc";
                case 0x20: return "Space";
                case 0x25: return "Left";
                case 0x26: return "Up";
                case 0x27: return "Right";
                case 0x28: return "Down";
                default: return string.Format("VK_0x{0:X2}", vKey);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWKEYBOARD
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] RAWINPUTDEVICE[] pRawInputDevices,
            uint uiNumDevices,
            uint cbSize);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, StringBuilder pData, ref uint pcbSize);
    }
}
