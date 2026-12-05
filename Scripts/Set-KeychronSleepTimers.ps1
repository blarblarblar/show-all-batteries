param(
    [int]$IdleSeconds = 120,
    [int]$SleepSeconds = 1200,
    [switch]$ReadOnly,
    [switch]$ResetDefaults
)

if ($ResetDefaults) {
    $IdleSeconds = 600
    $SleepSeconds = 7200
}

if (-not $ReadOnly) {
    if ($IdleSeconds -lt 5 -or $IdleSeconds -gt 65535) {
        throw "IdleSeconds must be between 5 and 65535 (firmware minimum is 5 seconds)."
    }
    if ($SleepSeconds -lt 60 -or $SleepSeconds -gt 65535) {
        throw "SleepSeconds must be between 60 and 65535 (firmware minimum is 60 seconds)."
    }
    if ($SleepSeconds -lt $IdleSeconds) {
        throw "SleepSeconds ($SleepSeconds) should be greater than or equal to IdleSeconds ($IdleSeconds)."
    }
}

$code = @"
using System;
using System.Runtime.InteropServices;
using System.Threading;

public class KeychronSleepConfig {
    [StructLayout(LayoutKind.Sequential)] public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] public struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }
    [StructLayout(LayoutKind.Sequential)] public struct HIDP_CAPS {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS c);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, string e, IntPtr p, uint f);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr i, IntPtr d, ref Guid g, uint idx, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr i, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, uint size, out uint req, IntPtr d);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr i);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFile(string fn, uint acc, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(IntPtr h, byte[] buf, uint len, out uint written, ref NativeOverlapped ov);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(IntPtr h, byte[] buf, uint len, out uint read, ref NativeOverlapped ov);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(IntPtr h, ref NativeOverlapped ov, out uint transferred, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIoEx(IntPtr h, ref NativeOverlapped ov);
    [DllImport("kernel32.dll")] static extern IntPtr CreateEvent(IntPtr sec, bool manual, bool init, string name);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    static string FindKeychronRawHid() {
        Guid g; HidD_GetHidGuid(out g);
        IntPtr di = SetupDiGetClassDevs(ref g, null, IntPtr.Zero, 0x12);
        try {
            uint idx = 0;
            var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
            while (SetupDiEnumDeviceInterfaces(di, IntPtr.Zero, ref g, idx++, ref iface)) {
                uint req; SetupDiGetDeviceInterfaceDetail(di, ref iface, IntPtr.Zero, 0, out req, IntPtr.Zero);
                IntPtr buf = Marshal.AllocHGlobal((int)req);
                try {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(di, ref iface, buf, req, out req, IntPtr.Zero)) {
                        string path = Marshal.PtrToStringUni(IntPtr.Add(buf, 4));
                        IntPtr h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                        if (h == new IntPtr(-1)) continue;
                        try {
                            var a = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES)) };
                            HidD_GetAttributes(h, ref a);
                            IntPtr ppd; HIDP_CAPS c = new HIDP_CAPS();
                            if (HidD_GetPreparsedData(h, out ppd)) { HidP_GetCaps(ppd, out c); HidD_FreePreparsedData(ppd); }
                            if (a.VendorID == 0x3434 && c.UsagePage == 0xFF60 && c.Usage == 0x0061) return path;
                        } finally { CloseHandle(h); }
                    }
                } finally { Marshal.FreeHGlobal(buf); }
            }
        } finally { SetupDiDestroyDeviceInfoList(di); }
        return null;
    }

    static byte[] ReadOnce(IntPtr h, int len, int ms) {
        byte[] resp = new byte[len];
        IntPtr rEv = CreateEvent(IntPtr.Zero, true, false, null);
        var rov = new NativeOverlapped { EventHandle = rEv };
        try {
            uint r;
            bool ok = ReadFile(h, resp, (uint)len, out r, ref rov);
            if (!ok && Marshal.GetLastWin32Error() == 997) {
                if (WaitForSingleObject(rEv, (uint)ms) == 0) { GetOverlappedResult(h, ref rov, out r, false); return resp; }
                CancelIoEx(h, ref rov); return null;
            }
            return ok ? resp : null;
        } finally { CloseHandle(rEv); }
    }

    static byte[] SendAndMatch(IntPtr h, byte[] payload, byte expectCmd, byte expectSub, int ms = 500) {
        while (ReadOnce(h, 33, 15) != null) {}
        byte[] pkt = new byte[33];
        Array.Copy(payload, pkt, Math.Min(payload.Length, 33));
        IntPtr wEv = CreateEvent(IntPtr.Zero, true, false, null);
        try {
            var wov = new NativeOverlapped { EventHandle = wEv };
            uint w;
            if (!WriteFile(h, pkt, 33, out w, ref wov) && Marshal.GetLastWin32Error() == 997)
                WaitForSingleObject(wEv, 300);
        } finally { CloseHandle(wEv); }

        for (int tries = 0; tries < 5; tries++) {
            var r = ReadOnce(h, 33, ms);
            if (r == null) return null;
            if (r[1] == expectCmd && r[2] == expectSub) return r;
        }
        return null;
    }

    public static void Execute(bool readOnly, ushort idleSec, ushort sleepSec) {
        string path = FindKeychronRawHid();
        if (path == null) throw new Exception("Keychron Raw HID (0xFF60) device not found. Make sure the keyboard or Ultra-Link 8K receiver is connected and awake.");

        IntPtr h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (h == new IntPtr(-1)) throw new Exception("Failed to open Keychron Raw HID interface (Win32 error " + Marshal.GetLastWin32Error() + "). Close Keychron Launcher if open and retry.");

        try {
            var before = SendAndMatch(h, new byte[] { 0x00, 0xA7, 0x0B }, 0xA7, 0x0B);
            if (before == null) throw new Exception("No response to sleep timer read (0xA7 0x0B). Tap a key on the keyboard to wake it and retry.");

            ushort curIdle = (ushort)(before[4] | (before[5] << 8));
            ushort curSleep = (ushort)(before[6] | (before[7] << 8));
            Console.WriteLine(string.Format("Before: Auto Backlight-Off (idle) = {0}s ({1:0.##} min) | Auto Deep-Sleep = {2}s ({3:0.##} min)",
                curIdle, curIdle / 60.0, curSleep, curSleep / 60.0));

            if (readOnly) return;

            byte[] setCmd = new byte[] {
                0x00, 0xA7, 0x0C,
                (byte)(idleSec & 0xFF), (byte)(idleSec >> 8),
                (byte)(sleepSec & 0xFF), (byte)(sleepSec >> 8)
            };
            var setResp = SendAndMatch(h, setCmd, 0xA7, 0x0C);
            if (setResp == null) throw new Exception("No response to sleep timer write (0xA7 0x0C).");
            if (setResp[3] != 0) throw new Exception("Firmware rejected sleep timer values (result=" + setResp[3] + ").");

            Thread.Sleep(150);

            var after = SendAndMatch(h, new byte[] { 0x00, 0xA7, 0x0B }, 0xA7, 0x0B);
            if (after == null) throw new Exception("Write succeeded, but verification read timed out.");

            ushort newIdle = (ushort)(after[4] | (after[5] << 8));
            ushort newSleep = (ushort)(after[6] | (after[7] << 8));
            Console.WriteLine(string.Format("After : Auto Backlight-Off (idle) = {0}s ({1:0.##} min) | Auto Deep-Sleep = {2}s ({3:0.##} min)",
                newIdle, newIdle / 60.0, newSleep, newSleep / 60.0));
            Console.WriteLine("Raw verified response: " + BitConverter.ToString(after, 0, 10));
        } finally {
            CloseHandle(h);
        }
    }
}
"@

Add-Type -TypeDefinition $code
[KeychronSleepConfig]::Execute([bool]$ReadOnly, [uint16]$IdleSeconds, [uint16]$SleepSeconds)
