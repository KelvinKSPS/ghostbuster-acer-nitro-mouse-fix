using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

// Probe: enumerates Raw Input, resolves HID paths via SetupAPI, opens the
// Precision Touchpad collection and prints caps / value caps. No external dependencies.
static class TpProbe
{
    // ---------- Raw Input ----------
    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }

    [StructLayout(LayoutKind.Explicit)]
    struct RID_DEVICE_INFO
    {
        [FieldOffset(0)] public uint cbSize;
        [FieldOffset(4)] public uint dwType;
        [FieldOffset(8)] public RID_DEVICE_INFO_MOUSE mouse;
        [FieldOffset(8)] public RID_DEVICE_INFO_KEYBOARD keyboard;
        [FieldOffset(8)] public RID_DEVICE_INFO_HID hid;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct RID_DEVICE_INFO_MOUSE { public uint dwId, dwNumberOfButtons, dwSampleRate, fHasHorizontalWheel; }
    [StructLayout(LayoutKind.Sequential)]
    struct RID_DEVICE_INFO_KEYBOARD { public uint dwType, dwSubType, dwKeyboardMode, dwNumberOfFunctionKeys, dwNumberOfIndicators, dwNumberOfKeysTotal; }
    [StructLayout(LayoutKind.Sequential)]
    struct RID_DEVICE_INFO_HID { public uint dwVendorId, dwProductId, dwVersionNumber; public ushort usUsagePage, usUsage; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint GetRawInputDeviceList(IntPtr pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetRawInputDeviceInfoW(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

    // ---------- SetupAPI ----------
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, IntPtr Enumerator, IntPtr hwndParent, uint Flags);
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public uint cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid, uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr DeviceInfoSet, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData, IntPtr DeviceInterfaceDetailData, uint DeviceInterfaceDetailDataSize, out uint RequiredSize, IntPtr DeviceInfoData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInstanceIdW(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, StringBuilder DeviceInstanceId, uint DeviceInstanceIdSize, out uint RequiredSize);
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    // ---------- Kernel32 ----------
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    static readonly IntPtr INVALID = new IntPtr(-1);

    // ---------- HID ----------
    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES { public uint Size; public ushort VendorID, ProductID, VersionNumber; }
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pp);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pp);
    [DllImport("hid.dll")] static extern bool HidD_GetManufacturerString(IntPtr h, StringBuilder b, uint len);
    [DllImport("hid.dll")] static extern bool HidD_GetProductString(IntPtr h, StringBuilder b, uint len);
    [DllImport("hid.dll")] static extern bool HidD_GetSerialNumberString(IntPtr h, StringBuilder b, uint len);

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage;
        public ushort InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_VALUE_CAPS
    {
        public ushort UsagePage; public byte ReportID, IsAlias; public ushort BitField;
        public ushort LinkCollection, LinkUsage, LinkUsagePage;
        public byte IsRange, IsStringRange, IsDesignatorRange, IsAbsolute, HasNull, Reserved;
        public ushort BitSize, ReportCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)] public ushort[] Reserved2;
        public uint UnitsExp, Units;
        public int LogicalMin, LogicalMax, PhysicalMin, PhysicalMax;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public ushort[] U;
    }
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, ref HIDP_CAPS caps);
    [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int reportType, [Out] HIDP_VALUE_CAPS[] caps, ref ushort len, IntPtr pp);

    const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;

    static string UsageName(ushort page, ushort usage)
    {
        if (page == 0x0D)
        {
            switch (usage)
            {
                case 0x05: return "Touch Pad (PTP)";
                case 0x22: return "Finger";
                case 0x42: return "Tip Switch";
                case 0x47: return "Confidence";
                case 0x48: return "Width";
                case 0x49: return "Height";
                case 0x51: return "Contact Identifier";
                case 0x52: return "Device Mode";
                case 0x54: return "Contact Count";
                case 0x56: return "Scan Time";
                case 0x55: return "Contact Count Maximum";
                case 0x57: return "Button Switch";
                default: return "Digitizer";
            }
        }
        if (page == 0x01 && usage == 0x02) return "Mouse";
        if (page == 0x01 && usage == 0x30) return "X";
        if (page == 0x01 && usage == 0x31) return "Y";
        if (page == 0x01 && usage == 0x01) return "Pointer";
        return "";
    }

    static void Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("=== RAW INPUT DEVICES ===");
        uint n = 0, sz = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICELIST));
        GetRawInputDeviceList(IntPtr.Zero, ref n, sz);
        IntPtr buf = Marshal.AllocHGlobal((int)(n * sz));
        uint got = GetRawInputDeviceList(buf, ref n, sz);
        Console.WriteLine("count=" + got);
        for (int i = 0; i < got; i++)
        {
            var e = (RAWINPUTDEVICELIST)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + i * sz), typeof(RAWINPUTDEVICELIST));
            uint len = 0;
            GetRawInputDeviceInfoW(e.hDevice, 0x20000007 /*RIDI_DEVICENAME*/, IntPtr.Zero, ref len);
            string name = "";
            if (len > 0)
            {
                IntPtr nb = Marshal.AllocHGlobal((int)len * 2);
                GetRawInputDeviceInfoW(e.hDevice, 0x20000007, nb, ref len);
                name = Marshal.PtrToStringUni(nb) ?? "";
                Marshal.FreeHGlobal(nb);
            }
            string extra = "";
            if (e.dwType == 2 /*RIM_TYPEHID*/)
            {
                var info = new RID_DEVICE_INFO();
                info.cbSize = (uint)Marshal.SizeOf(typeof(RID_DEVICE_INFO));
                uint s2 = info.cbSize;
                IntPtr ib = Marshal.AllocHGlobal((int)s2);
                Marshal.StructureToPtr(info, ib, false);
                if (GetRawInputDeviceInfoW(e.hDevice, 0x2000000b /*RIDI_DEVICEINFO*/, ib, ref s2) > 0)
                {
                    var r = (RID_DEVICE_INFO)Marshal.PtrToStructure(ib, typeof(RID_DEVICE_INFO));
                    extra = string.Format("VID_{0:X4} PID_{1:X4} UP={2:X2} U={3:X2} {4}",
                        r.hid.dwVendorId, r.hid.dwProductId, r.hid.usUsagePage, r.hid.usUsage,
                        UsageName(r.hid.usUsagePage, r.hid.usUsage));
                }
                Marshal.FreeHGlobal(ib);
            }
            Console.WriteLine(string.Format("  [{0}] {1}\n        {2}", e.dwType, name, extra));
        }
        Marshal.FreeHGlobal(buf);

        Console.WriteLine();
        Console.WriteLine("=== HID INTERFACES (SetupAPI) ===");
        Guid hidGuid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set != INVALID)
        {
            var did = new SP_DEVICE_INTERFACE_DATA();
            did.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref did); i++)
            {
                uint req;
                SetupDiGetDeviceInterfaceDetailW(set, ref did, IntPtr.Zero, 0, out req, IntPtr.Zero);
                IntPtr db = Marshal.AllocHGlobal((int)req);
                Marshal.WriteInt32(db, 0, IntPtr.Size == 8 ? 8 : 6);
                uint req2;
                if (!SetupDiGetDeviceInterfaceDetailW(set, ref did, db, req, out req2, IntPtr.Zero)) { Marshal.FreeHGlobal(db); continue; }
                string path = Marshal.PtrToStringUni(new IntPtr(db.ToInt64() + 4)) ?? "";
                Marshal.FreeHGlobal(db);

                string inst = "";
                var devInfo = new SP_DEVINFO_DATA();
                devInfo.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                var sb = new StringBuilder(512);
                uint rl;
                if (SetupDiGetDeviceInstanceIdW(set, ref devInfo, sb, 512, out rl)) inst = sb.ToString();

                if (path.IndexOf("ELAN050A", StringComparison.OrdinalIgnoreCase) < 0) continue;

                Console.WriteLine("  " + path);
                Console.WriteLine("     InstanceId: " + inst);
                ProbeHandle(path);
            }
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    static void ProbeHandle(string path)
    {
        // 1) try read-only, exclusive released (share read|write)
        IntPtr h = CreateFileW(path, 0x80000000 /*GENERIC_READ*/, 3 /*FILE_SHARE_READ|WRITE*/, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0, IntPtr.Zero);
        int err = Marshal.GetLastWin32Error();
        Console.WriteLine("     Open(GENERIC_READ, share=RW): " + (h == INVALID ? "FAIL err=" + err + " " + new System.ComponentModel.Win32Exception(err).Message : "OK"));
        if (h == INVALID)
        {
            h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            err = Marshal.GetLastWin32Error();
            Console.WriteLine("     Open(access=0, share=RW): " + (h == INVALID ? "FAIL err=" + err + " " + new System.ComponentModel.Win32Exception(err).Message : "OK"));
            if (h == INVALID) return;
        }

        var attr = new HIDD_ATTRIBUTES(); attr.Size = (uint)Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
        if (HidD_GetAttributes(h, ref attr))
            Console.WriteLine(string.Format("     VID={0:X4} PID={1:X4} Ver={2:X4}", attr.VendorID, attr.ProductID, attr.VersionNumber));

        IntPtr pp;
        if (!HidD_GetPreparsedData(h, out pp))
        {
            Console.WriteLine("     PreparsedData: FAIL err=" + Marshal.GetLastWin32Error());
            CloseHandle(h); return;
        }
        var caps = new HIDP_CAPS();
        int st = HidP_GetCaps(pp, ref caps);
        if (st != 0x00110000) // HIDP_STATUS_SUCCESS
        {
            Console.WriteLine("     HidP_GetCaps FAIL 0x" + st.ToString("X8"));
            HidD_FreePreparsedData(pp); CloseHandle(h); return;
        }
        Console.WriteLine(string.Format("     Caps: UP={0:X2} U={1:X2} ({2}) InLen={3} OutLen={4} FeatLen={5}",
            caps.UsagePage, caps.Usage, UsageName(caps.UsagePage, caps.Usage),
            caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength));
        Console.WriteLine(string.Format("     ValueCaps in={0} out={1} feat={2}  ButtonCaps in={3}",
            caps.NumberInputValueCaps, caps.NumberOutputValueCaps, caps.NumberFeatureValueCaps, caps.NumberInputButtonCaps));

        DumpCaps(pp, 0 /*input*/, caps.NumberInputValueCaps);
        DumpCaps(pp, 2 /*feature*/, caps.NumberFeatureValueCaps);

        HidD_FreePreparsedData(pp);
        CloseHandle(h);
    }

    static void DumpCaps(IntPtr pp, int reportType, int count)
    {
        if (count <= 0) return;
        var arr = new HIDP_VALUE_CAPS[count];
        ushort len = (ushort)count;
        int st = HidP_GetValueCaps(reportType, arr, ref len, pp);
        if (st != 0x00110000) { Console.WriteLine("     HidP_GetValueCaps(" + reportType + ") FAIL 0x" + st.ToString("X8")); return; }
        string tag = reportType == 0 ? "IN" : "FEAT";
        for (int i = 0; i < len; i++)
        {
            var c = arr[i];
            ushort u = c.IsRange != 0 ? c.U[0] : c.U[0];
            string rng = c.IsRange != 0 ? string.Format("-{0}", c.U[1]) : "";
            Console.WriteLine(string.Format("     {0} rid={1} UP={2:X2} U={3:X2}{4} {5} bits={6} cnt={7} log=[{8}..{9}] phys=[{10}..{11}] abs={12}",
                tag, c.ReportID, c.UsagePage, u, rng, UsageName(c.UsagePage, u),
                c.BitSize, c.ReportCount, c.LogicalMin, c.LogicalMax, c.PhysicalMin, c.PhysicalMax, c.IsAbsolute));
        }
    }
}
