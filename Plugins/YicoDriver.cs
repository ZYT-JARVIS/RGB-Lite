using System;
using System.Collections.Generic;
using System.Diagnostics;
using RgbLite;

namespace RgbLite.Plugins
{
    public sealed class YicoDriver : IRgbDevice
    {
        const ushort YicoVid = 0x1368;
        static readonly ushort[] YicoPids = new ushort[] { 0x6077, 0x6078, 0x6079 };
        const int ChannelCount = 8;
        const int ReportLength = 65;

        readonly object _lock = new object();
        readonly HidDeviceTransport _hid = new HidDeviceTransport();
        long _lastRetryTicks;

        public string DeviceKey { get { return "yico:1368:6079"; } }
        public string DisplayName { get { return "YICO 08 ELITE"; } }
        public string Kind { get { return "yico"; } }
        public bool IsConnected { get; private set; }
        public string StatusText { get; private set; }
        public string FirmwareVersion { get; private set; }

        public YicoDriver()
        {
            StatusText = "YICO 未连接";
        }

        public void Initialize(string baseDir) { }

        public bool EnsureConnected()
        {
            lock (_lock)
            {
                if (_hid.IsOpen) return true;

                long now = Stopwatch.GetTimestamp();
                if (_lastRetryTicks != 0 && (now - _lastRetryTicks) * 1000.0 / Stopwatch.Frequency < 2000)
                    return false;
                _lastRetryTicks = now;

                var found = HidDeviceTransport.FindDevices(YicoVid, YicoPids);
                if (found.Count == 0)
                {
                    IsConnected = false;
                    StatusText = "未检测到 YICO";
                    return false;
                }

                if (!_hid.Open(found[0].Path, found[0].VendorId, found[0].ProductId))
                {
                    IsConnected = false;
                    StatusText = "YICO 被占用 (请退出 SignalRGB)";
                    return false;
                }

                IsConnected = true;
                TryReadFirmwareVersion();
                StatusText = "YICO 已连接";
                return true;
            }
        }

        public void SendFrame(ChassisLayout layout, Dictionary<string, byte[]> componentRgbById)
        {
            if (layout == null || componentRgbById == null) return;

            int[] channelCounts = new int[ChannelCount];
            var ordered = new List<LedComponent>();
            for (int ch = 1; ch <= ChannelCount; ch++)
            {
                foreach (var c in layout.Components)
                {
                    if (c.Kind == "yico" && c.Channel == ch)
                    {
                        ordered.Add(c);
                        channelCounts[ch - 1] += c.LedCount;
                    }
                }
            }

            int totalLeds = 0;
            for (int i = 0; i < ChannelCount; i++) totalLeds += channelCounts[i];
            if (totalLeds <= 0) return;

            byte[] rgbData = new byte[totalLeds * 3];
            int offset = 0;
            foreach (var c in ordered)
            {
                int expected = c.LedCount * 3;
                byte[] src;
                if (componentRgbById.TryGetValue(c.Id, out src) && src != null)
                {
                    int copyLen = Math.Min(expected, src.Length);
                    Buffer.BlockCopy(src, 0, rgbData, offset, copyLen);
                }
                offset += expected;
            }

            if (SendFrame(channelCounts, rgbData, false))
                StatusText = "YICO " + totalLeds + "灯";
        }

        public bool SendFrame(int[] channelCounts, byte[] rgbData, bool compress = false)
        {
            lock (_lock)
            {
                if (!EnsureConnected()) return false;
                try
                {
                    SendFrameInternal(channelCounts, rgbData, compress);
                    IsConnected = true;
                    return true;
                }
                catch
                {
                    CloseInternal();
                    StatusText = "YICO 连接断开";
                    return false;
                }
            }
        }

        public void TurnOff(ChassisLayout layout)
        {
            if (layout == null) return;
            TurnOff(layout.GetYicoChannelCounts());
        }

        public void TurnOff(int[] channelCounts)
        {
            int total = 0;
            for (int i = 0; i < channelCounts.Length; i++) total += channelCounts[i];
            if (total <= 0) return;
            SendFrame(channelCounts, new byte[total * 3], false);
        }

        public void OnSuspend() { Close(); }
        public void OnResume() { Close(); _lastRetryTicks = 0; EnsureConnected(); }

        public void Close()
        {
            lock (_lock) { CloseInternal(); }
        }

        void CloseInternal()
        {
            _hid.Close();
            IsConnected = false;
        }

        public void Dispose()
        {
            Close();
            _hid.Dispose();
        }

        void TryReadFirmwareVersion()
        {
            try
            {
                byte[] req = new byte[ReportLength];
                req[0] = 0x00;
                req[1] = 0x02;
                _hid.WriteReport(req, 500);

                byte[] resp = new byte[ReportLength];
                int read = _hid.ReadReport(resp, 300);
                if (read >= 6)
                    FirmwareVersion = string.Format("{0}.{1}.{2}.{3}", resp[2], resp[3], resp[4], resp[5]);
            }
            catch { }
        }

        void SendFrameInternal(int[] channelCounts, byte[] rgbData, bool compress)
        {
            byte[] payload;
            if (compress)
            {
                int ledCount = rgbData.Length / 3;
                int pairs = (ledCount + 1) / 2;
                payload = new byte[pairs * 3];
                for (int run = 0; run < pairs; run++)
                {
                    int idx = run * 6;
                    byte r0 = idx < rgbData.Length ? rgbData[idx] : (byte)0;
                    byte g0 = idx + 1 < rgbData.Length ? rgbData[idx + 1] : (byte)0;
                    byte b0 = idx + 2 < rgbData.Length ? rgbData[idx + 2] : (byte)0;
                    byte r1 = idx + 3 < rgbData.Length ? rgbData[idx + 3] : (byte)0;
                    byte g1 = idx + 4 < rgbData.Length ? rgbData[idx + 4] : (byte)0;
                    byte b1 = idx + 5 < rgbData.Length ? rgbData[idx + 5] : (byte)0;

                    payload[run * 3]     = (byte)((r0 >> 4) | ((g0 >> 4) << 4));
                    payload[run * 3 + 1] = (byte)((b0 >> 4) | ((r1 >> 4) << 4));
                    payload[run * 3 + 2] = (byte)((g1 >> 4) | ((b1 >> 4) << 4));
                }
            }
            else
            {
                payload = rgbData;
            }

            byte[] header = new byte[ReportLength];
            header[0] = 0x00;
            header[1] = 0x60;
            header[2] = compress ? (byte)0xAA : (byte)0xBB;
            for (int ch = 0; ch < ChannelCount; ch++)
            {
                int cnt = ch < channelCounts.Length ? channelCounts[ch] : 0;
                header[3 + ch * 2]     = (byte)((cnt >> 8) & 0xFF);
                header[3 + ch * 2 + 1] = (byte)(cnt & 0xFF);
            }
            _hid.WriteReport(header, 500);

            int numPackets = (payload.Length + 62) / 63;
            if (numPackets == 0) numPackets = 1;

            byte[] pkt = new byte[ReportLength];
            for (int i = 0; i < numPackets; i++)
            {
                Array.Clear(pkt, 0, pkt.Length);
                int seq = 100 + i;
                if (i == numPackets - 1) seq += 100;

                pkt[0] = 0x00;
                pkt[1] = (byte)seq;

                int offset = i * 63;
                int copyLen = Math.Min(63, Math.Max(0, payload.Length - offset));
                if (copyLen > 0)
                    Buffer.BlockCopy(payload, offset, pkt, 2, copyLen);

                _hid.WriteReport(pkt, 500);
            }
        }
    }
}
