using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace ShowAllBatteries.Services;

public sealed record HidDeviceDescriptor(
    string DevicePath,
    ushort VendorId,
    ushort ProductId,
    ushort VersionNumber,
    ushort UsagePage,
    ushort Usage,
    ushort InputReportByteLength,
    ushort OutputReportByteLength,
    ushort FeatureReportByteLength,
    string Manufacturer,
    string Product);

public static class NativeHid
{
    public static readonly IntPtr InvalidHandle = new(-1);

    private const uint DIGCF_PRESENT = 0x02;
    private const uint DIGCF_DEVICEINTERFACE = 0x10;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x01;
    private const uint FILE_SHARE_WRITE = 0x02;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const int ERROR_IO_PENDING = 997;

    // Short-lived present-interface path coalesce window (2s) so parallel providers in Task.WhenAll
    // share 1 SetupDi walk per poll instead of 3, plus a present-path descriptor cache so steady-state
    // polls never send redundant USB GET_DESCRIPTOR(STRING) control transfers or CreateFile churn.
    private const long PresentPathsCoalesceMs = 2000;
    private static readonly object EnumerateCacheLock = new();
    private static string[]? _cachedPresentPaths;
    private static long _cachedPresentPathsTick;
    private static readonly ConcurrentDictionary<string, HidDeviceDescriptor> DescriptorCacheByPath =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Immediately invalidates the short-lived SetupDi present-path coalesce cache on WM_DEVICECHANGE or OS resume.
    /// </summary>
    public static void InvalidateDeviceCache()
    {
        lock (EnumerateCacheLock)
        {
            _cachedPresentPaths = null;
            _cachedPresentPathsTick = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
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

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll")]
    private static extern bool HidD_GetAttributes(IntPtr hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll")]
    private static extern bool HidD_GetPreparsedData(IntPtr hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    private static extern bool HidD_GetProductString(IntPtr hidDeviceObject, StringBuilder buffer, int bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    private static extern bool HidD_GetManufacturerString(IntPtr hidDeviceObject, StringBuilder buffer, int bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern bool HidD_SetFeature(IntPtr hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern bool HidD_GetFeature(IntPtr hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern bool HidD_SetOutputReport(IntPtr hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr detailData, uint detailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, ref NativeOverlapped lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, ref NativeOverlapped lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(IntPtr hFile, ref NativeOverlapped lpOverlapped, out uint lpNumberOfBytesTransferred, bool bWait);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(IntPtr hFile, ref NativeOverlapped lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr hObject);

    public static List<HidDeviceDescriptor> EnumerateDevices(ushort? filterVid = null)
    {
        var results = new List<HidDeviceDescriptor>();
        string[] presentPaths = GetPresentHidPaths();
        string? vidToken = filterVid.HasValue ? $"vid_{filterVid.Value:x4}" : null;

        for (int i = 0; i < presentPaths.Length; i++)
        {
            string path = presentPaths[i];
            if (vidToken != null && !path.Contains(vidToken, StringComparison.OrdinalIgnoreCase))
                continue;

            if (DescriptorCacheByPath.TryGetValue(path, out var cached))
            {
                if (!filterVid.HasValue || cached.VendorId == filterVid.Value)
                    results.Add(cached);
                continue;
            }

            var opened = TryReadHidDescriptor(path);
            if (opened != null)
            {
                DescriptorCacheByPath[path] = opened;
                if (!filterVid.HasValue || opened.VendorId == filterVid.Value)
                    results.Add(opened);
            }
        }

        return results;
    }

    private static string[] GetPresentHidPaths()
    {
        long nowTick = Environment.TickCount64;
        lock (EnumerateCacheLock)
        {
            if (_cachedPresentPaths != null && (nowTick - _cachedPresentPathsTick) < PresentPathsCoalesceMs)
            {
                return _cachedPresentPaths;
            }
        }

        var paths = new List<string>(64);
        HidD_GetHidGuid(out var hidGuid);
        IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfo != InvalidHandle)
        {
            try
            {
                uint idx = 0;
                var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                while (SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, idx++, ref iface))
                {
                    SetupDiGetDeviceInterfaceDetail(devInfo, ref iface, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                    if (reqSize == 0) continue;

                    IntPtr buf = Marshal.AllocHGlobal((int)reqSize);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref iface, buf, reqSize, out _, IntPtr.Zero))
                            continue;

                        string path = Marshal.PtrToStringUni(IntPtr.Add(buf, 4)) ?? string.Empty;
                        if (!string.IsNullOrEmpty(path))
                        {
                            paths.Add(path);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfo);
            }
        }

        string[] snapshot = paths.ToArray();

        // Evict cached descriptors for any HID interface that was physically unplugged
        if (!DescriptorCacheByPath.IsEmpty)
        {
            var activeSet = new HashSet<string>(snapshot, StringComparer.OrdinalIgnoreCase);
            foreach (string key in DescriptorCacheByPath.Keys)
            {
                if (!activeSet.Contains(key))
                {
                    DescriptorCacheByPath.TryRemove(key, out _);
                }
            }
        }

        lock (EnumerateCacheLock)
        {
            _cachedPresentPaths = snapshot;
            _cachedPresentPathsTick = Environment.TickCount64;
        }

        return snapshot;
    }

    private static HidDeviceDescriptor? TryReadHidDescriptor(string path)
    {
        IntPtr h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h == InvalidHandle) return null;

        try
        {
            var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
            if (!HidD_GetAttributes(h, ref attr)) return null;

            HIDP_CAPS caps = default;
            if (HidD_GetPreparsedData(h, out IntPtr ppd))
            {
                HidP_GetCaps(ppd, out caps);
                HidD_FreePreparsedData(ppd);
            }

            var mfg = new StringBuilder(256);
            var prod = new StringBuilder(256);
            HidD_GetManufacturerString(h, mfg, mfg.Capacity);
            HidD_GetProductString(h, prod, prod.Capacity);

            return new HidDeviceDescriptor(
                path,
                attr.VendorID,
                attr.ProductID,
                attr.VersionNumber,
                caps.UsagePage,
                caps.Usage,
                caps.InputReportByteLength,
                caps.OutputReportByteLength,
                caps.FeatureReportByteLength,
                mfg.ToString().Trim(),
                prod.ToString().Trim());
        }
        finally
        {
            CloseHandle(h);
        }
    }

    public static IntPtr OpenForFeature(string path) =>
        CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);

    public static IntPtr OpenForReadWrite(string path) =>
        CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);

    public static bool WriteOverlapped(IntPtr handle, byte[] buffer, int timeoutMs = 300)
    {
        IntPtr ev = CreateEvent(IntPtr.Zero, true, false, null);
        if (ev == IntPtr.Zero) return false;
        try
        {
            var ov = new NativeOverlapped { EventHandle = ev };
            bool ok = WriteFile(handle, buffer, (uint)buffer.Length, out _, ref ov);
            if (!ok)
            {
                if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return false;
                if (WaitForSingleObject(ev, (uint)timeoutMs) != 0)
                {
                    CancelIoEx(handle, ref ov);
                    return false;
                }
                GetOverlappedResult(handle, ref ov, out _, false);
            }
            return true;
        }
        finally
        {
            CloseHandle(ev);
        }
    }

    public static byte[]? ReadOverlapped(IntPtr handle, int length, int timeoutMs = 250)
    {
        byte[] buffer = new byte[length];
        IntPtr ev = CreateEvent(IntPtr.Zero, true, false, null);
        if (ev == IntPtr.Zero) return null;
        try
        {
            var ov = new NativeOverlapped { EventHandle = ev };
            bool ok = ReadFile(handle, buffer, (uint)length, out _, ref ov);
            if (!ok)
            {
                if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return null;
                if (WaitForSingleObject(ev, (uint)timeoutMs) != 0)
                {
                    CancelIoEx(handle, ref ov);
                    return null;
                }
                GetOverlappedResult(handle, ref ov, out _, false);
            }
            return buffer;
        }
        finally
        {
            CloseHandle(ev);
        }
    }

    public static void DrainInput(IntPtr handle, int length, int maxPackets = 12)
    {
        for (int i = 0; i < maxPackets; i++)
        {
            if (ReadOverlapped(handle, length, timeoutMs: 0) == null) break;
        }
    }

    /// <summary>
    /// Arms an overlapped interrupt IN read BEFORE issuing a control-endpoint HidD_SetOutputReport,
    /// ensuring fast vendor responses (such as Keychron Ultra-Link 8K 0xB5/0xB6 &amp; 0xB3/0xB4) are never missed.
    /// </summary>
    public static byte[]? SetOutputReportAndRead(
        IntPtr handle,
        byte[] outputReport,
        int inputReportLength,
        Func<byte[], bool>? responseMatcher = null,
        int timeoutMs = 400)
    {
        IntPtr ev = CreateEvent(IntPtr.Zero, true, false, null);
        if (ev == IntPtr.Zero) return null;

        try
        {
            byte[] resp = new byte[inputReportLength];
            var ov = new NativeOverlapped { EventHandle = ev };

            bool readImmediate = ReadFile(handle, resp, (uint)inputReportLength, out _, ref ov);
            int readErr = readImmediate ? 0 : Marshal.GetLastWin32Error();
            if (!readImmediate && readErr != ERROR_IO_PENDING) return null;

            if (!HidD_SetOutputReport(handle, outputReport, outputReport.Length))
            {
                if (!readImmediate) CancelIoEx(handle, ref ov);
                return null;
            }

            if (!readImmediate)
            {
                if (WaitForSingleObject(ev, (uint)timeoutMs) != 0)
                {
                    CancelIoEx(handle, ref ov);
                    return null;
                }
                GetOverlappedResult(handle, ref ov, out _, false);
            }

            if (responseMatcher == null || responseMatcher(resp))
                return resp;

            // If an unrelated buffered input packet arrived first, read up to 2 more packets within timeout
            for (int extra = 0; extra < 2; extra++)
            {
                var next = ReadOverlapped(handle, inputReportLength, Math.Max(80, timeoutMs / 2));
                if (next == null) break;
                if (responseMatcher(next)) return next;
            }

            return null;
        }
        finally
        {
            CloseHandle(ev);
        }
    }
}
