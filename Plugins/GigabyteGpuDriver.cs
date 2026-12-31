using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using RgbLite;

namespace RgbLite.Plugins
{
    /// <summary>
    /// External RGB driver plugin for GIGABYTE GeForce RTX 5060 Ti GAMING OC 16G
    /// (PCI VEN_10DE & DEV_2D04 & SUBSYS_41911458, Holtek LedEx MCU FW v1.0).
    ///
    /// Protocol summary (via system nvapi64.dll, zero external DLLs):
    ///   - GPU internal I2C portId=1, 7-bit addr=0x75 (8-bit 0xEA), NV_I2C_INFO_V3 (64B, version=0x00030040)
    ///   - Strict hardware lock (StrictVerifiedModelOnly=true): only runs after verifying PCI DevId/SubSys
    ///     (2D0410DE / 41911458), read-only FW [0x10, 0x01] (Holtek / Nuvoton / Sonix, major > 0), and
    ///     read-only SSID [0x11, 0x01] == PCI SubSys.
    ///   - Real-time Sync (RAM-only): [0x16, 0x01, 0x00, 0x06, 0x00, R, G, B] (64B fixed or 8B variable, ~20 FPS)
    ///   - Onboard preview (RAM-only): LedSet [0x12, 0x01, effectId, speed, bright, R, G, B, 0, 0] (33 kHz)
    ///   - Onboard Flash save (ONLY when user explicitly clicks Flash save with confirmation):
    ///     LedSet [0x12, 0x01, ...] + 50ms + LedSave [0x13, 0x01] + 200ms (33 kHz)
    ///   - Exit restore (RAM-only): LedAPPClose [0x18, 0x01] + fallback LedSet (NEVER calls 0x13 0x01)
    /// </summary>
    public sealed class GigabyteGpuDriver : IRgbDevice, IFixedGeometryDevice, IOnboardLightingDevice, IExitSolidColorDevice
    {
        const uint NvIdInitialize       = 0x0150E828u;
        const uint NvIdUnload           = 0xD22BDD7Eu;
        const uint NvIdEnumPhysicalGpus = 0xE5AC921Fu;
        const uint NvIdGpuGetFullName   = 0xCEEE8E9Fu;
        const uint NvIdGpuGetPciIds     = 0x2DDFB66Eu;
        const uint NvIdI2CReadEx        = 0x4D7B0709u;
        const uint NvIdI2CWriteEx       = 0x283AC65Au;

        // Safety lock: when true, ONLY binds to the exact verified RTX 5060 Ti GAMING OC 16G model (2D0410DE / 41911458).
        // Changing to a different GPU model/brand will safely skip all I2C traffic instead of writing unknown registers.
        const bool   StrictVerifiedModelOnly = true;
        const uint   VerifiedDevId           = 0x2D0410DEu; // NVIDIA GeForce RTX 5060 Ti (VEN_10DE & DEV_2D04)
        const ushort GigabyteSubVendor       = 0x1458;      // GIGABYTE
        const ushort VerifiedSubSys          = 0x4191;      // GV-N506TGAMING OC-16GD
        const int    LedExProbeGapMs         = 200;         // Official ucVga.Api.GvLedApiEx.LedExProbeGapMs

        const byte   LedExI2cPort       = 1;
        const byte   LedExI2cAddr8      = 0xEA; // 0x75 << 1
        const uint   I2cSpeedDefault    = 0;    // NVAPI_I2C_SPEED_DEFAULT
        const uint   I2cSpeed33Khz      = 3;    // NVAPI_I2C_SPEED_33KHZ (official fixed-64 control speed)

        const int LedCount   = 1;
        const int GridWidth  = 10;
        const int GridHeight = 3;

        static readonly OnboardModeOption[] OnboardModes = new OnboardModeOption[]
        {
            new OnboardModeOption { ModeId = 5, Name = "色彩循环（出厂默认）", SupportsColor = false, SupportsSpeed = true,  SupportsDirection = false },
            new OnboardModeOption { ModeId = 1, Name = "纯色常亮",             SupportsColor = true,  SupportsSpeed = false, SupportsDirection = false },
            new OnboardModeOption { ModeId = 2, Name = "呼吸",                 SupportsColor = true,  SupportsSpeed = true,  SupportsDirection = false },
            new OnboardModeOption { ModeId = 3, Name = "单闪",                 SupportsColor = true,  SupportsSpeed = true,  SupportsDirection = false },
            new OnboardModeOption { ModeId = 4, Name = "双闪",                 SupportsColor = true,  SupportsSpeed = true,  SupportsDirection = false },
            new OnboardModeOption { ModeId = 0, Name = "关闭灯光",             SupportsColor = false, SupportsSpeed = false, SupportsDirection = false }
        };

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr NvAPI_QueryInterface(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int D_Init();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int D_Unload();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int D_EnumGpus([Out] IntPtr[] handles, out uint count);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int D_GetFullName(IntPtr hGpu, [Out] byte[] nameBuf);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int D_GetPciIds(IntPtr hGpu, out uint devId, out uint subSysId, out uint revId, out uint extDevId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int D_I2CEx(IntPtr hGpu, ref NV_I2C_INFO_V3 info, ref ulong unknown);

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        struct NV_I2C_INFO_V3
        {
            public uint version;
            public uint displayMask;
            public byte bIsDDCPort;
            public byte i2cDevAddress;
            public IntPtr pbI2cRegAddress;
            public uint regAddrSize;
            public IntPtr pbData;
            public uint cbSize;
            public uint i2cSpeed;
            public uint i2cSpeedKhz;
            public byte portId;
            public uint bIsPortIdSet;
        }

        readonly object _lock = new object();
        readonly byte[] _bufReg  = new byte[256];
        readonly byte[] _bufData = new byte[256];
        readonly byte[] _bufRecv = new byte[4];

        D_Init        _nvInit;
        D_Unload      _nvUnload;
        D_EnumGpus    _nvEnum;
        D_GetFullName _nvGetName;
        D_GetPciIds   _nvGetPci;
        D_I2CEx       _nvReadEx;
        D_I2CEx       _nvWriteEx;

        bool   _nvInitialized;
        bool   _connected;
        bool   _suspended;
        bool   _onboardPreviewActive;
        IntPtr _hGpu;
        uint   _i2cStructVersion;
        bool   _fixedFrame64;
        uint   _ctrlSpeedKhz;
        bool   _supportsAppClose;
        string _gpuShortName;
        string _fwSummary;

        // Remembered onboard effect for RAM-only restore on exit (defaults to factory ColorCycle)
        bool _skipRestoreOnDispose;
        byte _exitEffectId = 5;
        byte _exitSpeed    = 5;
        byte _exitBright   = 100;
        byte _exitR        = 0xFF;
        byte _exitG        = 0x66;
        byte _exitB        = 0x00;

        long _lastReconnectTicks;
        long _lastSendTicks;
        bool _hasSentColor;
        bool _hasLastColor;
        byte _lastR;
        byte _lastG;
        byte _lastB;
        int  _consecutiveErrors;

        public string DeviceKey   { get { return "gigabyte_gpu"; } }
        public string DisplayName { get { return string.IsNullOrEmpty(_gpuShortName) ? "技嘉显卡 RGB" : _gpuShortName; } }
        public string Kind        { get { return "gigabyte_gpu"; } }
        public bool IsConnected   { get { lock (_lock) { return _connected && !_suspended; } } }
        public string StatusText  { get; private set; }

        // IOnboardLightingDevice
        public string OnboardTitle { get { return "显卡板载与开机默认灯效"; } }
        public string OnboardNote  { get { return "临时预览仅写入显卡 MCU 内存，不损耗 Flash；仅在点击「写入开机默认 (Flash)」并确认后，才会发送官方 LedSave (0x13 0x01) 固化到板载 Flash。"; } }
        public bool IsOnboardPreviewActive { get { lock (_lock) { return _onboardPreviewActive; } } }
        public OnboardTargetOption[] OnboardTargets
        {
            get
            {
                return new OnboardTargetOption[]
                {
                    new OnboardTargetOption { TargetId = "gpu0", Name = DisplayName + "（单区灯效）" }
                };
            }
        }
        public OnboardModeOption[] SupportedOnboardModes { get { return OnboardModes; } }

        public GigabyteGpuDriver()
        {
            _gpuShortName = "技嘉显卡 RGB";
            _fwSummary = "";
            StatusText = "技嘉显卡未检测";
            _i2cStructVersion = (uint)Marshal.SizeOf(typeof(NV_I2C_INFO_V3)) | 0x00030000u;
        }

        public void Initialize(string baseDir)
        {
            EnsureConnected();
        }

        public bool EnsureConnected()
        {
            lock (_lock)
            {
                if (_suspended) return false;
                if (_connected && _hGpu != IntPtr.Zero) return true;

                long now = Stopwatch.GetTimestamp();
                if (_lastReconnectTicks != 0 && (now - _lastReconnectTicks) * 1000.0 / Stopwatch.Frequency < 3000.0)
                    return false;
                _lastReconnectTicks = now;

                if (!EnsureNvApiLoadedLocked())
                {
                    StatusText = "未检测到 NVAPI";
                    return false;
                }

                try
                {
                    IntPtr[] gpus = new IntPtr[64];
                    uint count = 0;
                    if (_nvEnum(gpus, out count) != 0 || count == 0)
                    {
                        StatusText = "未检测到 NVIDIA 显卡";
                        return false;
                    }

                    string lastRejectReason = StrictVerifiedModelOnly ? "未匹配已验证型号 (4191:1458)" : "未发现技嘉 LedEx 显卡";

                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr candidate = gpus[i];
                        if (candidate == IntPtr.Zero) continue;

                        uint devId, subSysId, revId, extDevId;
                        if (_nvGetPci == null || _nvGetPci(candidate, out devId, out subSysId, out revId, out extDevId) != 0)
                            continue;

                        ushort subVendor = (ushort)(subSysId & 0xFFFFu);
                        ushort subSys    = (ushort)((subSysId >> 16) & 0xFFFFu);

                        // Layer 1: PCI Vendor / Model verification (before sending ANY I2C traffic)
                        if (subVendor != GigabyteSubVendor)
                            continue;
                        if (StrictVerifiedModelOnly && (devId != VerifiedDevId || subSys != VerifiedSubSys))
                            continue;

                        // Layer 2: Read-only firmware probe [0x10, 0x01] (64B fixed first)
                        byte vendor, major, minor;
                        if (!TryReadFwLocked(candidate, 64, out vendor, out major, out minor))
                        {
                            lastRejectReason = "固件探测失败 (0x10 0x01)";
                            continue;
                        }

                        // Layer 3: Strict read-only SSID verification [0x11, 0x01] BEFORE the 2B probe
                        // (while MCU 64B I2C RX state is completely clean)
                        Thread.Sleep(50);
                        byte[] ssidResp = new byte[4];
                        int stSsid = ReadI2cLocked(candidate, I2cSpeedDefault, 64, new byte[] { 0x11, 0x01 }, ssidResp);
                        if (stSsid != 0)
                            stSsid = ReadI2cLocked(candidate, I2cSpeed33Khz, 64, new byte[] { 0x11, 0x01 }, ssidResp);
                        if (stSsid != 0)
                        {
                            lastRejectReason = "SSID 读取失败 (0x11 0x01)";
                            continue;
                        }

                        ushort mcuSsid = (ushort)((ssidResp[2] << 8) | ssidResp[3]);
                        if (mcuSsid != subSys)
                        {
                            lastRejectReason = string.Format("SSID 不匹配 (MCU=0x{0:X4}, PCI=0x{1:X4})", mcuSsid, subSys);
                            continue;
                        }

                        // Layer 4: Official variable vs fixed-64 frame size probe (with full 200ms recovery gap on fixed64!)
                        Thread.Sleep(50);
                        byte v2, maj2, min2;
                        bool varOk = TryReadFwLocked(candidate, 2, out v2, out maj2, out min2);
                        bool fixed64 = !varOk;
                        uint ctrlSpd = fixed64 ? I2cSpeed33Khz : I2cSpeedDefault;
                        if (fixed64) Thread.Sleep(LedExProbeGapMs);

                        // Layer 5: Read-only check whether MCU supports LedAPPClose [0x17, 0x01]
                        byte[] closeResp = new byte[4];
                        int stClose = ReadI2cLocked(candidate, ctrlSpd, fixed64 ? 64 : 2, new byte[] { 0x17, 0x01 }, closeResp);
                        bool supportsClose = (stClose == 0 && closeResp[2] == 1);
                        Thread.Sleep(50);

                        string shortName = "技嘉显卡 RGB";
                        if (_nvGetName != null)
                        {
                            byte[] nameBuf = new byte[64];
                            if (_nvGetName(candidate, nameBuf) == 0)
                            {
                                int z = Array.IndexOf<byte>(nameBuf, 0);
                                string rawName = Encoding.ASCII.GetString(nameBuf, 0, z < 0 ? nameBuf.Length : z).Trim();
                                if (rawName.StartsWith("NVIDIA GeForce ", StringComparison.OrdinalIgnoreCase))
                                    rawName = rawName.Substring("NVIDIA GeForce ".Length).Trim();
                                if (!string.IsNullOrEmpty(rawName))
                                    shortName = "技嘉 " + rawName;
                            }
                        }

                        _hGpu = candidate;
                        _fixedFrame64 = fixed64;
                        _ctrlSpeedKhz = ctrlSpd;
                        _supportsAppClose = supportsClose;
                        _gpuShortName = shortName;
                        _fwSummary = string.Format("{0} v{1}.{2}", VendorName(vendor), major, minor);
                        _connected = true;
                        _consecutiveErrors = 0;
                        _hasLastColor = false;
                        StatusText = string.Format("{0} ({1}, {2})", shortName, _fwSummary, fixed64 ? "64B" : "Var");
                        return true;
                    }

                    StatusText = lastRejectReason;
                    return false;
                }
                catch
                {
                    StatusText = "技嘉显卡初始化异常";
                    return false;
                }
            }
        }

        public LedComponent CreateDefaultComponent()
        {
            var comp = new LedComponent
            {
                Id = "gigabyte_gpu_main",
                Name = DisplayName,
                Kind = Kind,
                Channel = 0,
                ModelFile = "",
                X = 165,
                Y = 103,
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
            var coords = new List<int[]>(1);
            coords.Add(new int[] { 5, 1 });
            existing.LocalCoords = coords;
        }

        public void SendFrame(ChassisLayout layout, Dictionary<string, byte[]> componentRgbById)
        {
            if (layout == null || componentRgbById == null) return;
            if (IsOnboardPreviewActive) return;

            // Official GvLedApiEx.Sync throttle: 50ms (~20 FPS)
            long now = Stopwatch.GetTimestamp();
            if (_lastSendTicks != 0 && (now - _lastSendTicks) * 1000.0 / Stopwatch.Frequency < 48.0)
                return;

            byte r = 0, g = 0, b = 0;
            bool found = false;
            foreach (var c in layout.Components)
            {
                if (!string.Equals(c.Kind, Kind, StringComparison.OrdinalIgnoreCase)) continue;
                found = true;
                if (!c.Enabled)
                {
                    r = 0; g = 0; b = 0;
                    break;
                }
                byte[] buf;
                if (componentRgbById.TryGetValue(c.Id, out buf) && buf != null && buf.Length >= 3)
                {
                    r = buf[0];
                    g = buf[1];
                    b = buf[2];
                }
                break;
            }
            if (!found) return;

            SendSyncColor(r, g, b, false);
        }

        public void TurnOff(ChassisLayout layout)
        {
            lock (_lock) { _onboardPreviewActive = false; }
            _lastSendTicks = 0;
            SendSyncColor(0, 0, 0, true);
        }

        public void OnSuspend()
        {
            lock (_lock)
            {
                _suspended = true;
                _onboardPreviewActive = false;
                _hasLastColor = false;
                if (_connected)
                    StatusText = _gpuShortName + " (已休眠)";
            }
        }

        public void OnResume()
        {
            lock (_lock)
            {
                _suspended = false;
                _onboardPreviewActive = false;
                _hasLastColor = false;
                _lastSendTicks = 0;
                _lastReconnectTicks = 0;
            }
            EnsureConnected();
        }

        public bool ApplyOnboardEffect(string targetId, int modeId, byte r, byte g, byte b, byte speed, byte direction, bool saveToFlash, out string statusMessage)
        {
            if (!EnsureConnected())
            {
                statusMessage = "技嘉显卡未就绪（" + StatusText + "）";
                return false;
            }

            if (modeId < 0 || modeId > 12)
            {
                statusMessage = "无效的显卡板载模式编号：" + modeId;
                return false;
            }

            // Map UI speed index (0=极快, 1=较快, 2=标准, 3=较慢, 4=极慢) to Gigabyte LedSet speed (1..10)
            byte[] speedMap = new byte[] { 10, 7, 5, 3, 1 };
            byte hwSpeed = speed < speedMap.Length ? speedMap[speed] : (byte)5;
            byte hwBright = (modeId == 0) ? (byte)0 : (byte)100;
            byte hr = (modeId == 0) ? (byte)0 : r;
            byte hg = (modeId == 0) ? (byte)0 : g;
            byte hb = (modeId == 0) ? (byte)0 : b;

            lock (_lock)
            {
                if (!_connected || _hGpu == IntPtr.Zero)
                {
                    statusMessage = "技嘉显卡未连接。";
                    return false;
                }

                // Step 1: RAM-only LedSet [0x12, 0x01, effectId, speed, bright, R, G, B, angle=0, 0]
                byte[] ledSetFrame = new byte[] { 0x12, 0x01, (byte)modeId, hwSpeed, hwBright, hr, hg, hb, 0x00, 0x00 };
                int setLen = _fixedFrame64 ? 64 : ledSetFrame.Length;
                int stSet = WriteI2cLocked(_hGpu, _ctrlSpeedKhz, setLen, ledSetFrame);
                if (stSet != 0)
                {
                    statusMessage = "发送显卡板载灯效 (LedSet 0x12) 失败，错误码=" + stSet;
                    return false;
                }
                Thread.Sleep(50);

                if (saveToFlash)
                {
                    // Step 2: Explicitly requested Flash write via official LedSave [0x13, 0x01]
                    int saveLen = _fixedFrame64 ? 64 : 2;
                    int stSave = WriteI2cLocked(_hGpu, _ctrlSpeedKhz, saveLen, new byte[] { 0x13, 0x01 });
                    if (stSave != 0)
                    {
                        statusMessage = "写入显卡板载 Flash (LedSave 0x13) 失败，错误码=" + stSave;
                        return false;
                    }
                    Thread.Sleep(200);

                    _exitEffectId = (byte)modeId;
                    _exitSpeed    = hwSpeed;
                    _exitBright   = hwBright;
                    _exitR        = hr;
                    _exitG        = hg;
                    _exitB        = hb;

                    _onboardPreviewActive = false;
                    _hasLastColor = false;
                    _lastSendTicks = 0;
                    statusMessage = "已写入显卡板载 Flash（开机默认生效），并切回软件同步。";
                    return true;
                }
                else
                {
                    _onboardPreviewActive = true;
                    _hasLastColor = false;
                    statusMessage = "已应用临时硬件预览（仅内存生效，未写入 Flash）。";
                    return true;
                }
            }
        }

        public bool RestoreDirectMode(out string statusMessage)
        {
            lock (_lock)
            {
                _onboardPreviewActive = false;
                _hasLastColor = false;
                _lastSendTicks = 0;
            }
            statusMessage = "已退出硬件预览，恢复 RgbLite 实时同步。";
            return true;
        }

        public bool ApplyExitSolidColor(byte r, byte g, byte b)
        {
            if (!EnsureConnected()) return false;
            lock (_lock)
            {
                if (!_connected || _hGpu == IntPtr.Zero) return false;
                // RAM-only LedSet: Static solid color (mode 1) or Off (mode 0 for #000000), NEVER writes Flash
                byte modeId = (r == 0 && g == 0 && b == 0) ? (byte)0 : (byte)1;
                byte bright = (modeId == 0) ? (byte)0 : (byte)100;
                byte[] frame = new byte[] { 0x12, 0x01, modeId, 5, bright, r, g, b, 0x00, 0x00 };
                int len = _fixedFrame64 ? 64 : frame.Length;
                int st = WriteI2cLocked(_hGpu, _ctrlSpeedKhz, len, frame);
                if (st == 0)
                {
                    _skipRestoreOnDispose = true;
                    _onboardPreviewActive = false;
                    return true;
                }
                return false;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                try
                {
                    if (!_skipRestoreOnDispose && _connected && _hGpu != IntPtr.Zero && (_hasSentColor || _onboardPreviewActive) && !_suspended)
                    {
                        RestoreOnboardLightingLocked();
                    }
                }
                catch { }

                _connected = false;
                _onboardPreviewActive = false;
                _hGpu = IntPtr.Zero;
                _hasSentColor = false;
                _hasLastColor = false;

                if (_nvInitialized && _nvUnload != null)
                {
                    try { _nvUnload(); } catch { }
                    _nvInitialized = false;
                }
                StatusText = "技嘉显卡已断开";
            }
        }

        void SendSyncColor(byte r, byte g, byte b, bool force)
        {
            if (!EnsureConnected()) return;

            lock (_lock)
            {
                if (!_connected || _suspended || _onboardPreviewActive || _hGpu == IntPtr.Zero) return;
                if (!force && _hasLastColor && r == _lastR && g == _lastG && b == _lastB)
                    return;

                // Official GvLedApiEx.Sync: [0x16, 0x01, 0x00, 0x06, 0x00, R, G, B] (RAM-only, NEVER writes Flash)
                byte[] frame = new byte[] { 0x16, 0x01, 0x00, 0x06, 0x00, r, g, b };
                int frameLen = _fixedFrame64 ? 64 : frame.Length;

                int ret = WriteI2cLocked(_hGpu, I2cSpeedDefault, frameLen, frame);
                if (ret != 0 && _fixedFrame64)
                    ret = WriteI2cLocked(_hGpu, I2cSpeed33Khz, frameLen, frame);

                _lastSendTicks = Stopwatch.GetTimestamp();

                if (ret == 0)
                {
                    _hasSentColor = true;
                    _hasLastColor = true;
                    _lastR = r;
                    _lastG = g;
                    _lastB = b;
                    _consecutiveErrors = 0;
                }
                else
                {
                    _consecutiveErrors++;
                    if (_consecutiveErrors >= 5)
                    {
                        _connected = false;
                        _hGpu = IntPtr.Zero;
                        _hasLastColor = false;
                        StatusText = "技嘉显卡 I2C 通信中断，等待重连";
                    }
                }
            }
        }

        void RestoreOnboardLightingLocked()
        {
            int ctrlLen = _fixedFrame64 ? 64 : 2;
            // 1. Official LedAPPClose [0x18, 0x01] (RAM-only)
            WriteI2cLocked(_hGpu, _ctrlSpeedKhz, ctrlLen, new byte[] { 0x18, 0x01 });

            // 2. For Holtek v1.0 firmware where IsSupportLedAPPClose is false, restore onboard effect via RAM-only LedSet (NO 0x13 0x01 Flash write!)
            if (!_supportsAppClose)
            {
                Thread.Sleep(50);
                byte[] ledSetRestore = new byte[] { 0x12, 0x01, _exitEffectId, _exitSpeed, _exitBright, _exitR, _exitG, _exitB, 0x00, 0x00 };
                int len = _fixedFrame64 ? 64 : ledSetRestore.Length;
                WriteI2cLocked(_hGpu, _ctrlSpeedKhz, len, ledSetRestore);
            }
        }

        bool EnsureNvApiLoadedLocked()
        {
            if (_nvInitialized) return true;
            try
            {
                _nvInit    = GetNvApi<D_Init>(NvIdInitialize);
                _nvUnload  = GetNvApi<D_Unload>(NvIdUnload);
                _nvEnum    = GetNvApi<D_EnumGpus>(NvIdEnumPhysicalGpus);
                _nvGetName = GetNvApi<D_GetFullName>(NvIdGpuGetFullName);
                _nvGetPci  = GetNvApi<D_GetPciIds>(NvIdGpuGetPciIds);
                _nvReadEx  = GetNvApi<D_I2CEx>(NvIdI2CReadEx);
                _nvWriteEx = GetNvApi<D_I2CEx>(NvIdI2CWriteEx);

                if (_nvInit == null || _nvEnum == null || _nvReadEx == null || _nvWriteEx == null)
                    return false;

                if (_nvInit() != 0)
                    return false;

                _nvInitialized = true;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static T GetNvApi<T>(uint id) where T : class
        {
            IntPtr ptr = NvAPI_QueryInterface(id);
            if (ptr == IntPtr.Zero) return null;
            return Marshal.GetDelegateForFunctionPointer(ptr, typeof(T)) as T;
        }

        bool TryReadFwLocked(IntPtr hGpu, int writeSize, out byte vendor, out byte major, out byte minor)
        {
            vendor = 0; major = 0; minor = 0;
            byte[] resp = new byte[4];
            int st = ReadI2cLocked(hGpu, I2cSpeedDefault, writeSize, new byte[] { 0x10, 0x01 }, resp);
            if (st != 0) return false;

            vendor = resp[1];
            major  = resp[2];
            minor  = resp[3];
            return (vendor == 1 || vendor == 2 || vendor == 3) && major > 0;
        }

        int WriteI2cLocked(IntPtr hGpu, uint speedKhz, int frameLen, byte[] payload)
        {
            Array.Clear(_bufReg, 0, _bufReg.Length);
            Array.Clear(_bufData, 0, _bufData.Length);
            int copyLen = Math.Min(payload.Length, frameLen);
            for (int i = 0; i < copyLen; i++)
            {
                _bufReg[i]  = payload[i];
                _bufData[i] = payload[i];
            }

            GCHandle hReg  = GCHandle.Alloc(_bufReg, GCHandleType.Pinned);
            GCHandle hData = GCHandle.Alloc(_bufData, GCHandleType.Pinned);
            try
            {
                NV_I2C_INFO_V3 info = new NV_I2C_INFO_V3();
                info.version         = _i2cStructVersion;
                info.displayMask     = 0;
                info.bIsDDCPort      = 0;
                info.i2cDevAddress   = LedExI2cAddr8;
                info.pbI2cRegAddress = hReg.AddrOfPinnedObject();
                info.regAddrSize     = 0;
                info.pbData          = hData.AddrOfPinnedObject();
                info.cbSize          = (uint)frameLen;
                info.i2cSpeed        = 0xFFFF;
                info.i2cSpeedKhz     = speedKhz;
                info.portId          = LedExI2cPort;
                info.bIsPortIdSet    = 1;

                ulong unk = 1;
                int ret = _nvWriteEx(hGpu, ref info, ref unk);
                if (ret != 0)
                {
                    unk = 1;
                    ret = _nvWriteEx(hGpu, ref info, ref unk);
                }
                return ret;
            }
            finally
            {
                hReg.Free();
                hData.Free();
            }
        }

        int ReadI2cLocked(IntPtr hGpu, uint speedKhz, int writeSize, byte[] payload, byte[] recv)
        {
            Array.Clear(_bufReg, 0, _bufReg.Length);
            Array.Clear(_bufData, 0, _bufData.Length);
            Array.Clear(_bufRecv, 0, _bufRecv.Length);
            int copyLen = Math.Min(payload.Length, writeSize);
            for (int i = 0; i < copyLen; i++)
            {
                _bufReg[i]  = payload[i];
                _bufData[i] = payload[i];
            }

            GCHandle hReg  = GCHandle.Alloc(_bufReg, GCHandleType.Pinned);
            GCHandle hData = GCHandle.Alloc(_bufData, GCHandleType.Pinned);
            GCHandle hRecv = GCHandle.Alloc(_bufRecv, GCHandleType.Pinned);
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    NV_I2C_INFO_V3 info = new NV_I2C_INFO_V3();
                    info.version         = _i2cStructVersion;
                    info.displayMask     = 0;
                    info.bIsDDCPort      = 0;
                    info.i2cDevAddress   = LedExI2cAddr8;
                    info.pbI2cRegAddress = hReg.AddrOfPinnedObject();
                    info.regAddrSize     = 0;
                    info.pbData          = hData.AddrOfPinnedObject();
                    info.cbSize          = (uint)writeSize;
                    info.i2cSpeed        = 0xFFFF;
                    info.i2cSpeedKhz     = speedKhz;
                    info.portId          = LedExI2cPort;
                    info.bIsPortIdSet    = 1;

                    ulong unk = 1;
                    int wRet = _nvWriteEx(hGpu, ref info, ref unk);
                    if (wRet != 0) continue;

                    // Immediate ReadEx reusing same NV_I2C_INFO_V3 and unk (matches GVDisplay.dll)
                    info.cbSize = (uint)Math.Min(recv.Length, _bufRecv.Length);
                    info.pbData = hRecv.AddrOfPinnedObject();
                    int rRet = _nvReadEx(hGpu, ref info, ref unk);
                    if (rRet == 0)
                    {
                        Buffer.BlockCopy(_bufRecv, 0, recv, 0, Math.Min(recv.Length, _bufRecv.Length));
                        return 0;
                    }
                }
                return -1;
            }
            finally
            {
                hReg.Free();
                hData.Free();
                hRecv.Free();
            }
        }

        static string VendorName(byte v)
        {
            if (v == 1) return "Holtek";
            if (v == 2) return "Nuvoton";
            if (v == 3) return "Sonix";
            return "MCU-" + v;
        }
    }
}
