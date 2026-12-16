using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// Ghostbuster: casulo Win32 em volta do FilterCore.
// Modo observacao mede o que SERIA bloqueado, sem bloquear nada.
static class Ghostbuster
{
    const string TITLE = "Ghostbuster";
    // portavel: se o exe esta em <raiz>\bin\, a raiz e a pasta de cima
    static readonly string BaseDir = ResolveBaseDir();
    static readonly string LogPath = Path.Combine(BaseDir, "ghostbuster.log");
    static readonly string StatusPath = Path.Combine(BaseDir, "status.json");
    static readonly string ConfigPath = Path.Combine(BaseDir, "config.json");

    static string ResolveBaseDir()
    {
        try
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (string.Equals(Path.GetFileName(dir), "bin", StringComparison.OrdinalIgnoreCase))
                dir = Path.GetDirectoryName(dir);
            return string.IsNullOrEmpty(dir) ? @"C:\Tools\Ghostbuster" : dir;
        }
        catch { return @"C:\Tools\Ghostbuster"; }
    }

    // ---------------- estado ----------------
    static FilterCore core;
    static bool active;              // false = observacao
    static bool cfgModeActive = true;
    static bool running = true;
    static long qpcFreq, qpcStart;
    static IntPtr hwnd, hook;
    static LowLevelMouseProc hookProc;   // enraizado: o hook nativo nao segura a referencia do delegate
    static NotifyIcon tray;
    static ToolStripMenuItem miMode;
    static Icon trayActive, trayObserve, trayCurrent;
    static IntPtr ppData;            // preparsed data do PTP
    static int ptpRetry;             // tentativas de abrir o PTP quando iniciou sem ele
    static byte[] repBuf = new byte[12];

    static double Now() { return (Stopwatch.GetTimestamp() - qpcStart) * 1000.0 / qpcFreq; }

    // ---------------- log assincrono ----------------
    struct Dec { public double t; public int reason, x, y; public double d, dt; public string text; }
    const int LCAP = 4096;
    static readonly Dec[] lring = new Dec[LCAP];
    static long lw, lr;
    static readonly ManualResetEventSlim lsignal = new ManualResetEventSlim(false);
    static volatile bool writerOwnsLog;   // so a thread Writer escreve no arquivo

    static void LogDecision(double t, int reason, int x, int y, double d, double dt)
    {
        long i = Interlocked.Increment(ref lw) - 1;
        if (i - Volatile.Read(ref lr) >= LCAP) return;
        var e = new Dec(); e.t = t; e.reason = reason; e.x = x; e.y = y; e.d = d; e.dt = dt;
        lring[i & (LCAP - 1)] = e;
        lsignal.Set();
    }

    // Linhas de texto (config, modo, avisos) entram na MESMA fila do log para que
    // exista um unico escritor do arquivo. Dois handles em append se sobrescrevem.
    static void LogText(string s)
    {
        long i = Interlocked.Increment(ref lw) - 1;
        if (i - Volatile.Read(ref lr) >= LCAP) return;
        var e = new Dec(); e.text = s;
        lring[i & (LCAP - 1)] = e;
        lsignal.Set();
    }

    static string ReasonName(int r)
    {
        switch (r)
        {
            case FilterCore.R_VELOCITY: return "velocity";
            case FilterCore.R_JUMP: return "jump";
            case FilterCore.R_ANOMALY: return "sensor-anomaly";
            case FilterCore.R_PTP_IDLE: return "ptp-idle";
            case FilterCore.R_BYPASS: return "bypass";
            case FilterCore.R_CLICK: return "click";
            case FilterCore.R_OFFSCREEN: return "offscreen";
            case R_RESYNC: return "resync";
            case R_INJECTED: return "injected";
            default: return "ok";
        }
    }

    static void Writer()
    {
        using (var fs = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 1 << 14))
        using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
        {
            writerOwnsLog = true;
            try
            {
                double lastSummary = 0;
                while (running || Volatile.Read(ref lw) > Volatile.Read(ref lr))
                {
                    try
                    {
                        lsignal.Wait(200);
                        lsignal.Reset();
                        while (Volatile.Read(ref lr) < Volatile.Read(ref lw))
                        {
                            long i = Volatile.Read(ref lr);
                            Dec d = lring[i & (LCAP - 1)];
                            Volatile.Write(ref lr, i + 1);
                            if (d.text != null)
                            {
                                sw.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd HH:mm:ss.fff} {1}",
                                    DateTime.Now, d.text));
                                sw.Flush();
                            }
                            else
                            {
                                sw.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd HH:mm:ss.fff} {1,-16} pos=({2},{3}) d={4:F0} dt={5:F1}",
                                    DateTime.Now, ReasonName(d.reason), d.x, d.y, d.d, d.dt));
                            }
                        }
                        double n = Now();
                        if (n - lastSummary > 5000)
                        {
                            lastSummary = n;
                            sw.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd HH:mm:ss.fff} {1}",
                                DateTime.Now,
                                Lang.Summary(Lang.ModeLog(active), core.Total, core.Dropped, core.Anomalies, core.DroppedClicks,
                                    core.PtpSamples, core.PtpSatEnters, core.PtpJumpFlags, injectedCount, injectedBig)));
                            sw.Flush();
                        }
                    }
                    catch { }
                }
            }
            finally { writerOwnsLog = false; }
        }
    }

    // ---------------- Win32 ----------------
    delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    delegate IntPtr WndProcDel(IntPtr h, uint m, IntPtr w, IntPtr l);

    const int WH_MOUSE_LL = 14, WM_INPUT = 0x00FF, WM_HOTKEY = 0x0312, WM_APP_RELOAD = 0x8001, WM_APP_MODE = 0x8002;
    const string PipeName = "ghostbuster-ctl";
    const int R_RESYNC = 8, R_INJECTED = 9;
    static bool lastBlocked;
    static int lastSeenX, lastSeenY; static bool hasSeen;
    static long injectedCount, injectedBig;
    const uint LLMHF_INJECTED = 1;

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookExW(int id, LowLevelMouseProc cb, IntPtr h, uint tid);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string n);

    [StructLayout(LayoutKind.Sequential)]
    struct WNDCLASSEX
    {
        public uint cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassExW(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint st, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll")] static extern bool GetMessageW(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort up, u; public uint flags; public IntPtr target; }
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint sz);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint cmd, IntPtr buf, ref uint size, uint hdr);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string n, uint a, uint sh, IntPtr sec, uint disp, uint fl, IntPtr t);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pp);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pp);
    [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int rt, ushort up, ushort lc, ushort usage, out uint val, IntPtr pp, byte[] rep, uint len);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, out HIDP_CAPS caps);
    [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int rt, [Out] HIDP_VALUE_CAPS[] caps, ref ushort len, IntPtr pp);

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

    // layout x64 de HIDP_VALUE_CAPS (hidpi.h)
    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_VALUE_CAPS
    {
        public ushort UsagePage;
        public byte ReportID, IsAlias;
        public ushort BitField, LinkCollection, LinkUsage, LinkUsagePage;
        public byte IsRange, IsStringRange, IsDesignatorRange, IsAbsolute, HasNull, Reserved;
        public ushort BitSize, ReportCount;
        public ushort R2a, R2b, R2c, R2d, R2e;
        public uint UnitsExp, Units;
        public int LogicalMin, LogicalMax, PhysicalMin, PhysicalMax;
        public ushort U1, U2, U3, U4, U5, U6, U7, U8;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr p, uint f);
    [StructLayout(LayoutKind.Sequential)] struct SP_DID { public uint cbSize; public Guid g; public uint flags; public IntPtr r; }
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, uint i, ref SP_DID x);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref SP_DID x, IntPtr b, uint bs, out uint req, IntPtr d);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);

    static int hidMaxX, hidMaxY;   // maximo logico do sensor, lido do HID (0 = desconhecido)
    static int hidLogX, hidLogY;   // maximo logico original, apenas para o log

    // Encontra a colecao PTP (HID digitizer / touch pad) de QUALQUER touchpad,
    // nao de um caminho fixo, e le o maximo logico X/Y do descritor.
    static IntPtr OpenPtpForDecode()
    {
        Guid hid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        IntPtr set = SetupDiGetClassDevs(ref hid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set == new IntPtr(-1)) return IntPtr.Zero;
        var did = new SP_DID(); did.cbSize = (uint)Marshal.SizeOf(typeof(SP_DID));
        for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref did); i++)
        {
            uint req; SetupDiGetDeviceInterfaceDetailW(set, ref did, IntPtr.Zero, 0, out req, IntPtr.Zero);
            IntPtr db = Marshal.AllocHGlobal((int)req);
            Marshal.WriteInt32(db, 0, IntPtr.Size == 8 ? 8 : 6);
            uint r2; bool ok = SetupDiGetDeviceInterfaceDetailW(set, ref did, db, req, out r2, IntPtr.Zero);
            string path = ok ? (Marshal.PtrToStringUni(new IntPtr(db.ToInt64() + 4)) ?? "") : "";
            Marshal.FreeHGlobal(db);
            if (path.Length == 0) continue;
            IntPtr h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h == new IntPtr(-1)) continue;
            IntPtr pp;
            if (HidD_GetPreparsedData(h, out pp))
            {
                HIDP_CAPS caps;
                // 0x0D = Digitizers, 0x05 = Touch Pad
                if (HidP_GetCaps(pp, out caps) == 0x00110000 && caps.UsagePage == 0x0D && caps.Usage == 0x05)
                {
                    ReadSensorRange(pp, caps);
                    CloseHandle(h);
                    SetupDiDestroyDeviceInfoList(set);
                    return pp;
                }
                HidD_FreePreparsedData(pp);
            }
            CloseHandle(h);
        }
        SetupDiDestroyDeviceInfoList(set);
        return IntPtr.Zero;
    }

    // Maximo logico de X/Y direto do preparsed data: funciona em qualquer touchpad.
    static void ReadSensorRange(IntPtr pp, HIDP_CAPS caps)
    {
        try
        {
            ushort n = caps.NumberInputValueCaps;
            if (n == 0) return;
            var arr = new HIDP_VALUE_CAPS[n];
            ushort len = n;
            if (HidP_GetValueCaps(0, arr, ref len, pp) != 0x00110000) return;
            for (int i = 0; i < len; i++)
            {
                var v = arr[i];
                if (v.UsagePage != 0x01) continue;
                int usage = v.IsRange != 0 ? -1 : v.U1;
                if (usage == 0x30 && v.LogicalMax > hidMaxX) hidMaxX = v.LogicalMax;
                else if (usage == 0x31 && v.LogicalMax > hidMaxY) hidMaxY = v.LogicalMax;
                else if (v.IsRange != 0 && v.U1 <= 0x30 && v.U2 >= 0x30 && v.LogicalMax > hidMaxX) hidMaxX = v.LogicalMax;
                else if (v.IsRange != 0 && v.U1 <= 0x31 && v.U2 >= 0x31 && v.LogicalMax > hidMaxY) hidMaxY = v.LogicalMax;
            }
            hidLogX = hidMaxX; hidLogY = hidMaxY;
        }
        catch { }
    }

    // ---------------- nucleo ----------------
    static int ReadUsage(ushort page, ushort usage)
    {
        uint v;
        if (HidP_GetUsageValue(0, page, 0, usage, out v, ppData, repBuf, (uint)repBuf.Length) == 0x00110000) return (int)v;
        return -1;
    }

    static IntPtr HookCb(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                int x = Marshal.ReadInt32(lParam, 0);
                int y = Marshal.ReadInt32(lParam, 4);
                int flags = Marshal.ReadInt32(lParam, 12);
                double t = Now();
                double dSeen = 0;
                if (hasSeen) { double ex = x - lastSeenX, ey = y - lastSeenY; dSeen = Math.Sqrt(ex * ex + ey * ey); }
                lastSeenX = x; lastSeenY = y; hasSeen = true;

                if ((flags & LLMHF_INJECTED) != 0)
                {
                    injectedCount++;
                    if (dSeen > 100.0) { injectedBig++; LogDecision(t, R_INJECTED, x, y, dSeen, 0); }
                }
                else
                {
                    if (msg == 0x0200)
                    {
                        bool pass = core.OnMouseMove(t, x, y);
                        double d = core.LastDist, dt = core.LastDt;
                        if (!pass)
                        {
                            LogDecision(t, core.LastReason, x, y, d, dt);
                            lastBlocked = true;
                            if (active) return new IntPtr(1);
                        }
                        else
                        {
                            if (lastBlocked) { LogDecision(t, R_RESYNC, x, y, d, dt); lastBlocked = false; }
                            else if (d > 100.0) LogDecision(t, FilterCore.R_OK, x, y, d, dt);
                        }
                    }
                    else if (msg == 0x0201 || msg == 0x0204 || msg == 0x0207)
                    {
                        bool pass = core.OnButton(t, true);
                        if (!pass)
                        {
                            LogDecision(t, core.LastReason, x, y, 0, 0);
                            if (active) return new IntPtr(1);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // nunca deixar excecao escapar para o callback nativo: derruba o processo
            LogLine("hook: " + ex.GetType().Name + " " + ex.Message);
        }
        return CallNextHookEx(hook, nCode, wParam, lParam);
    }

    static IntPtr rawBuf;
    static WndProcDel wndProc;
    static AutoResetEvent timerEvent;
    static WaitOrTimerCallback timerProc;   // enraizado pelo mesmo motivo do hook
    static int dumpLeft;
    static StreamWriter dumpW;
    static readonly string DumpPath = Path.Combine(BaseDir, "ghostbuster-dump.txt");

    static string Hex(byte[] b, int len)
    {
        var sb = new StringBuilder(len * 2);
        for (int i = 0; i < len; i++) sb.Append(b[i].ToString("X2"));
        return sb.ToString();
    }

    static IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        try { return WndProcInner(h, msg, w, l); }
        catch (Exception ex)
        {
            LogLine("wnd: " + ex.GetType().Name + " " + ex.Message);
            return DefWindowProcW(h, msg, w, l);
        }
    }

    static IntPtr WndProcInner(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == WM_INPUT)
        {
            uint size = 0;
            GetRawInputData(l, 0x10000003, IntPtr.Zero, ref size, 24);
            if (size > 0 && size <= 256)
            {
                uint sz = size;
                if (GetRawInputData(l, 0x10000003, rawBuf, ref sz, 24) != 0xFFFFFFFF)
                {
                    int type = Marshal.ReadInt32(rawBuf, 0);
                    if (type == 2)
                    {
                        int len = Marshal.ReadInt32(rawBuf, 24);
                        int cnt = Marshal.ReadInt32(rawBuf, 28);
                        if (len > 0 && len <= 12 && cnt > 0)
                        {
                            Marshal.Copy(new IntPtr(rawBuf.ToInt64() + 32), repBuf, 0, len);
                            int x = ReadUsage(0x01, 0x30);
                            int y = ReadUsage(0x01, 0x31);
                            if (dumpLeft != 0)
                            {
                                if (dumpLeft > 0) dumpLeft--;
                                if (dumpW != null)
                                {
                                    dumpW.WriteLine(string.Format(CultureInfo.InvariantCulture, "hid t={0:F1} len={1} cnt={2} hex={3} x={4} y={5} cid={6} cc={7}",
                                        Now(), len, cnt, Hex(repBuf, len), x, y, ReadUsage(0x0D, 0x51), ReadUsage(0x0D, 0x54)));
                                    dumpW.Flush();
                                }
                            }
                            if (x >= 0 && y >= 0)
                            {
                                var s = new PtpSample();
                                s.T = Now(); s.X = x; s.Y = y; s.Cid = ReadUsage(0x0D, 0x51); s.Cc = ReadUsage(0x0D, 0x54);
                                core.OnPtp(s);
                            }
                        }
                    }
                }
            }
            return IntPtr.Zero;
        }
        if (msg == WM_APP_MODE)
        {
            SetMode(w.ToInt32() != 0);
            return IntPtr.Zero;
        }
        if (msg == WM_APP_RELOAD)
        {
            LoadConfig();
            UpdateScreenBounds();
            return IntPtr.Zero;
        }
        return DefWindowProcW(h, msg, w, l);
    }

    // ---------------- config ----------------
    static void DefaultConfig(bool overwrite)
    {
        if (!overwrite && File.Exists(ConfigPath)) return;
        File.WriteAllText(ConfigPath, @"{
  ""enabled"": true,
  ""maxVelocityPxPerMs"": 60,
  ""minDropPx"": 120,
  ""sensorJumpUnits"": 300,
  ""sensorHardJumpUnits"": 1500,
  ""ptpActiveWindowMs"": 40,
  ""anomalyHoldMs"": 60,
  ""maxJumpPx"": 500,
  ""maxJumpWindowMs"": 50,
  ""blockClicksDuringAnomaly"": true,
  ""clickBlockMs"": 30,
  ""screenMarginPx"": 48,
  ""sensorMaxX"": 0,
  ""sensorMaxY"": 0,
  ""scaleThresholdsToScreen"": true,
  ""mode"": ""observe"",
  ""language"": ""auto""
}", new UTF8Encoding(false));
    }

    static double Num(string text, string key, double def)    {
        var m = Regex.Match(text, "\"" + key + "\"\\s*:\\s*(-?[0-9.]+)");
        if (!m.Success) return def;
        double v;
        if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
        return def;
    }
    static bool Bool(string text, string key, bool def)
    {
        var m = Regex.Match(text, "\"" + key + "\"\\s*:\\s*(true|false)");
        if (!m.Success) return def;
        return m.Groups[1].Value == "true";
    }

    static void LoadConfig()
    {
        try
        {
            DefaultConfig(false);
            string txt = File.ReadAllText(ConfigPath);
            var c = new FilterConfig();
            c.Enabled = Bool(txt, "enabled", true);
            c.MaxVelocityPxPerMs = Num(txt, "maxVelocityPxPerMs", c.MaxVelocityPxPerMs);
            c.MinDropPx = Num(txt, "minDropPx", c.MinDropPx);
            c.SensorJumpUnits = Num(txt, "sensorJumpUnits", c.SensorJumpUnits);
            c.SensorHardJumpUnits = Num(txt, "sensorHardJumpUnits", c.SensorHardJumpUnits);
            c.PtpActiveWindowMs = Num(txt, "ptpActiveWindowMs", c.PtpActiveWindowMs);
            c.AnomalyHoldMs = Num(txt, "anomalyHoldMs", c.AnomalyHoldMs);
            c.MaxJumpPx = Num(txt, "maxJumpPx", c.MaxJumpPx);
            c.MaxJumpWindowMs = Num(txt, "maxJumpWindowMs", c.MaxJumpWindowMs);
            c.BlockClicksDuringAnomaly = Bool(txt, "blockClicksDuringAnomaly", true);
            c.ClickBlockMs = Num(txt, "clickBlockMs", c.ClickBlockMs);
            c.ScreenMarginPx = (int)Num(txt, "screenMarginPx", c.ScreenMarginPx);
            // 0 = automatico: usa o maximo logico lido do HID
            int sx = (int)Num(txt, "sensorMaxX", 0);
            int sy = (int)Num(txt, "sensorMaxY", 0);
            c.SensorMaxX = sx > 0 ? sx : (hidMaxX > 0 ? hidMaxX : c.SensorMaxX);
            c.SensorMaxY = sy > 0 ? sy : (hidMaxY > 0 ? hidMaxY : c.SensorMaxY);
            core.Cfg = c;
            baseVel = c.MaxVelocityPxPerMs; baseJump = c.MaxJumpPx;
            baseMinDrop = c.MinDropPx; baseMargin = c.ScreenMarginPx;
            scaleToScreen = Bool(txt, "scaleThresholdsToScreen", true);
            cfgModeActive = Regex.IsMatch(txt, "\"mode\"\\s*:\\s*\"active\"", RegexOptions.IgnoreCase);
            Lang.PickFromConfig(ConfigPath);
            UpdateScreenBounds();
            LogLine(Lang.ConfigLoaded(core.Cfg.MinDropPx, core.Cfg.MaxJumpPx, core.Cfg.MaxVelocityPxPerMs,
                core.Cfg.ScreenL, core.Cfg.ScreenT, core.Cfg.ScreenR, core.Cfg.ScreenB,
                appliedScale, core.Cfg.SensorMaxX, core.Cfg.SensorMaxY)
                + " sensorSrc=" + (sx > 0 ? "config" : (hidMaxX > 0 ? "hid" : "default")));
            if (tray != null) UpdateTray();
        }
        catch (Exception ex) { LogLine(Lang.ConfigError(ex.Message)); }
    }

    static void LogLine(string s)
    {
        // enquanto o Writer esta ativo, ele e o unico dono do arquivo
        if (writerOwnsLog) { LogText(s); return; }
        try
        {
            using (var fs = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                sw.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + s);
        }
        catch { }
    }

    // ---------------- bandeja / status ----------------
    static void WriteStatus()
    {
        try
        {
            string js = string.Format(CultureInfo.InvariantCulture,
                "{{\"mode\":\"{0}\",\"total\":{1},\"wouldDrop\":{2},\"anomaliesHID\":{3},\"clicks\":{4},\"ptpSamples\":{5},\"satEnters\":{6},\"hardJumps\":{7},\"injected\":{8},\"injectedBig\":{9},\"uptimeSec\":{10:F0},\"screen\":\"{12},{13},{14},{15}\",\"scale\":{16:F2},\"ts\":\"{11:o}\"}}",
                active ? "active" : "observe", core.Total, core.Dropped, core.Anomalies, core.DroppedClicks, core.PtpSamples, core.PtpSatEnters, core.PtpJumpFlags, injectedCount, injectedBig, Now() / 1000.0, DateTime.Now,
                core.Cfg.ScreenL, core.Cfg.ScreenT, core.Cfg.ScreenR, core.Cfg.ScreenB, appliedScale);
            File.WriteAllText(StatusPath, js, new UTF8Encoding(false));
        }
        catch { }
    }

    static void UpdateTray()
    {
        if (tray == null) return;
        string mode = Lang.Mode(active);
        string txt = Lang.Tip(mode, core.Total, core.Dropped, core.PtpSamples);
        if (txt.Length > 63) txt = txt.Substring(0, 63);
        tray.Text = txt;
        if (miMode != null) miMode.Text = active ? Lang.MenuToObserve : Lang.MenuToActive;
    }

    static void UpdateIcon()
    {
        if (tray == null) return;
        Icon want = active ? trayActive : trayObserve;
        if (want == null || want == trayCurrent) return;
        trayCurrent = want;
        try { tray.Icon = want; } catch { }
    }

    static void Toggle()
    {
        SetMode(!active);
    }

    static void SetMode(bool toActive)
    {
        active = toActive;
        core.ResetMotion();
        LogLine(Lang.ModeChanged(Lang.ModeLog(active)));
        UpdateIcon();
        UpdateTray();
        WriteStatus();
    }

    static string StatusJson()
    {
        return string.Format(CultureInfo.InvariantCulture,
            "{{\"mode\":\"{0}\",\"total\":{1},\"wouldDrop\":{2},\"anomaliesHID\":{3},\"clicks\":{4},\"ptpSamples\":{5},\"satEnters\":{6},\"hardJumps\":{7},\"injected\":{8},\"injectedBig\":{9},\"uptimeSec\":{10:F0},\"screen\":\"{12},{13},{14},{15}\",\"scale\":{16:F2},\"pid\":{11}}}",
            active ? "active" : "observe", core.Total, core.Dropped, core.Anomalies, core.DroppedClicks, core.PtpSamples,
            core.PtpSatEnters, core.PtpJumpFlags, injectedCount, injectedBig, Now() / 1000.0, Process.GetCurrentProcess().Id,
            core.Cfg.ScreenL, core.Cfg.ScreenT, core.Cfg.ScreenR, core.Cfg.ScreenB, appliedScale);
    }

    static void PipeServer()
    {
        while (running)
        {
            try
            {
                using (var srv = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1))
                {
                    srv.WaitForConnection();
                    var sr = new StreamReader(srv);
                    var sw = new StreamWriter(srv);
                    sw.AutoFlush = true;
                    string cmd = (sr.ReadLine() ?? "").Trim().ToLowerInvariant();
                    string resp;
                    switch (cmd)
                    {
                        case "status": resp = StatusJson(); break;
                        case "active": case "on": PostMessageW(hwnd, WM_APP_MODE, new IntPtr(1), IntPtr.Zero); resp = "ok active"; break;
                        case "observe": case "off": case "bypass": PostMessageW(hwnd, WM_APP_MODE, IntPtr.Zero, IntPtr.Zero); resp = "ok observe"; break;
                        case "reload": PostMessageW(hwnd, WM_APP_RELOAD, IntPtr.Zero, IntPtr.Zero); resp = "ok reload"; break;
                        case "quit": case "exit": resp = "ok quit"; sw.WriteLine(resp); PostMessageW(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); continue;
                        default: resp = Lang.UnknownCommand(cmd); break;
                    }
                    sw.WriteLine(resp);
                }
            }
            catch { Thread.Sleep(200); }
        }
    }

    // ---------------- main ----------------
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

    // Limites em px/ms foram calibrados em 1920x1080. Em resolucoes maiores o
    // mesmo gesto percorre mais pixels, entao os limites de PIXEL escalam pela
    // diagonal da tela (tempo em ms nao escala). Em 1920x1080 o fator e 1.0.
    static double screenScale = 1.0, appliedScale = 1.0;
    static bool scaleToScreen = true;
    static double baseVel, baseJump, baseMinDrop;
    static int baseMargin;

    static void UpdateScreenBounds()
    {
        // coords do hook sao em pixels fisicos; com DPI awareness os metrics batem
        int l = GetSystemMetrics(76), t = GetSystemMetrics(77), w = GetSystemMetrics(78), h = GetSystemMetrics(79);
        if (w <= 0 || h <= 0) return;
        if (l != core.Cfg.ScreenL || t != core.Cfg.ScreenT || l + w != core.Cfg.ScreenR || t + h != core.Cfg.ScreenB)
        {
            core.Cfg.ScreenL = l; core.Cfg.ScreenT = t; core.Cfg.ScreenR = l + w; core.Cfg.ScreenB = t + h;
            LogLine(string.Format(CultureInfo.InvariantCulture, "screen -> ({0},{1})-({2},{3})", l, t, l + w, t + h));
        }

        screenScale = FilterCore.ScaleForScreen(w, h);
        appliedScale = scaleToScreen ? screenScale : 1.0;
        core.Cfg.MaxVelocityPxPerMs = baseVel * appliedScale;
        core.Cfg.MaxJumpPx = baseJump * appliedScale;
        core.Cfg.MinDropPx = baseMinDrop * appliedScale;
        core.Cfg.ScreenMarginPx = (int)Math.Round(baseMargin * appliedScale);
    }

    // Gera PNGs (varios tamanhos) e .ico dos dois estados, para revisao visual.
    static void IconTest(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (bool st in new bool[] { true, false })
        {
            string tag = st ? "active" : "observe";
            foreach (int s in new int[] { 16, 20, 24, 32, 48, 64, 128, 256 })
            {
                using (var bmp = IconFactory.Render(s, st))
                    bmp.Save(Path.Combine(dir, string.Format(CultureInfo.InvariantCulture, "icon-{0}-{1}.png", tag, s)), ImageFormat.Png);
            }
            File.WriteAllBytes(Path.Combine(dir, "icon-" + tag + ".ico"), IconFactory.BuildIco(st));
        }
        try { Console.WriteLine("icones gerados em " + dir); } catch { }
    }

    static void Main(string[] args)
    {
        // per-monitor v2: metricas e hook no mesmo espaco fisico, mesmo apos trocar
        // de monitor ou de escala. Sem isso, GetSystemMetrics pode responder no
        // espaco virtual (DPI escalado) enquanto o hook entrega pixels fisicos.
        try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); }
        catch { try { SetProcessDPIAware(); } catch { } }
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
        {
            LogLine(Lang.Exception(e.ExceptionObject == null ? "?" : e.ExceptionObject.ToString()));
        };
        bool statusOnly = false, showConsole = false, startActive = false;
        int duration = 0;
        string iconTestDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--status") statusOnly = true;
            else if (args[i] == "--console") showConsole = true;
            else if (args[i] == "--active") startActive = true;
            else if (args[i] == "--observe") startActive = false;
            else if (args[i] == "--icon-test" && i + 1 < args.Length) iconTestDir = args[++i];
            else if (args[i] == "--duration" && i + 1 < args.Length) int.TryParse(args[++i], out duration);
            else if (args[i] == "--dump" && i + 1 < args.Length) { int.TryParse(args[++i], out dumpLeft); if (dumpLeft == 0) dumpLeft = -1; }
        }

        if (statusOnly)
        {
            if (File.Exists(StatusPath)) Console.WriteLine(File.ReadAllText(StatusPath));
            else Console.WriteLine(Lang.StatusNotRunning);
            return;
        }

        Lang.PickFromConfig(ConfigPath);
        if (iconTestDir != null) { IconTest(iconTestDir); return; }

        bool created;
        using (var mutex = new Mutex(true, "Global\\ghostbuster-singleton", out created))
        {
            if (!created) { MessageBox.Show(Lang.AlreadyRunning, TITLE); return; }

            DefaultConfig(false);
            core = new FilterCore(new FilterConfig());
            ppData = OpenPtpForDecode();   // antes do LoadConfig: define o maximo do sensor
            LoadConfig();
            UpdateScreenBounds();
            active = startActive;
            qpcFreq = Stopwatch.Frequency;
            qpcStart = Stopwatch.GetTimestamp();
            rawBuf = Marshal.AllocHGlobal(512);
            if (dumpLeft != 0)
            {
                dumpW = new StreamWriter(new FileStream(DumpPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
                dumpW.AutoFlush = true;
            }

            if (!showConsole) ShowWindow(GetConsoleWindow(), 0);

            if (ppData == IntPtr.Zero) LogLine(Lang.WarnNoPreparsed);

            // janela message-only
            string cls = "GhostbusterWnd";
            var wc = new WNDCLASSEX();
            wc.cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX));
            wndProc = WndProc;
            wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc);
            wc.hInstance = GetModuleHandleW(null);
            wc.lpszClassName = cls;
            RegisterClassExW(ref wc);
            hwnd = CreateWindowExW(0, cls, TITLE, 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, wc.hInstance, IntPtr.Zero);

            var rid = new RAWINPUTDEVICE[1];
            rid[0] = new RAWINPUTDEVICE { up = 0x0D, u = 0x05, flags = 0x00000100, target = hwnd };
            bool ri = RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));

            hookProc = HookCb;
            hook = SetWindowsHookExW(WH_MOUSE_LL, hookProc, GetModuleHandleW(null), 0);
            bool hk = RegisterHotKey(IntPtr.Zero, 1, 0x0002 | 0x0001 | 0x0004, 0x7B); // Ctrl+Alt+Shift+F12

            tray = new NotifyIcon();
            int isz = SystemInformation.SmallIconSize.Width;
            try
            {
                trayActive = IconFactory.Load(Path.Combine(BaseDir, "ghostbuster-active.ico"), true, isz);
                trayObserve = IconFactory.Load(Path.Combine(BaseDir, "ghostbuster-observe.ico"), false, isz);
            }
            catch { }
            tray.Icon = SystemIcons.Application;
            var menu = new ContextMenuStrip();
            miMode = new ToolStripMenuItem(Lang.MenuToActive, null, delegate { Toggle(); });
            menu.Items.Add(miMode);
            menu.Items.Add(new ToolStripMenuItem(Lang.MenuOpenLog, null, delegate { try { Process.Start("notepad.exe", LogPath); } catch { } }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem(Lang.MenuExit, null, delegate { running = false; PostMessageW(hwnd, 0x0012, IntPtr.Zero, IntPtr.Zero); }));
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            UpdateIcon();
            UpdateTray();

            LogLine(Lang.Started(ri, hook != IntPtr.Zero, hk, ppData != IntPtr.Zero, Lang.ModeLog(active)));

            var wt = new Thread(Writer); wt.IsBackground = true; wt.Start();

            var pt = new Thread(PipeServer); pt.IsBackground = true; pt.Start();

            // timer: status + deteccao de mudanca no config
            double endAt = duration > 0 ? duration * 1000.0 : 0;
            DateTime lastCfg = File.GetLastWriteTimeUtc(ConfigPath);
            double lastStatus = 0;
            timerEvent = new AutoResetEvent(false);
            timerProc = delegate(object state, bool timedOut)
            {
                try
                {
                    double n = Now();
                    // iniciou no logon antes do touchpad aparecer? tenta de novo por ~30 s
                    if (ppData == IntPtr.Zero && ptpRetry < 30)
                    {
                        ptpRetry++;
                        ppData = OpenPtpForDecode();
                        if (ppData != IntPtr.Zero) { LogLine("ptp: preparsed ok (tentativa " + ptpRetry + ")"); LoadConfig(); }
                    }
                    if (n - lastStatus > 2000) { lastStatus = n; UpdateScreenBounds(); WriteStatus(); UpdateTray(); }
                    var cur = File.GetLastWriteTimeUtc(ConfigPath);
                    if (cur != lastCfg) { lastCfg = cur; PostMessageW(hwnd, WM_APP_RELOAD, IntPtr.Zero, IntPtr.Zero); }
                    if (endAt > 0 && n >= endAt) { running = false; PostMessageW(hwnd, 0x0012, IntPtr.Zero, IntPtr.Zero); }
                }
                catch { }
            };
            ThreadPool.RegisterWaitForSingleObject(timerEvent, timerProc, null, 1000, false);

            MSG msg;
            while (GetMessageW(out msg, IntPtr.Zero, 0, 0))
            {
                try
                {
                    if (msg.message == WM_HOTKEY) { Toggle(); continue; }
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
                catch (Exception ex) { LogLine("loop: " + ex.GetType().Name + " " + ex.Message); }
            }

            running = false;
            lsignal.Set();
            wt.Join(3000);
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            UnregisterHotKey(IntPtr.Zero, 1);
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (ppData != IntPtr.Zero) HidD_FreePreparsedData(ppData);
            LogLine(Lang.Ended(core.Total, core.Dropped, core.Anomalies, core.PtpSamples));
            mutex.ReleaseMutex();
        }
    }
}
