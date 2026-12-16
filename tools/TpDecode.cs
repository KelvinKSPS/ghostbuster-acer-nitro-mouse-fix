using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// tp-decode: decodifica os relatorios HID brutos do PTP (hex no JSONL) usando as
// capacidades reais do driver, e cruza com os eventos de ponteiro (WH_MOUSE_LL).
static class TpDecode
{
    // ---- HID ----
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pp);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pp);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, ref HIDP_CAPS caps);
    [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int rt, ushort up, ushort lc, ushort usage, out uint val, IntPtr pp, byte[] report, uint len);
    [DllImport("hid.dll")] static extern int HidP_GetUsages(int rt, ushort up, ushort lc, ushort[] list, ref uint len, IntPtr pp, byte[] report, uint rlen);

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

    // ---- SetupAPI ----
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr p, uint f);
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public uint cbSize; public Guid g; public uint Flags; public IntPtr R; }
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, uint i, ref SP_DEVICE_INTERFACE_DATA x);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref SP_DEVICE_INTERFACE_DATA x, IntPtr b, uint bs, out uint req, IntPtr d);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string n, uint a, uint sh, IntPtr sec, uint disp, uint fl, IntPtr t);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    class HidEv { public double t; public int cid, x, y, scan, cc; public bool tip, inrange, conf; public int b0, b1, b2; }
    class Mov { public double t; public int x, y, msg, fl; }
    class Phase { public double t; public string name; }

    static readonly Regex rT = new Regex("\"t\":([0-9.]+)");
    static readonly Regex rX = new Regex("\"x\":(-?\\d+)");
    static readonly Regex rY = new Regex("\"y\":(-?\\d+)");
    static readonly Regex rMsg = new Regex("\"msg\":(\\d+)");
    static readonly Regex rFl = new Regex("\"fl\":(\\d+)");
    static readonly Regex rHex = new Regex("\"hex\":\"([0-9A-F]+)\"");
    static readonly Regex rName = new Regex("\"name\":\"([a-z_]+)\"");

    static double D(Match m) { return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); }

    static IntPtr OpenPtp(out HIDP_CAPS caps)
    {
        caps = new HIDP_CAPS();
        Guid hid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        IntPtr set = SetupDiGetClassDevs(ref hid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set == new IntPtr(-1)) return IntPtr.Zero;
        var did = new SP_DEVICE_INTERFACE_DATA(); did.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
        for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref did); i++)
        {
            uint req; SetupDiGetDeviceInterfaceDetailW(set, ref did, IntPtr.Zero, 0, out req, IntPtr.Zero);
            IntPtr db = Marshal.AllocHGlobal((int)req);
            Marshal.WriteInt32(db, 0, IntPtr.Size == 8 ? 8 : 6);
            uint req2;
            bool okd = SetupDiGetDeviceInterfaceDetailW(set, ref did, db, req, out req2, IntPtr.Zero);
            string path = okd ? (Marshal.PtrToStringUni(new IntPtr(db.ToInt64() + 4)) ?? "") : "";
            Marshal.FreeHGlobal(db);
            if (!path.ToLowerInvariant().Contains("elan050a&col03")) continue;
            IntPtr h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h == new IntPtr(-1)) { Console.WriteLine("open falhou " + Marshal.GetLastWin32Error()); continue; }
            IntPtr pp; if (!HidD_GetPreparsedData(h, out pp)) { Console.WriteLine("preparsed falhou"); return IntPtr.Zero; }
            HidP_GetCaps(pp, ref caps);
            SetupDiDestroyDeviceInfoList(set);
            return pp;
        }
        SetupDiDestroyDeviceInfoList(set);
        return IntPtr.Zero;
    }

    static bool Decode(IntPtr pp, byte[] rep, HidEv e)
    {
        uint v;
        if (HidP_GetUsageValue(0, 0x0D, 0, 0x51, out v, pp, rep, (uint)rep.Length) == 0x00110000) e.cid = (int)v; else e.cid = -1;
        if (HidP_GetUsageValue(0, 0x01, 0, 0x30, out v, pp, rep, (uint)rep.Length) == 0x00110000) e.x = (int)v; else e.x = -1;
        if (HidP_GetUsageValue(0, 0x01, 0, 0x31, out v, pp, rep, (uint)rep.Length) == 0x00110000) e.y = (int)v; else e.y = -1;
        if (HidP_GetUsageValue(0, 0x0D, 0, 0x56, out v, pp, rep, (uint)rep.Length) == 0x00110000) e.scan = (int)v; else e.scan = -1;
        if (HidP_GetUsageValue(0, 0x0D, 0, 0x54, out v, pp, rep, (uint)rep.Length) == 0x00110000) e.cc = (int)v; else e.cc = -1;
        e.tip = Usages(pp, rep, 0x0D, 0x42);
        e.inrange = Usages(pp, rep, 0x0D, 0x32);
        e.conf = Usages(pp, rep, 0x0D, 0x47);
        return e.cid >= 0 && e.x >= 0;
    }

    static bool Usages(IntPtr pp, byte[] rep, ushort up, ushort usage)
    {
        var list = new ushort[] { usage };
        uint len = 1;
        int st = HidP_GetUsages(0, up, 0, list, ref len, pp, rep, (uint)rep.Length);
        return st == 0x00110000 && len > 0;
    }

    static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string path = args.Length > 0 ? args[0] : "tp_test3.jsonl";
        HIDP_CAPS caps;
        IntPtr pp = OpenPtp(out caps);
        if (pp == IntPtr.Zero) { Console.WriteLine("nao obtive preparsed data"); return; }
        Console.WriteLine(string.Format("PTP: UP={0:X2} U={1:X2} InLen={2} ValueCaps={3} ButtonCaps={4}",
            caps.UsagePage, caps.Usage, caps.InputReportByteLength, caps.NumberInputValueCaps, caps.NumberInputButtonCaps));

        var hids = new List<HidEv>();
        var movs = new List<Mov>();
        var phases = new List<Phase>();
        var unknown = new List<string>();
        int badParse = 0;

        foreach (var line in File.ReadLines(path))
        {
            if (line.Contains("\"meta\":\"phase\"")) { phases.Add(new Phase { t = D(rT.Match(line)), name = rName.Match(line).Groups[1].Value }); continue; }
            if (line.Contains("\"src\":\"hid\""))
            {
                var mh = rHex.Match(line);
                if (!mh.Success) { continue; }
                string hx = mh.Groups[1].Value;
                var rep = new byte[12];
                for (int i = 0; i < 12 && i * 2 + 1 < hx.Length; i++) rep[i] = Convert.ToByte(hx.Substring(i * 2, 2), 16);
                var e = new HidEv { t = D(rT.Match(line)) };
                if (!Decode(pp, rep, e)) { if (unknown.Count < 5) unknown.Add(hx); badParse++; continue; }
                hids.Add(e);
                continue;
            }
            if (line.Contains("\"src\":\"ll\""))
            {
                movs.Add(new Mov { t = D(rT.Match(line)), x = int.Parse(rX.Match(line).Groups[1].Value), y = int.Parse(rY.Match(line).Groups[1].Value), msg = int.Parse(rMsg.Match(line).Groups[1].Value), fl = int.Parse(rFl.Match(line).Groups[1].Value) });
            }
        }
        HidD_FreePreparsedData(pp);

        Console.WriteLine(string.Format("HID decodificados={0}  invalidos={1}  movimentos={2}  fases={3}", hids.Count, badParse, movs.Count, phases.Count));
        foreach (var u in unknown) Console.WriteLine("  hex nao decodificado: " + u);
        if (hids.Count > 0)
        {
            var e0 = hids[0];
            Console.WriteLine(string.Format("exemplo: cid={0} x={1} y={2} scan={3} cc={4} tip={5} range={6} conf={7}", e0.cid, e0.x, e0.y, e0.scan, e0.cc, e0.tip, e0.inrange, e0.conf));
            int tipT = 0, tipF = 0, ccGt1 = 0, cidMix = 0;
            foreach (var e in hids) { if (e.tip) tipT++; else tipF++; if (e.cc > 1) ccGt1++; }
            Console.WriteLine(string.Format("tip=true {0}  tip=false {1}  cc>1 {2}", tipT, tipF, ccGt1));
        }

        // --- saltos no espaco do sensor (HID), por ContactID ---
        var byCid = new Dictionary<int, List<HidEv>>();
        foreach (var e in hids)
        {
            if (!byCid.ContainsKey(e.cid)) byCid[e.cid] = new List<HidEv>();
            byCid[e.cid].Add(e);
        }
        Console.WriteLine();
        Console.WriteLine("=== MAIORES SALTOS NO SENSOR (mesmo ContactID, entre relatorios consecutivos) ===");
        var jumps = new List<string>();
        foreach (var kv in byCid)
        {
            var l = kv.Value;
            for (int i = 1; i < l.Count; i++)
            {
                double dx = l[i].x - l[i - 1].x, dy = l[i].y - l[i - 1].y;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d > 300)
                    jumps.Add(string.Format("t={0,9:F1} cid={1} dt={2,6:F1}ms dx={3,6:F0} dy={4,6:F0} dist={5,6:F0}  ({6},{7})->({8},{9}) scan={10} cc={11} tip={12}",
                        l[i].t, kv.Key, l[i].t - l[i - 1].t, dx, dy, d, l[i - 1].x, l[i - 1].y, l[i].x, l[i].y, l[i].scan, l[i].cc, l[i].tip));
            }
        }
        jumps.Sort();
        for (int i = 0; i < Math.Min(25, jumps.Count); i++) Console.WriteLine("  " + jumps[i]);
        Console.WriteLine("total saltos>300 no sensor: " + jumps.Count);

        // --- saltos no ponteiro e o HID mais proximo ---
        Console.WriteLine();
        Console.WriteLine("=== SALTOS DO PONTEIRO (>150) COM RELATORIO HID MAIS PROXIMO ===");
        var moves = movs.FindAll(m => m.msg == 512);
        int shown = 0;
        for (int i = 1; i < moves.Count; i++)
        {
            double dx = moves[i].x - moves[i - 1].x, dy = moves[i].y - moves[i - 1].y;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d <= 150) continue;
            var t = moves[i].t;
            HidEv best = null; double bd = 1e9;
            foreach (var e in hids) { double dd = Math.Abs(e.t - t); if (dd < bd) { bd = dd; best = e; } }
            Console.WriteLine(string.Format("  t={0,9:F1} dt={1,6:F1}ms d=({2,6:F0},{3,6:F0}) dist={4,6:F0}  pos=({5},{6})->({7},{8})  | HID dt={9:F1} cid={10} x={11} y={12} cc={13} tip={14}",
                t, t - moves[i - 1].t, dx, dy, d, moves[i - 1].x, moves[i - 1].y, moves[i].x, moves[i].y,
                bd, best != null ? best.cid : -1, best != null ? best.x : -1, best != null ? best.y : -1, best != null ? best.cc : -1, best != null ? best.tip : false));
            if (++shown > 20) break;
        }

        // --- resumo por fase ---
        Console.WriteLine();
        Console.WriteLine("=== RESUMO POR FASE ===");
        for (int p = 0; p < phases.Count; p++)
        {
            double t0 = phases[p].t;
            double t1 = p + 1 < phases.Count ? phases[p + 1].t : 1e12;
            var hm = hids.FindAll(e => e.t >= t0 && e.t < t1);
            var mm = moves.FindAll(m => m.t >= t0 && m.t < t1);
            var dists = new List<double>();
            for (int i = 1; i < mm.Count; i++)
            {
                double dx = mm[i].x - mm[i - 1].x, dy = mm[i].y - mm[i - 1].y;
                dists.Add(Math.Sqrt(dx * dx + dy * dy));
            }
            dists.Sort();
            double p50 = dists.Count > 0 ? dists[dists.Count / 2] : 0;
            double p99 = dists.Count > 0 ? dists[(int)(dists.Count * 0.99)] : 0;
            double mx = dists.Count > 0 ? dists[dists.Count - 1] : 0;
            int cc0 = 0, cc1 = 0, cc2 = 0;
            foreach (var e in hm) { if (e.cc <= 0) cc0++; else if (e.cc == 1) cc1++; else cc2++; }
            Console.WriteLine(string.Format("{0,-10} dur={1,6:F1}s hid={2,4} (cc0={3,3} cc1={4,4} cc2+={5,3})  moves={6,4} p50={7,5:F1} p99={8,6:F1} max={9,6:F1}",
                phases[p].name, t1 - t0, hm.Count, cc0, cc1, cc2, mm.Count, p50, p99, mx));
        }
    }
}
