using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using RgbLite;

namespace RgbLite.Plugins
{
    public sealed class EneRamDriver : IRgbDevice, IOnboardLightingDevice
    {
        const ulong I2C_SMBUS_WRITE = 0;
        const ulong I2C_SMBUS_READ = 1;
        const ulong I2C_SMBUS_BYTE_DATA = 2;
        const ulong I2C_SMBUS_WORD_DATA = 3;
        const ulong I2C_SMBUS_BLOCK_DATA = 5;

        const ushort ENE_REG_DEVICE_NAME      = 0x1000;
        const ushort ENE_REG_CONFIG_TABLE     = 0x1C00;
        const ushort ENE_REG_COLORS_DIRECT_V1 = 0x8000;
        const ushort ENE_REG_COLORS_EFFECT_V1 = 0x8010;
        const ushort ENE_REG_DIRECT           = 0x8020; // 0=Hardware Effect, 1=Direct
        const ushort ENE_REG_MODE             = 0x8021; // 0=Off, 1=Static, 2=Breathing, 3=Flashing, 4=Cycle, 5=Rainbow
        const ushort ENE_REG_SPEED            = 0x8022; // 0=Fastest .. 4=Slowest (2=Normal)
        const ushort ENE_REG_DIRECTION        = 0x8023; // 0=Forward, 1=Reverse
        const ushort ENE_REG_APPLY            = 0x80A0; // 0x01=Apply(RAM), 0xAA=Save(Flash)
        const ushort ENE_REG_COLORS_DIRECT_V2 = 0x8100;
        const ushort ENE_REG_COLORS_EFFECT_V2 = 0x8160;
        const byte   ENE_APPLY_VAL            = 0x01;
        const byte   ENE_SAVE_VAL             = 0xAA;

        sealed class StickInfo
        {
            public byte Addr;
            public int LedCount;
            public ushort DirectReg;
            public ushort EffectReg;
            public bool PreviewActive;
            public long LastFlashSaveTicks;
        }

        static readonly OnboardModeOption[] Modes = new OnboardModeOption[]
        {
            new OnboardModeOption { ModeId = 1, Name = "常亮 (Static)",       SupportsColor = true,  SupportsSpeed = false, SupportsDirection = false },
            new OnboardModeOption { ModeId = 2, Name = "呼吸 (Breathing)",    SupportsColor = true,  SupportsSpeed = true,  SupportsDirection = false },
            new OnboardModeOption { ModeId = 3, Name = "闪烁 (Flashing)",     SupportsColor = true,  SupportsSpeed = true,  SupportsDirection = false },
            new OnboardModeOption { ModeId = 4, Name = "全彩循环 (Cycle)",    SupportsColor = false, SupportsSpeed = true,  SupportsDirection = false },
            new OnboardModeOption { ModeId = 5, Name = "出厂彩虹 (Rainbow)",  SupportsColor = false, SupportsSpeed = true,  SupportsDirection = true  },
            new OnboardModeOption { ModeId = 0, Name = "关闭 (Off)",          SupportsColor = false, SupportsSpeed = false, SupportsDirection = false }
        };

        readonly object _lock = new object();
        readonly List<StickInfo> _sticks = new List<StickInfo>();
        IntPtr _pawnHandle = IntPtr.Zero;
        Mutex _smbusMutex;
        long _lastSendTicks;

        public string DeviceKey { get { return "ene_ram"; } }
        public string DisplayName { get { return "ENE DDR5 内存"; } }
        public string Kind { get { return "ram"; } }
        public bool IsAvailable { get; private set; }
        public bool IsConnected { get { return IsAvailable; } }
        public string StatusText { get; private set; }
        public int TotalLeds { get; private set; }

        public string OnboardTitle { get { return "内存板载与开机默认灯效"; } }
        public string OnboardNote { get { return "支持单条内存独立配置或全部同步；仅在点击「写入开机默认 (Flash)」时才会写入对应内存条的板载 Flash，临时预览与日常灯效同步绝不消耗 Flash 寿命。"; } }
        public bool IsOnboardPreviewActive
        {
            get
            {
                lock (_lock)
                {
                    foreach (var s in _sticks) if (s.PreviewActive) return true;
                    return false;
                }
            }
        }
        public OnboardTargetOption[] OnboardTargets
        {
            get
            {
                lock (_lock)
                {
                    var list = new List<OnboardTargetOption>();
                    if (_sticks.Count > 1)
                    {
                        list.Add(new OnboardTargetOption
                        {
                            TargetId = "all",
                            Name = string.Format("全部内存条 ({0} 条)", _sticks.Count)
                        });
                    }
                    for (int i = 0; i < _sticks.Count; i++)
                    {
                        var s = _sticks[i];
                        list.Add(new OnboardTargetOption
                        {
                            TargetId = string.Format("0x{0:X2}", s.Addr),
                            Name = string.Format("内存 #{0} (SMBus 0x{1:X2} · {2} LED)", i + 1, s.Addr, s.LedCount)
                        });
                    }
                    return list.ToArray();
                }
            }
        }
        public OnboardModeOption[] SupportedOnboardModes { get { return Modes; } }

        public EneRamDriver()
        {
            StatusText = "内存未初始化";
        }

        public void Initialize(string baseDir)
        {
            string modulePath = Path.Combine(baseDir, "Modules", "SmbusI801.bin");
            TryInit(modulePath);
        }

        public bool EnsureConnected() { return IsAvailable; }
        public void OnSuspend() { }
        public void OnResume()
        {
            if (!IsAvailable || _pawnHandle == IntPtr.Zero || _smbusMutex == null || _sticks.Count == 0) return;
            // Re-assert Direct Mode (RAM-only register, never touches Flash) so software sync resumes cleanly after S3 wake
            string ignored;
            RestoreDirectMode(out ignored);
        }

        public void SendFrame(ChassisLayout layout, Dictionary<string, byte[]> componentRgbById)
        {
            if (!IsAvailable || layout == null || componentRgbById == null) return;

            long now = Stopwatch.GetTimestamp();
            double ms = (now - _lastSendTicks) * 1000.0 / Stopwatch.Frequency;
            if (_lastSendTicks != 0 && ms < 65.0) return; // ~15 FPS smooth SMBus throttle
            _lastSendTicks = now;

            var ramDict = new Dictionary<byte, byte[]>();
            foreach (var c in layout.Components)
            {
                if (c.Kind != "ram") continue;
                byte[] buf;
                if (componentRgbById.TryGetValue(c.Id, out buf) && buf != null)
                    ramDict[c.SmbusAddr] = buf;
            }
            if (ramDict.Count > 0) SendStickColors(ramDict);
        }

        public void TurnOff(ChassisLayout layout)
        {
            if (!IsAvailable || layout == null) return;
            if (IsOnboardPreviewActive)
            {
                string ignored;
                RestoreDirectMode(out ignored);
            }
            var ramDict = new Dictionary<byte, byte[]>();
            foreach (var c in layout.Components)
            {
                if (c.Kind == "ram") ramDict[c.SmbusAddr] = new byte[c.LedCount * 3];
            }
            if (ramDict.Count > 0)
            {
                _lastSendTicks = 0;
                SendStickColors(ramDict);
            }
        }

        List<StickInfo> ResolveTargetSticks(string targetId)
        {
            var matched = new List<StickInfo>();
            if (string.IsNullOrWhiteSpace(targetId) || string.Equals(targetId, "all", StringComparison.OrdinalIgnoreCase))
            {
                matched.AddRange(_sticks);
                return matched;
            }
            foreach (var stick in _sticks)
            {
                string hex = string.Format("0x{0:X2}", stick.Addr);
                if (string.Equals(hex, targetId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    matched.Add(stick);
                    break;
                }
            }
            return matched;
        }

        public bool ApplyOnboardEffect(string targetId, int modeId, byte r, byte g, byte b, byte speed, byte direction, bool saveToFlash, out string statusMessage)
        {
            if (!IsAvailable || _pawnHandle == IntPtr.Zero || _smbusMutex == null || _sticks.Count == 0)
            {
                statusMessage = "内存设备未就绪（" + StatusText + "）";
                return false;
            }

            if (modeId < 0 || modeId > 14)
            {
                statusMessage = "无效的硬件模式编号：" + modeId;
                return false;
            }

            if (speed > 4) speed = 2;
            if (direction > 1) direction = 0;

            lock (_lock)
            {
                var targets = ResolveTargetSticks(targetId);
                if (targets.Count == 0)
                {
                    statusMessage = "未找到目标内存条（" + (targetId ?? "") + "）。";
                    return false;
                }

                if (saveToFlash)
                {
                    long nowTicks = Stopwatch.GetTimestamp();
                    foreach (var stick in targets)
                    {
                        if (stick.LastFlashSaveTicks != 0)
                        {
                            double sinceMs = (nowTicks - stick.LastFlashSaveTicks) * 1000.0 / Stopwatch.Frequency;
                            if (sinceMs < 1500.0)
                            {
                                statusMessage = string.Format("内存 0x{0:X2} 刚刚写入过 Flash，请等待 2 秒后再操作。", stick.Addr);
                                return false;
                            }
                        }
                    }
                }

                bool acquired = false;
                try
                {
                    try { acquired = _smbusMutex.WaitOne(2000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                    {
                        statusMessage = "SMBus 互斥锁繁忙，请稍后重试。";
                        return false;
                    }

                    var addrLabels = new List<string>();
                    foreach (var stick in targets)
                    {
                        // Build R, B, G payload (ENE hardware uses R, B, G order)
                        byte[] rbg = new byte[stick.LedCount * 3];
                        for (int i = 0; i < stick.LedCount; i++)
                        {
                            rbg[i * 3]     = r;
                            rbg[i * 3 + 1] = b;
                            rbg[i * 3 + 2] = g;
                        }

                        // 1. Switch target stick to Hardware Effect Mode (Direct = 0)
                        WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_DIRECT, 0x00);
                        WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_APPLY, ENE_APPLY_VAL);

                        // 2. Write Mode / Speed / Direction
                        WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_MODE, (byte)modeId);
                        WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_SPEED, speed);
                        WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_DIRECTION, direction);
                        WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_APPLY, ENE_APPLY_VAL);

                        // 3. Write Hardware Effect Color buffer
                        WriteColorBuffer(_pawnHandle, stick.Addr, stick.EffectReg, rbg);
                        WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_APPLY, ENE_APPLY_VAL);

                        // 4. Optional onboard Flash commit (0x80A0 = 0xAA), then immediately restore Direct Mode
                        if (saveToFlash)
                        {
                            Thread.Sleep(20);
                            WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_APPLY, ENE_SAVE_VAL);
                            Thread.Sleep(50);

                            WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_DIRECT, 0x01);
                            WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_APPLY, ENE_APPLY_VAL);
                            stick.LastFlashSaveTicks = Stopwatch.GetTimestamp();
                            stick.PreviewActive = false;
                        }
                        else
                        {
                            stick.PreviewActive = true;
                        }

                        addrLabels.Add(string.Format("0x{0:X2}", stick.Addr));
                    }

                    string targetDesc = string.Join(" / ", addrLabels.ToArray());
                    if (saveToFlash)
                    {
                        _lastSendTicks = 0;
                        statusMessage = string.Format("已将开机默认灯效写入内存 [{0}] 板载 Flash，并已自动恢复软件实时同步。", targetDesc);
                    }
                    else
                    {
                        statusMessage = string.Format("正在临时预览内存 [{0}] 硬件灯效（未写入 Flash）；可继续单独预览另一条，关闭窗口或点「恢复软件同步」后全部切回。", targetDesc);
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    statusMessage = "写入内存硬件模式失败：" + ex.Message;
                    return false;
                }
                finally
                {
                    if (acquired) _smbusMutex.ReleaseMutex();
                }
            }
        }

        public bool RestoreDirectMode(out string statusMessage)
        {
            if (!IsAvailable || _pawnHandle == IntPtr.Zero || _smbusMutex == null || _sticks.Count == 0)
            {
                lock (_lock) { foreach (var s in _sticks) s.PreviewActive = false; }
                statusMessage = "已退出硬件预览。";
                return false;
            }

            lock (_lock)
            {
                bool acquired = false;
                try
                {
                    try { acquired = _smbusMutex.WaitOne(2000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                    {
                        statusMessage = "SMBus 互斥锁繁忙，未能切回直控模式。";
                        return false;
                    }

                    foreach (var stick in _sticks)
                    {
                        stick.PreviewActive = false;
                        WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_DIRECT, 0x01);
                        WriteEneRegister(_pawnHandle, stick.Addr, ENE_REG_APPLY, ENE_APPLY_VAL);
                    }
                    _lastSendTicks = 0;
                    statusMessage = "已将全部内存条恢复为 RgbLite 软件直控同步。";
                    return true;
                }
                catch (Exception ex)
                {
                    statusMessage = "切回直控模式失败：" + ex.Message;
                    return false;
                }
                finally
                {
                    if (acquired) _smbusMutex.ReleaseMutex();
                }
            }
        }

        void TryInit(string modulePath)
        {
            try
            {
                if (!File.Exists(modulePath))
                {
                    StatusText = "缺少 SmbusI801.bin";
                    return;
                }

                SetDllDirectory(@"C:\Program Files\PawnIO");
                uint ver;
                if (pawnio_version(out ver) < 0)
                {
                    StatusText = "未安装 PawnIO";
                    return;
                }

                int hr = pawnio_open(out _pawnHandle);
                if (hr < 0)
                {
                    _pawnHandle = IntPtr.Zero;
                    StatusText = hr == unchecked((int)0x80070005) ? "内存需管理员权限" : "PawnIO 打开失败";
                    return;
                }

                byte[] blob = File.ReadAllBytes(modulePath);
                if (pawnio_load(_pawnHandle, blob, (UIntPtr)blob.Length) < 0)
                {
                    pawnio_close(_pawnHandle);
                    _pawnHandle = IntPtr.Zero;
                    StatusText = "SMBus 模块加载失败";
                    return;
                }

                _smbusMutex = OpenOrCreateGlobalMutex(@"Global\Access_SMBUS.HTP.Method");

                byte[] addrs = new byte[] { 0x71, 0x73 };
                bool acquired = false;
                try
                {
                    try { acquired = _smbusMutex.WaitOne(2000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                    {
                        StatusText = "SMBus 互斥锁繁忙";
                        return;
                    }

                    foreach (byte addr in addrs)
                    {
                        try
                        {
                            string name = ReadEneDeviceName(_pawnHandle, addr);
                            if (!name.StartsWith("AU") && !name.StartsWith("DIMM") && !name.StartsWith("LED-"))
                                continue;

                            byte leds = ReadEneRegister(_pawnHandle, addr, (ushort)(ENE_REG_CONFIG_TABLE + 2));
                            if (leds == 0 || leds > 16) leds = 8;
                            bool isV2 = name.Contains("E6K5");

                            // Enter Direct Mode (RAM-only, NEVER touches Flash!)
                            WriteEneRegister(_pawnHandle, addr, ENE_REG_DIRECT, 0x01);
                            WriteEneRegister(_pawnHandle, addr, ENE_REG_APPLY, ENE_APPLY_VAL);

                            _sticks.Add(new StickInfo
                            {
                                Addr = addr,
                                LedCount = leds,
                                DirectReg = isV2 ? ENE_REG_COLORS_DIRECT_V2 : ENE_REG_COLORS_DIRECT_V1,
                                EffectReg = isV2 ? ENE_REG_COLORS_EFFECT_V2 : ENE_REG_COLORS_EFFECT_V1
                            });
                            TotalLeds += leds;
                        }
                        catch { }
                    }
                }
                finally
                {
                    if (acquired) _smbusMutex.ReleaseMutex();
                }

                if (_sticks.Count > 0)
                {
                    IsAvailable = true;
                    StatusText = string.Format("内存 {0} 条 ({1} 灯)", _sticks.Count, TotalLeds);
                }
                else
                {
                    StatusText = "未检测到 ENE 内存";
                }
            }
            catch
            {
                StatusText = "内存初始化异常";
            }
        }

        public void SendStickColors(Dictionary<byte, byte[]> rgbByStick)
        {
            if (!IsAvailable || _pawnHandle == IntPtr.Zero || _smbusMutex == null) return;
            lock (_lock)
            {
                bool acquired = false;
                try
                {
                    try { acquired = _smbusMutex.WaitOne(120); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) return;

                    foreach (var stick in _sticks)
                    {
                        if (stick.PreviewActive) continue;
                        byte[] src;
                        if (!rgbByStick.TryGetValue(stick.Addr, out src) || src == null) continue;

                        int n = stick.LedCount;
                        byte[] rbg = new byte[n * 3];
                        for (int i = 0; i < n; i++)
                        {
                            int si = i * 3;
                            byte r = si < src.Length ? src[si] : (byte)0;
                            byte g = si + 1 < src.Length ? src[si + 1] : (byte)0;
                            byte b = si + 2 < src.Length ? src[si + 2] : (byte)0;
                            rbg[si]     = r;
                            rbg[si + 1] = b;
                            rbg[si + 2] = g;
                        }

                        WriteColorBuffer(_pawnHandle, stick.Addr, stick.DirectReg, rbg);
                    }
                }
                catch { }
                finally
                {
                    if (acquired) _smbusMutex.ReleaseMutex();
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                IsAvailable = false;
                if (_pawnHandle != IntPtr.Zero)
                {
                    try { pawnio_close(_pawnHandle); } catch { }
                    _pawnHandle = IntPtr.Zero;
                }
                if (_smbusMutex != null)
                {
                    try { _smbusMutex.Dispose(); } catch { }
                    _smbusMutex = null;
                }
            }
        }

        static void WriteColorBuffer(IntPtr handle, byte addr, ushort baseReg, byte[] data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                int chunkLen = Math.Min(15, data.Length - offset);
                byte[] chunk = new byte[chunkLen];
                Buffer.BlockCopy(data, offset, chunk, 0, chunkLen);
                WriteEneBlock(handle, addr, (ushort)(baseReg + offset), chunk);
                offset += chunkLen;
            }
        }

        static Mutex OpenOrCreateGlobalMutex(string name)
        {
            try { return Mutex.OpenExisting(name); }
            catch
            {
                var sid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
                var rule = new MutexAccessRule(sid, MutexRights.FullControl, AccessControlType.Allow);
                var sec = new MutexSecurity();
                sec.AddAccessRule(rule);
                bool createdNew;
                return new Mutex(false, name, out createdNew, sec);
            }
        }

        static ushort Swap16(ushort v) { return (ushort)(((v & 0xFF) << 8) | ((v >> 8) & 0xFF)); }

        static void SmbusWriteWord(IntPtr h, byte addr, byte cmd, ushort val)
        {
            ulong[] input = new ulong[] { addr, I2C_SMBUS_WRITE, cmd, I2C_SMBUS_WORD_DATA, val };
            ulong[] output = new ulong[1];
            UIntPtr ret;
            int hr = pawnio_execute(h, "ioctl_smbus_xfer", input, (UIntPtr)input.Length, output, (UIntPtr)0, out ret);
            if (hr < 0) throw new Exception("SmbusWriteWord failed");
        }

        static void SmbusWriteByte(IntPtr h, byte addr, byte cmd, byte val)
        {
            ulong[] input = new ulong[] { addr, I2C_SMBUS_WRITE, cmd, I2C_SMBUS_BYTE_DATA, val };
            ulong[] output = new ulong[1];
            UIntPtr ret;
            int hr = pawnio_execute(h, "ioctl_smbus_xfer", input, (UIntPtr)input.Length, output, (UIntPtr)0, out ret);
            if (hr < 0) throw new Exception("SmbusWriteByte failed");
        }

        static byte SmbusReadByte(IntPtr h, byte addr, byte cmd)
        {
            ulong[] input = new ulong[] { addr, I2C_SMBUS_READ, cmd, I2C_SMBUS_BYTE_DATA };
            ulong[] output = new ulong[1];
            UIntPtr ret;
            int hr = pawnio_execute(h, "ioctl_smbus_xfer", input, (UIntPtr)input.Length, output, (UIntPtr)output.Length, out ret);
            if (hr < 0) throw new Exception("SmbusReadByte failed");
            return (byte)(output[0] & 0xFF);
        }

        static void SmbusWriteBlock(IntPtr h, byte addr, byte cmd, byte[] data)
        {
            ulong[] input = new ulong[9];
            input[0] = addr;
            input[1] = I2C_SMBUS_WRITE;
            input[2] = cmd;
            input[3] = I2C_SMBUS_BLOCK_DATA;
            byte[] packed = new byte[40];
            packed[0] = (byte)data.Length;
            Buffer.BlockCopy(data, 0, packed, 1, data.Length);
            Buffer.BlockCopy(packed, 0, input, 4 * 8, 40);
            ulong[] output = new ulong[1];
            UIntPtr ret;
            int hr = pawnio_execute(h, "ioctl_smbus_xfer", input, (UIntPtr)input.Length, output, (UIntPtr)0, out ret);
            if (hr < 0) throw new Exception("SmbusWriteBlock failed");
        }

        static byte ReadEneRegister(IntPtr h, byte addr, ushort reg)
        {
            SmbusWriteWord(h, addr, 0x00, Swap16(reg));
            return SmbusReadByte(h, addr, 0x81);
        }

        static void WriteEneRegister(IntPtr h, byte addr, ushort reg, byte val)
        {
            SmbusWriteWord(h, addr, 0x00, Swap16(reg));
            SmbusWriteByte(h, addr, 0x01, val);
        }

        static void WriteEneBlock(IntPtr h, byte addr, ushort reg, byte[] data)
        {
            SmbusWriteWord(h, addr, 0x00, Swap16(reg));
            SmbusWriteBlock(h, addr, 0x03, data);
        }

        static string ReadEneDeviceName(IntPtr h, byte addr)
        {
            var sb = new StringBuilder(16);
            for (int i = 0; i < 16; i++)
            {
                byte c = ReadEneRegister(h, addr, (ushort)(ENE_REG_DEVICE_NAME + i));
                if (c >= 0x20 && c < 0x7F) sb.Append((char)c);
            }
            return sb.ToString();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetDllDirectory(string lpPathName);

        [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
        static extern int pawnio_version(out uint version);

        [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
        static extern int pawnio_open(out IntPtr handle);

        [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
        static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);

        [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        static extern int pawnio_execute(IntPtr handle, string name, ulong[] input, UIntPtr inSize, [Out] ulong[] output, UIntPtr outSize, out UIntPtr returnSize);

        [DllImport("PawnIOLib.dll", CallingConvention = CallingConvention.StdCall)]
        static extern int pawnio_close(IntPtr handle);
    }
}
