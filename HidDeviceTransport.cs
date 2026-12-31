using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace RgbLite
{
    public sealed class HidDeviceInfo
    {
        public string Path;
        public ushort VendorId;
        public ushort ProductId;
        public ushort UsagePage;
        public ushort Usage;
        public ushort FeatureReportByteLength;
        public ushort OutputReportByteLength;
    }

    /// <summary>
    /// Reusable Win32 HID transport layer shared by built-in controllers (YICO) and external Plugins\*.cs drivers.
    /// </summary>
    public sealed class HidDeviceTransport : IDisposable
    {
        readonly object _lock = new object();
        IntPtr _handle = INVALID_HANDLE_VALUE;

        public bool IsOpen
        {
            get { lock (_lock) { return _handle != INVALID_HANDLE_VALUE; } }
        }

        public ushort VendorId { get; private set; }
        public ushort ProductId { get; private set; }
        public ushort UsagePage { get; private set; }
        public ushort Usage { get; private set; }
        public ushort FeatureReportByteLength { get; private set; }
        public ushort OutputReportByteLength { get; private set; }
        public string DevicePath { get; private set; }

        public static List<HidDeviceInfo> FindDevices(ushort vendorId, ushort[] productIds, string pathMustContain = null)
        {
            var results = new List<HidDeviceInfo>();
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);

            IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (devInfo == INVALID_HANDLE_VALUE) return results;

            string vidNeedle = string.Format("vid_{0:x4}", vendorId);

            try
            {
                for (uint index = 0; ; index++)
                {
                    var ifaceData = new SP_DEVICE_INTERFACE_DATA();
                    ifaceData.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index, ref ifaceData))
                        break;

                    uint requiredSize = 0;
                    SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, IntPtr.Zero, 0, out requiredSize, IntPtr.Zero);
                    if (requiredSize == 0) continue;

                    IntPtr detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, detailBuf, requiredSize, out requiredSize, IntPtr.Zero))
                            continue;

                        string path = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                        if (string.IsNullOrEmpty(path)) continue;
                        if (path.IndexOf(vidNeedle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (!string.IsNullOrEmpty(pathMustContain) &&
                            path.IndexOf(pathMustContain, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        IntPtr h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                        if (h == INVALID_HANDLE_VALUE) continue;
                        try
                        {
                            var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES)) };
                            if (HidD_GetAttributes(h, ref attrs) && attrs.VendorID == vendorId)
                            {
                                bool pidMatch = (productIds == null || productIds.Length == 0);
                                if (!pidMatch)
                                {
                                    for (int i = 0; i < productIds.Length; i++)
                                    {
                                        if (attrs.ProductID == productIds[i]) { pidMatch = true; break; }
                                    }
                                }
                                if (pidMatch)
                                {
                                    ushort uPage = 0, usage = 0, featLen = 0, outLen = 0;
                                    IntPtr ppd;
                                    if (HidD_GetPreparsedData(h, out ppd))
                                    {
                                        try
                                        {
                                            HIDP_CAPS caps;
                                            if (HidP_GetCaps(ppd, out caps) == HIDP_STATUS_SUCCESS)
                                            {
                                                uPage = caps.UsagePage;
                                                usage = caps.Usage;
                                                featLen = caps.FeatureReportByteLength;
                                                outLen = caps.OutputReportByteLength;
                                            }
                                        }
                                        finally { HidD_FreePreparsedData(ppd); }
                                    }

                                    results.Add(new HidDeviceInfo
                                    {
                                        Path = path,
                                        VendorId = attrs.VendorID,
                                        ProductId = attrs.ProductID,
                                        UsagePage = uPage,
                                        Usage = usage,
                                        FeatureReportByteLength = featLen,
                                        OutputReportByteLength = outLen
                                    });
                                }
                            }
                        }
                        finally { CloseHandle(h); }
                    }
                    finally { Marshal.FreeHGlobal(detailBuf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(devInfo); }

            return results;
        }

        public bool Open(string path, ushort vid, ushort pid)
        {
            return Open(path, vid, pid, 0, 0, 0, 0);
        }

        public bool Open(string path, ushort vid, ushort pid, ushort usagePage, ushort usage, ushort featLen, ushort outLen)
        {
            lock (_lock)
            {
                CloseInternal();
                IntPtr h = CreateFile(
                    path,
                    GENERIC_READ | GENERIC_WRITE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    FILE_FLAG_OVERLAPPED,
                    IntPtr.Zero);

                if (h == INVALID_HANDLE_VALUE)
                {
                    // Fallback for Feature-Report-only keyboard/HID collections that reject GENERIC_READ|WRITE
                    h = CreateFile(
                        path,
                        0,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero);
                }

                if (h == INVALID_HANDLE_VALUE) return false;

                _handle = h;
                VendorId = vid;
                ProductId = pid;
                UsagePage = usagePage;
                Usage = usage;
                FeatureReportByteLength = featLen;
                OutputReportByteLength = outLen;
                DevicePath = path;
                return true;
            }
        }

        public bool OpenFirst(ushort vendorId, ushort[] productIds, string pathMustContain = null)
        {
            var found = FindDevices(vendorId, productIds, pathMustContain);
            foreach (var dev in found)
            {
                if (Open(dev.Path, dev.VendorId, dev.ProductId, dev.UsagePage, dev.Usage, dev.FeatureReportByteLength, dev.OutputReportByteLength))
                    return true;
            }
            return false;
        }

        public bool OpenFirst(ushort vendorId, ushort[] productIds, string pathMustContain, ushort usagePage, ushort usage, ushort minFeatureReportLen = 0)
        {
            var found = FindDevices(vendorId, productIds, pathMustContain);
            foreach (var dev in found)
            {
                if (usagePage != 0 && dev.UsagePage != usagePage) continue;
                if (usage != 0 && dev.Usage != usage) continue;
                if (minFeatureReportLen > 0 && dev.FeatureReportByteLength < minFeatureReportLen) continue;
                if (Open(dev.Path, dev.VendorId, dev.ProductId, dev.UsagePage, dev.Usage, dev.FeatureReportByteLength, dev.OutputReportByteLength))
                    return true;
            }
            return false;
        }

        public void WriteReport(byte[] buffer, int timeoutMs = 500)
        {
            IntPtr h;
            lock (_lock) { h = _handle; }
            if (h == INVALID_HANDLE_VALUE) throw new InvalidOperationException("HID device is not open.");

            using (var ev = new ManualResetEvent(false))
            {
                var ov = new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() };
                uint written;
                bool ok = WriteFile(h, buffer, (uint)buffer.Length, out written, ref ov);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_IO_PENDING)
                        throw new Exception("WriteFile failed: " + err);

                    if (!ev.WaitOne(timeoutMs))
                    {
                        CancelIoEx(h, ref ov);
                        throw new Exception("WriteFile timed out.");
                    }
                    if (!GetOverlappedResult(h, ref ov, out written, false))
                        throw new Exception("GetOverlappedResult failed: " + Marshal.GetLastWin32Error());
                }
            }
        }

        public int ReadReport(byte[] buffer, int timeoutMs = 300)
        {
            IntPtr h;
            lock (_lock) { h = _handle; }
            if (h == INVALID_HANDLE_VALUE) return -1;

            using (var ev = new ManualResetEvent(false))
            {
                var ov = new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() };
                uint read;
                bool ok = ReadFile(h, buffer, (uint)buffer.Length, out read, ref ov);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_IO_PENDING) return -1;
                    if (!ev.WaitOne(timeoutMs)) { CancelIoEx(h, ref ov); return 0; }
                    if (!GetOverlappedResult(h, ref ov, out read, false)) return -1;
                }
                return (int)read;
            }
        }

        public bool SendFeatureReport(byte[] buffer)
        {
            IntPtr h;
            lock (_lock) { h = _handle; }
            if (h == INVALID_HANDLE_VALUE) return false;
            return HidD_SetFeature(h, buffer, (uint)buffer.Length);
        }

        public bool GetFeatureReport(byte[] buffer)
        {
            IntPtr h;
            lock (_lock) { h = _handle; }
            if (h == INVALID_HANDLE_VALUE) return false;
            return HidD_GetFeature(h, buffer, (uint)buffer.Length);
        }

        public void Close()
        {
            lock (_lock) { CloseInternal(); }
        }

        void CloseInternal()
        {
            if (_handle != INVALID_HANDLE_VALUE)
            {
                try { CloseHandle(_handle); } catch { }
                _handle = INVALID_HANDLE_VALUE;
            }
        }

        public void Dispose()
        {
            Close();
        }

        static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        const int DIGCF_PRESENT = 0x02;
        const int DIGCF_DEVICEINTERFACE = 0x10;
        const int ERROR_IO_PENDING = 997;
        const uint GENERIC_READ = 0x80000000;
        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_READ = 0x00000001;
        const uint FILE_SHARE_WRITE = 0x00000002;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        const int HIDP_STATUS_SUCCESS = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        [DllImport("hid.dll", SetLastError = true)]
        static extern void HidD_GetHidGuid(out Guid HidGuid);

        [DllImport("hid.dll", SetLastError = true)]
        static extern bool HidD_GetAttributes(IntPtr HidDeviceObject, ref HIDD_ATTRIBUTES Attributes);

        [DllImport("hid.dll", SetLastError = true)]
        static extern bool HidD_GetPreparsedData(IntPtr HidDeviceObject, out IntPtr PreparsedData);

        [DllImport("hid.dll", SetLastError = true)]
        static extern bool HidD_FreePreparsedData(IntPtr PreparsedData);

        [DllImport("hid.dll", SetLastError = true)]
        static extern int HidP_GetCaps(IntPtr PreparsedData, out HIDP_CAPS Capabilities);

        [DllImport("hid.dll", SetLastError = true)]
        static extern bool HidD_SetFeature(IntPtr HidDeviceObject, byte[] ReportBuffer, uint ReportBufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        static extern bool HidD_GetFeature(IntPtr HidDeviceObject, [Out] byte[] ReportBuffer, uint ReportBufferLength);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, string Enumerator, IntPtr hwndParent, int Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid, uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr DeviceInfoSet, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData, IntPtr DeviceInterfaceDetailData, uint DeviceInterfaceDetailDataSize, out uint RequiredSize, IntPtr DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, ref NativeOverlapped lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, ref NativeOverlapped lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetOverlappedResult(IntPtr hFile, ref NativeOverlapped lpOverlapped, out uint lpNumberOfBytesTransferred, bool bWait);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CancelIoEx(IntPtr hFile, ref NativeOverlapped lpOverlapped);
    }
}
