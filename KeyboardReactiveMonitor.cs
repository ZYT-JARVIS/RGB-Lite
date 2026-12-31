using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace RgbLite
{
    /// <summary>
    /// Lightweight on-demand global keyboard reactive monitor using Windows Raw Input (RIDEV_INPUTSINK).
    /// - Zero input latency and anti-cheat friendly (passive observation, never hooks/blocks keystrokes).
    /// - Works even when RgbLite is minimized to the system tray.
    /// - Maps Windows virtual keys + scan codes to the exact 65x25 staggered 75% key matrix
    ///   (matching LeobogHI8Driver.cs) and transforms them into live 320x200 canvas coordinates.
    /// - Completely unregistered (0% CPU) whenever the active effect does not define onCanvasTapped(x, y).
    /// </summary>
    public sealed class KeyboardReactiveMonitor : IDisposable
    {
        const int WM_INPUT = 0x00FF;
        const int RIM_TYPEKEYBOARD = 1;
        const uint RID_INPUT = 0x10000003;
        const uint RIDEV_REMOVE = 0x00000001;
        const uint RIDEV_INPUTSINK = 0x00000100;
        const ushort RI_KEY_BREAK = 0x0001;
        const ushort RI_KEY_E0 = 0x0002;

        // Normalized synthetic key IDs to distinguish L/R modifiers cleanly
        const int KeyLShift = 0xA0;
        const int KeyRShift = 0xA1;
        const int KeyLCtrl  = 0xA2;
        const int KeyRCtrl  = 0xA3;
        const int KeyLAlt   = 0xA4;
        const int KeyRAlt   = 0xA5;

        HwndSource _hwndSource;
        IntPtr _hwnd;
        bool _active;
        bool _disposed;
        readonly HashSet<int> _heldKeys = new HashSet<int>();

        /// <summary>
        /// Fired on key press (non-repeating) with normalized (gridX, gridY) in 65x25 keyboard coordinates.
        /// </summary>
        public event Action<double, double> KeyPressed;

        public bool IsActive { get { return _active; } }

        // Exact 65x25 (1u = 4 grid units) coordinates matching LedLayoutEditor\KeyboardTemplate.cs & LeobogHI8Driver.cs
        static readonly Dictionary<int, double[]> KeyGridMap = BuildKeyGridMap();

        static Dictionary<int, double[]> BuildKeyGridMap()
        {
            var m = new Dictionary<int, double[]>();

            // Row 0: F-Row (gy = 2)
            m[0x1B] = new double[] {  2, 2 }; // ESC
            m[0x70] = new double[] {  9, 2 }; // F1
            m[0x71] = new double[] { 13, 2 }; // F2
            m[0x72] = new double[] { 17, 2 }; // F3
            m[0x73] = new double[] { 21, 2 }; // F4
            m[0x74] = new double[] { 27, 2 }; // F5
            m[0x75] = new double[] { 31, 2 }; // F6
            m[0x76] = new double[] { 35, 2 }; // F7
            m[0x77] = new double[] { 39, 2 }; // F8
            m[0x78] = new double[] { 45, 2 }; // F9
            m[0x79] = new double[] { 49, 2 }; // F10
            m[0x7A] = new double[] { 53, 2 }; // F11
            m[0x7B] = new double[] { 57, 2 }; // F12

            // Row 1: Number Row (gy = 7)
            m[0xC0] = new double[] {  2, 7 }; // ` ~
            m[0x31] = new double[] {  6, 7 }; // 1
            m[0x32] = new double[] { 10, 7 }; // 2
            m[0x33] = new double[] { 14, 7 }; // 3
            m[0x34] = new double[] { 18, 7 }; // 4
            m[0x35] = new double[] { 22, 7 }; // 5
            m[0x36] = new double[] { 26, 7 }; // 6
            m[0x37] = new double[] { 30, 7 }; // 7
            m[0x38] = new double[] { 34, 7 }; // 8
            m[0x39] = new double[] { 38, 7 }; // 9
            m[0x30] = new double[] { 42, 7 }; // 0
            m[0xBD] = new double[] { 46, 7 }; // -
            m[0xBB] = new double[] { 50, 7 }; // =
            m[0x08] = new double[] { 56, 7 }; // Backspace
            m[0x2E] = new double[] { 63, 7 }; // Delete
            m[0x2D] = new double[] { 63, 7 }; // Insert fallback

            // Row 2: QWERTY Row (gy = 11)
            m[0x09] = new double[] {  3, 11 }; // Tab
            m['Q']  = new double[] {  8, 11 };
            m['W']  = new double[] { 12, 11 };
            m['E']  = new double[] { 16, 11 };
            m['R']  = new double[] { 20, 11 };
            m['T']  = new double[] { 24, 11 };
            m['Y']  = new double[] { 28, 11 };
            m['U']  = new double[] { 32, 11 };
            m['I']  = new double[] { 36, 11 };
            m['O']  = new double[] { 40, 11 };
            m['P']  = new double[] { 44, 11 };
            m[0xDB] = new double[] { 48, 11 }; // [
            m[0xDD] = new double[] { 52, 11 }; // ]
            m[0xDC] = new double[] { 57, 11 }; // \
            m[0x21] = new double[] { 63, 11 }; // PgUp
            m[0x24] = new double[] { 63, 11 }; // Home fallback

            // Row 3: ASDF Row (gy = 15)
            m[0x14] = new double[] {  4, 15 }; // CapsLock
            m['A']  = new double[] {  9, 15 };
            m['S']  = new double[] { 13, 15 };
            m['D']  = new double[] { 17, 15 };
            m['F']  = new double[] { 21, 15 };
            m['G']  = new double[] { 25, 15 };
            m['H']  = new double[] { 29, 15 };
            m['J']  = new double[] { 33, 15 };
            m['K']  = new double[] { 37, 15 };
            m['L']  = new double[] { 41, 15 };
            m[0xBA] = new double[] { 45, 15 }; // ;
            m[0xDE] = new double[] { 49, 15 }; // '
            m[0x0D] = new double[] { 56, 15 }; // Enter
            m[0x22] = new double[] { 63, 15 }; // PgDn

            // Row 4: ZXCV Row (gy = 19)
            m[KeyLShift] = new double[] {  4, 19 };
            m['Z']  = new double[] { 11, 19 };
            m['X']  = new double[] { 15, 19 };
            m['C']  = new double[] { 19, 19 };
            m['V']  = new double[] { 23, 19 };
            m['B']  = new double[] { 27, 19 };
            m['N']  = new double[] { 31, 19 };
            m['M']  = new double[] { 35, 19 };
            m[0xBC] = new double[] { 39, 19 }; // ,
            m[0xBE] = new double[] { 43, 19 }; // .
            m[0xBF] = new double[] { 47, 19 }; // /
            m[KeyRShift] = new double[] { 52, 19 };
            m[0x26] = new double[] { 59, 19 }; // Up Arrow
            m[0x23] = new double[] { 63, 19 }; // End

            // Row 5: Bottom Row (gy = 23)
            m[KeyLCtrl] = new double[] {  2, 23 };
            m[0x5B]     = new double[] {  8, 23 }; // LWin
            m[KeyLAlt]  = new double[] { 12, 23 };
            m[0x20]     = new double[] { 28, 23 }; // Space
            m[KeyRAlt]  = new double[] { 42, 23 };
            m[0x5C]     = new double[] { 48, 23 }; // RWin / Fn
            m[0x5D]     = new double[] { 48, 23 }; // Apps / Menu
            m[KeyRCtrl] = new double[] { 48, 23 }; // RCtrl
            m[0x25]     = new double[] { 55, 23 }; // Left Arrow
            m[0x28]     = new double[] { 59, 23 }; // Down Arrow
            m[0x27]     = new double[] { 63, 23 }; // Right Arrow

            // Numpad & miscellaneous fallbacks (right area of keyboard)
            for (int vk = 0x60; vk <= 0x6F; vk++)
                m[vk] = new double[] { 58, 15 };
            m[0x2C] = new double[] { 61, 2 }; // PrintScreen
            m[0x91] = new double[] { 61, 2 }; // ScrollLock
            m[0x13] = new double[] { 61, 2 }; // Pause

            return m;
        }

        public void AttachToWindow(Window window)
        {
            if (window == null || _hwndSource != null) return;
            var helper = new WindowInteropHelper(window);
            if (helper.Handle == IntPtr.Zero) return;
            _hwnd = helper.Handle;
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            if (_hwndSource != null)
                _hwndSource.AddHook(WndProc);
        }

        public void SetActive(bool active)
        {
            if (_disposed) return;
            if (_active == active) return;
            if (_hwnd == IntPtr.Zero) return;

            var rid = new RAWINPUTDEVICE
            {
                usUsagePage = 0x01,
                usUsage = 0x06,
                dwFlags = active ? RIDEV_INPUTSINK : RIDEV_REMOVE,
                hwndTarget = active ? _hwnd : IntPtr.Zero
            };

            if (RegisterRawInputDevices(new RAWINPUTDEVICE[] { rid }, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
            {
                _active = active;
                _heldKeys.Clear();
            }
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_INPUT && _active)
            {
                ProcessRawInput(lParam);
            }
            return IntPtr.Zero;
        }

        void ProcessRawInput(IntPtr hRawInput)
        {
            uint size = (uint)Marshal.SizeOf(typeof(RAWINPUT_KEYBOARD));
            RAWINPUT_KEYBOARD raw;
            uint res = GetRawInputData(hRawInput, RID_INPUT, out raw, ref size, (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER)));
            if (res == unchecked((uint)-1) || raw.header.dwType != RIM_TYPEKEYBOARD) return;

            ushort vkey = raw.keyboard.VKey;
            if (vkey == 0 || vkey == 0xFF) return;

            bool isBreak = (raw.keyboard.Flags & RI_KEY_BREAK) != 0;
            bool isE0 = (raw.keyboard.Flags & RI_KEY_E0) != 0;
            int normKey = NormalizeKey(vkey, raw.keyboard.MakeCode, isE0);

            if (isBreak)
            {
                _heldKeys.Remove(normKey);
                return;
            }

            // Ignore OS auto-repeat while a key is held down
            if (_heldKeys.Count > 16) _heldKeys.Clear();
            if (!_heldKeys.Add(normKey)) return;

            double[] grid;
            if (!KeyGridMap.TryGetValue(normKey, out grid))
                grid = new double[] { 32.5, 12.5 };

            var cb = KeyPressed;
            if (cb != null) cb(grid[0], grid[1]);
        }

        static int NormalizeKey(ushort vkey, ushort makeCode, bool isE0)
        {
            if (vkey == 0x10) // VK_SHIFT
                return (makeCode == 0x36) ? KeyRShift : KeyLShift;
            if (vkey == 0x11) // VK_CONTROL
                return isE0 ? KeyRCtrl : KeyLCtrl;
            if (vkey == 0x12) // VK_MENU (Alt)
                return isE0 ? KeyRAlt : KeyLAlt;
            return vkey;
        }

        /// <summary>
        /// Transforms a 65x25 keyboard key coordinate into live 320x200 canvas coordinates,
        /// honoring the keyboard component's current position, scale, rotation, and flip state.
        /// Falls back to proportional full-canvas mapping if no keyboard component is enabled.
        /// </summary>
        public static void MapKeyToCanvas(ChassisLayout layout, double gridX, double gridY, out double canvasX, out double canvasY)
        {
            LedComponent kb = null;
            if (layout != null && layout.Components != null)
            {
                // 1. Prefer LeobogHI8 or any 65x25 keyboard component
                foreach (var c in layout.Components)
                {
                    if (!c.Enabled) continue;
                    if (string.Equals(c.Kind, "leobog_hi8", StringComparison.OrdinalIgnoreCase) ||
                        (c.Width == 65 && c.Height == 25))
                    {
                        kb = c;
                        break;
                    }
                }
                // 2. Fallback: any enabled component whose name indicates a keyboard
                if (kb == null)
                {
                    foreach (var c in layout.Components)
                    {
                        if (!c.Enabled || string.IsNullOrEmpty(c.Name)) continue;
                        if (c.Name.IndexOf("键盘", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            c.Name.IndexOf("keyboard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            c.Name.IndexOf("hi8", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            kb = c;
                            break;
                        }
                    }
                }
            }

            if (kb != null)
            {
                double w = Math.Max(1.0, kb.Width);
                double h = Math.Max(1.0, kb.Height);
                double lx = gridX * (w / 65.0);
                double ly = gridY * (h / 25.0);
                if (kb.Flipped) lx = (w - 1.0) - lx;

                double cxLocal = (w - 1.0) / 2.0;
                double cyLocal = (h - 1.0) / 2.0;
                double rad = kb.Rotation * Math.PI / 180.0;
                double cos = Math.Cos(rad);
                double sin = Math.Sin(rad);
                double centerX = kb.X + (w * kb.Scale) / 2.0;
                double centerY = kb.Y + (h * kb.Scale) / 2.0;
                double dx = (lx - cxLocal) * kb.Scale;
                double dy = (ly - cyLocal) * kb.Scale;

                canvasX = Math.Max(0.0, Math.Min(319.0, centerX + dx * cos - dy * sin));
                canvasY = Math.Max(0.0, Math.Min(199.0, centerY + dx * sin + dy * cos));
                return;
            }

            // No keyboard on canvas -> spread across full 320x200 canvas so fans/RAM still react directionally
            canvasX = Math.Max(0.0, Math.Min(319.0, (gridX / 65.0) * 320.0));
            canvasY = Math.Max(0.0, Math.Min(199.0, (gridY / 25.0) * 200.0));
        }

        public void Dispose()
        {
            if (_disposed) return;
            SetActive(false);
            _disposed = true;
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RAWKEYBOARD
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RAWINPUT_KEYBOARD
        {
            public RAWINPUTHEADER header;
            public RAWKEYBOARD keyboard;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, out RAWINPUT_KEYBOARD pData, ref uint pcbSize, uint cbSizeHeader);
    }
}
