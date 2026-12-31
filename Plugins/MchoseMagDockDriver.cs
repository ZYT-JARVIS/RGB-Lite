using System;
using System.Collections.Generic;
using System.Diagnostics;
using RgbLite;

namespace RgbLite.Plugins
{
    /// <summary>
    /// External RGB driver plugin for MCHOSE MagDock (VID 0x3837, PID 0x1012).
    /// Implements official M HUB "base-dock-rgb" real-time 12-LED perimeter RGB protocol (RAM-only, zero Flash wear):
    ///   - Output Report (65 bytes, ReportId=0x00, Header=0xAA)
    ///   - CMD 0x07 (7):  Capture original onboard lighting state
    ///   - CMD 0x27 (39): Enter / Exit LightSync real-time mode (lightSyncStatus=1 / 0)
    ///   - CMD 0x29 (41): Stream 12 x RGB (36 bytes) at up to 20 FPS
    /// </summary>
    public sealed class MchoseMagDockDriver : IRgbDevice, IFixedGeometryDevice
    {
        const ushort VendorId      = 0x3837;
        const ushort ProductId     = 0x1012;
        const ushort TargetUsagePg = 0xFF00;
        const ushort TargetUsage   = 0x0001;
        const int    ReportLen     = 65; // 1-byte Report ID (0x00) + 64-byte payload
        const byte   MagicHeader   = 0xAA;
        const byte   CmdQueryState = 7;
        const byte   CmdSetSync    = 39;
        const byte   CmdWriteRgb   = 41;
        const int    LedCount      = 12;
        const int    GridWidth     = 9;
        const int    GridHeight    = 14;

        static readonly ushort[] Pids = new ushort[] { ProductId };

        // 12-LED rounded-rectangle perimeter matching M HUB G0(12, oC) clockwise from top-center
        static readonly int[,] DockCoords = new int[,]
        {
            {2, 1}, {2, 3}, {2, 5}, {2, 7}, {2, 9}, {4, 9}, {6, 9}, {6, 7}, {6, 5}, {6, 3}, {6, 1}, {4, 1}
        };

        readonly object _lock = new object();
        readonly HidDeviceTransport _hid = new HidDeviceTransport();
        long _lastReconnectTicks;
        long _lastSendTicks;
        bool _syncEntered;

        // Captured original onboard state so we cleanly restore it on exit
        byte[] _capturedParams;

        public string DeviceKey   { get { return "mchose_magdock"; } }
        public string DisplayName { get { return "MCHOSE MagDock 底座"; } }
        public string Kind        { get { return "mchose_magdock"; } }
        public bool IsConnected   { get { return _hid.IsOpen; } }
        public string StatusText  { get; private set; }

        public MchoseMagDockDriver()
        {
            StatusText = "MagDock 未连接";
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

                bool ok = _hid.OpenFirst(VendorId, Pids, null, TargetUsagePg, TargetUsage, 0);
                if (!ok) ok = _hid.OpenFirst(VendorId, Pids, null);

                if (ok)
                {
                    _syncEntered = false;
                    TryCaptureAndEnterSync();
                    StatusText = "MagDock 底座 (12灯)";
                }
                else
                {
                    StatusText = "MagDock 未连接";
                }
                return ok;
            }
        }

        public LedComponent CreateDefaultComponent()
        {
            var comp = new LedComponent
            {
                Id = "mchose_magdock_main",
                Name = "MCHOSE MagDock 底座",
                Kind = Kind,
                Channel = 0,
                ModelFile = "",
                X = 278,
                Y = 140,
                Scale = 3.0,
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
                coords.Add(new int[] { DockCoords[i, 0], DockCoords[i, 1] });
            existing.LocalCoords = coords;
        }

        public void SendFrame(ChassisLayout layout, Dictionary<string, byte[]> componentRgbById)
        {
            if (layout == null || componentRgbById == null) return;

            // Official M HUB maxFps = 20 (~50ms throttle)
            long now = Stopwatch.GetTimestamp();
            if (_lastSendTicks != 0 && (now - _lastSendTicks) * 1000.0 / Stopwatch.Frequency < 48.0)
                return;
            _lastSendTicks = now;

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
            _lastSendTicks = 0;
            SendRgbPacket(new byte[LedCount * 3]);
        }

        public void OnSuspend()
        {
            lock (_lock)
            {
                TryRestoreLocalState();
                _hid.Close();
                _syncEntered = false;
                StatusText = "MagDock 已休眠";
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
                TryRestoreLocalState();
                _hid.Dispose();
                _syncEntered = false;
                StatusText = "MagDock 已断开";
            }
        }

        void TryCaptureAndEnterSync()
        {
            try
            {
                // 1. Optional quick query of current onboard lighting state (CMD 7)
                byte[] query = BuildPacket(CmdQueryState, 0, 0, null);
                _hid.WriteReport(query, 250);
                byte[] resp = new byte[ReportLen];
                int read = _hid.ReadReport(resp, 200);
                if (read >= 16 && resp[1] == MagicHeader && resp[2] == CmdQueryState)
                {
                    // resp[0]=ReportId(0), resp[1..6]=header, resp[7..]=state payload
                    int baseOff = 7;
                    byte dir = (baseOff + 29 < read) ? resp[baseOff + 29] : (byte)0;
                    _capturedParams = new byte[]
                    {
                        resp[baseOff + 0], // switchVal
                        resp[baseOff + 1], // mode
                        resp[baseOff + 2], // modeNum
                        resp[baseOff + 3], // speed
                        resp[baseOff + 4], // brightness
                        0,                 // lightSyncStatus = 0 (local mode)
                        resp[baseOff + 6], // baseR
                        resp[baseOff + 7], // baseG
                        resp[baseOff + 8], // baseB
                        dir                // direction
                    };
                }
            }
            catch { }

            // 2. Enter LightSync real-time mode (CMD 39, mode=5, brightness=4, lightSyncStatus=1)
            try
            {
                byte[] enterParams = new byte[] { 1, 5, 5, 2, 4, 1, 0, 0, 0, 0 };
                if (_capturedParams != null && _capturedParams.Length >= 10)
                {
                    enterParams[2] = _capturedParams[2];
                    enterParams[3] = _capturedParams[3];
                    enterParams[6] = _capturedParams[6];
                    enterParams[7] = _capturedParams[7];
                    enterParams[8] = _capturedParams[8];
                    enterParams[9] = _capturedParams[9];
                }
                _hid.WriteReport(BuildPacket(CmdSetSync, 0, 0, enterParams), 300);
                _syncEntered = true;
            }
            catch { }
        }

        void TryRestoreLocalState()
        {
            if (!_hid.IsOpen || !_syncEntered) return;
            try
            {
                byte[] restoreParams = _capturedParams ?? new byte[] { 1, 1, 5, 2, 4, 0, 0, 150, 255, 0 };
                restoreParams[5] = 0; // lightSyncStatus = 0 -> restore dock's onboard effect
                _hid.WriteReport(BuildPacket(CmdSetSync, 0, 0, restoreParams), 250);
            }
            catch { }
        }

        void SendRgbPacket(byte[] rgb)
        {
            if (!EnsureConnected()) return;

            lock (_lock)
            {
                if (!_hid.IsOpen) return;
                try
                {
                    if (!_syncEntered) TryCaptureAndEnterSync();

                    byte[] payload = new byte[LedCount * 3];
                    int copyLen = Math.Min(payload.Length, rgb != null ? rgb.Length : 0);
                    if (copyLen > 0) Buffer.BlockCopy(rgb, 0, payload, 0, copyLen);

                    _hid.WriteReport(BuildPacket(CmdWriteRgb, 0, 0, payload), 250);
                }
                catch
                {
                    _hid.Close();
                    _syncEntered = false;
                    StatusText = "MagDock 连接中断，等待重连";
                }
            }
        }

        static byte[] BuildPacket(byte cmd, byte frameSeq, byte totalFrame, byte[] parameters)
        {
            int len = parameters != null ? parameters.Length : 0;
            byte[] buf = new byte[ReportLen];
            buf[0] = 0x00;        // HID Report ID (cO = 0)
            buf[1] = MagicHeader; // 0xAA (j0e = 170)
            buf[2] = cmd;
            buf[3] = 0x00;        // ctn = 0
            buf[4] = frameSeq;
            buf[5] = totalFrame;
            buf[6] = (byte)len;
            if (len > 0)
                Buffer.BlockCopy(parameters, 0, buf, 7, Math.Min(len, ReportLen - 7));
            return buf;
        }
    }
}
