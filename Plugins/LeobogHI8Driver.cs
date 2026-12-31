using System;
using System.Collections.Generic;
using System.Diagnostics;
using RgbLite;

namespace RgbLite.Plugins
{
    /// <summary>
    /// External RGB driver plugin for LeobogHI8 keyboard (VID 0x258A, PID 0x010C).
    /// Interface 1, UsagePage 0xFF00, Usage 0x0001, 520-byte Feature Report.
    /// Bundles its fixed 96-LED key matrix layout via IFixedGeometryDevice.
    /// </summary>
    public sealed class LeobogHI8Driver : IRgbDevice, IFixedGeometryDevice
    {
        const ushort VendorId       = 0x258A;
        const ushort ProductId      = 0x010C;
        const ushort TargetUsagePg  = 0xFF00;
        const ushort TargetUsage    = 0x0001;
        const int    DefaultPktLen  = 520;
        const int    LedCount       = 90;
        const int    GridWidth      = 65;
        const int    GridHeight     = 25;

        static readonly ushort[] Pids = new ushort[] { ProductId };
        static readonly byte[] PacketHeader = new byte[] { 0x06, 0x08, 0x00, 0x00, 0x01, 0x00, 0x7A, 0x01 };

        // 96-LED coordinates (editable via LedLayoutEditor.exe)
        static readonly int[,] KeyPositions = new int[,]
        {
            {2, 2}, {2, 7}, {3, 11}, {4, 15}, {4, 19}, {2, 23}, {0, 0}, {6, 7}, {8, 11}, {9, 15}, {11, 19}, {8, 23}, 
            {9, 2}, {10, 7}, {12, 11}, {13, 15}, {15, 19}, {12, 23}, {13, 2}, {14, 7}, {16, 11}, {17, 15}, {19, 19}, {0, 0}, 
            {17, 2}, {18, 7}, {20, 11}, {21, 15}, {23, 19}, {0, 0}, {21, 2}, {22, 7}, {24, 11}, {25, 15}, {27, 19}, {28, 23}, 
            {27, 2}, {26, 7}, {28, 11}, {29, 15}, {31, 19}, {0, 0}, {31, 2}, {30, 7}, {32, 11}, {33, 15}, {35, 19}, {0, 0}, 
            {35, 2}, {34, 7}, {36, 11}, {37, 15}, {39, 19}, {42, 23}, {39, 2}, {38, 7}, {40, 11}, {41, 15}, {43, 19}, {48, 23}, 
            {45, 2}, {42, 7}, {44, 11}, {45, 15}, {47, 19}, {0, 0}, {49, 2}, {46, 7}, {48, 11}, {49, 15}, {52, 19}, {0, 0}, 
            {53, 2}, {50, 7}, {52, 11}, {0, 0}, {0, 0}, {55, 23}, {57, 2}, {56, 7}, {57, 11}, {56, 15}, {59, 19}, {59, 23}, 
            {0, 0}, {63, 7}, {63, 11}, {63, 15}, {63, 19}, {63, 23}
        };

        readonly object _lock = new object();
        readonly HidDeviceTransport _hid = new HidDeviceTransport();
        long _lastReconnectTicks;

        public string DeviceKey   { get { return "leobog_hi8"; } }
        public string DisplayName { get { return "LeobogHI8"; } }
        public string Kind        { get { return "leobog_hi8"; } }
        public bool IsConnected   { get { return _hid.IsOpen; } }
        public string StatusText  { get; private set; }

        public LeobogHI8Driver()
        {
            StatusText = "LeobogHI8 未连接";
        }

        public void Initialize(string baseDir)
        {
            EnsureConnected();
        }

        public bool EnsureConnected()
        {
            lock (_lock)
            {
                if (_hid.IsOpen) return true;

                long now = Stopwatch.GetTimestamp();
                if (_lastReconnectTicks != 0 && (now - _lastReconnectTicks) * 1000.0 / Stopwatch.Frequency < 3000.0)
                    return false;
                _lastReconnectTicks = now;

                // Exact match: interface === 1, usage_page === 0xff00, usage === 0x0001, and 520-byte Feature Report collection
                bool ok = _hid.OpenFirst(VendorId, Pids, "mi_01", TargetUsagePg, TargetUsage, DefaultPktLen);
                if (!ok)
                {
                    ok = _hid.OpenFirst(VendorId, Pids, null, TargetUsagePg, TargetUsage, DefaultPktLen);
                }

                StatusText = ok ? "LeobogHI8 (96灯)" : "LeobogHI8 未连接";
                return ok;
            }
        }

        public LedComponent CreateDefaultComponent()
        {
            double defScale = Math.Max(1.0, Math.Min(8.0, Math.Round(150.0 / Math.Max(1, GridWidth), 1)));
            var comp = new LedComponent
            {
                Id = "leobog_hi8_main",
                Name = "LeobogHI8",
                Kind = Kind,
                Channel = 0,
                ModelFile = "",
                X = 12,
                Y = 136,
                Scale = defScale,
                Rotation = 0,
                Flipped = false,
                Brightness = 100,
                Enabled = true
            };
            ApplyGeometry(comp);
            return comp;
        }

        public void ApplyGeometry(LedComponent existing)
        {
            if (existing == null) return;
            existing.Width = GridWidth;
            existing.Height = GridHeight;
            existing.LedCount = LedCount;
            existing.ModelFile = "";
            var coords = new List<int[]>(LedCount);
            for (int i = 0; i < LedCount; i++)
                coords.Add(new int[] { KeyPositions[i, 0], KeyPositions[i, 1] });
            existing.LocalCoords = coords;
        }

        public void SendFrame(ChassisLayout layout, Dictionary<string, byte[]> componentRgbById)
        {
            if (layout == null || componentRgbById == null) return;

            byte[] rgb = null;
            foreach (var c in layout.Components)
            {
                if (!string.Equals(c.Kind, Kind, StringComparison.OrdinalIgnoreCase)) continue;
                byte[] buf;
                if (componentRgbById.TryGetValue(c.Id, out buf) && buf != null)
                {
                    rgb = buf;
                    break;
                }
            }
            if (rgb == null) return;
            SendRgbPacket(rgb);
        }

        public void TurnOff(ChassisLayout layout)
        {
            SendRgbPacket(new byte[LedCount * 3]);
        }

        public void OnSuspend()
        {
            lock (_lock)
            {
                _hid.Close();
                StatusText = "LeobogHI8 已休眠";
            }
        }

        public void OnResume()
        {
            _lastReconnectTicks = 0;
            EnsureConnected();
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _hid.Dispose();
                StatusText = "LeobogHI8 已断开";
            }
        }

        void SendRgbPacket(byte[] rgb)
        {
            if (!EnsureConnected()) return;

            lock (_lock)
            {
                if (!_hid.IsOpen) return;
                int pktLen = (_hid.FeatureReportByteLength >= PacketHeader.Length + LedCount * 3)
                    ? (int)_hid.FeatureReportByteLength
                    : DefaultPktLen;
                byte[] packet = new byte[pktLen];
                Buffer.BlockCopy(PacketHeader, 0, packet, 0, PacketHeader.Length);

                int copyLen = Math.Min(LedCount * 3, rgb != null ? rgb.Length : 0);
                if (copyLen > 0)
                    Buffer.BlockCopy(rgb, 0, packet, PacketHeader.Length, copyLen);

                if (!_hid.SendFeatureReport(packet))
                {
                    _hid.Close();
                    StatusText = "LeobogHI8 连接中断，等待重连";
                }
            }
        }
    }
}
