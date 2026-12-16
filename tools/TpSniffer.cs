using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// tp-sniffer: captures pointer events (WH_MOUSE_LL) + Raw Input (mouse and HID)
// with a QPC timestamp. No allocation/I-O on the hot path: preallocated ring buffer.
sealed class TpSniffer
{
    // ---------------- Win32 ----------------
    delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData; public uint flags; public uint time; public IntPtr dwExtraInfo; }

    const int WH_MOUSE_LL = 14;
    const int WM_INPUT = 0x00FF;
    const uint LLMHF_INJECTED = 0x1;
    const uint LLMHF_LOWER_IL_INJECTED = 0x2;

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookExW(int id, LowLevelMouseProc cb, IntPtr hMod, uint tid);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int nCode, IntPtr w, IntPtr l);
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
    delegate IntPtr WndProcDel(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassExW(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetMessageW(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint cmd, IntPtr buf, ref uint size, uint hdrSize);

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice; public IntPtr wParam; }
    [StructLayout(LayoutKind.Explicit)]
    struct RAWMOUSE
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public uint ulButtons;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public ushort usButtonData;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
    }

    // ---------------- Ring buffer ----------------
    struct Ev
    {
        public long qpc; public int a, b, c, d; public IntPtr dev; public byte kind; // 0=ll 1=rawmouse 2=rawhid 3=phase
        public int h0, h1, h2; // payload HID (ate 12 bytes)
    }
    static readonly string[] PhaseNames = { "idle_start", "touchpad", "idle_ac" };
    static readonly double[] PhaseAt = { 0, 3, 30 };
    static int phaseIdx;
    static bool usePhases;
    static bool useBeeps;
    static bool pauseAtEnd;

    static int ended;

    static void Beep(int freq, int ms, int times)
    {
        if (!useBeeps) return;
        try { for (int i = 0; i < times; i++) { Console.Beep(freq, ms); Thread.Sleep(80); } } catch { }
    }
    const int CAP = 32768; // potencia de 2
    static readonly Ev[] ring = new Ev[CAP];
    static long wIdx, rIdx;
    static long dropped;
    static readonly ManualResetEventSlim signal = new ManualResetEventSlim(false);
    static volatile bool running = true;

    static long qpcFreq;
    static long qpcStart;

    static double Ms(long qpc) { return (qpc - qpcStart) * 1000.0 / qpcFreq; }

    static void Push(ref Ev e)
    {
        long i = Interlocked.Increment(ref wIdx) - 1;
        if (i - Volatile.Read(ref rIdx) >= CAP) { Interlocked.Increment(ref dropped); return; }
        ring[i & (CAP - 1)] = e;
        if ((i & 0x3F) == 0) signal.Set();
    }

    // ---------------- Hook ----------------
    static LowLevelMouseProc hookProc; // manter referencia viva
    static bool countHookEvents;
    static long llCount, riCount;

    static IntPtr HookCb(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var s = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
            var e = new Ev();
            e.qpc = Stopwatch.GetTimestamp();
            e.kind = 0;
            e.a = (int)wParam.ToInt64();   // WM_MOUSEMOVE / WM_LBUTTONDOWN...
            e.b = s.pt.x; e.c = s.pt.y;
            e.d = (int)s.flags;
            e.dev = s.dwExtraInfo;
            Push(ref e);
            countHookEvents = true;
            Interlocked.Increment(ref llCount);
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    // ---------------- Window / raw input ----------------
    static IntPtr hwnd;
    static WndProcDel wndProc;
    static readonly List<byte[]> hidSamples = new List<byte[]>();
    static int hidSamplesLeft = 40; // amostra os primeiros reports HID recebidos
    static long hidReports;

    static IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == WM_INPUT)
        {
            uint size = 0;
            GetRawInputData(l, 0x10000003 /*RID_INPUT*/, IntPtr.Zero, ref size, (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER)));
            if (size > 0 && size < 4096)
            {
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                uint sz = size;
                uint got = GetRawInputData(l, 0x10000003, buf, ref sz, (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER)));
                if (got != 0xFFFFFFFF)
                {
                    var hdr = (RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(RAWINPUTHEADER));
                    int hdrOff = Marshal.SizeOf(typeof(RAWINPUTHEADER)); // 24 on x64 (not 16!)
                    if (hdr.dwType == 0) // RIM_TYPEMOUSE
                    {
                        var m = (RAWMOUSE)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + hdrOff), typeof(RAWMOUSE));
                        var e = new Ev();
                        e.qpc = Stopwatch.GetTimestamp(); e.kind = 1;
                        e.a = m.usFlags; e.b = m.lLastX; e.c = m.lLastY;
                        e.d = m.usButtonFlags | (m.usButtonData << 16);
                        e.dev = hdr.hDevice;
                        Push(ref e);
                        Interlocked.Increment(ref riCount);
                    }
                    else if (hdr.dwType == 2) // RIM_TYPEHID
                    {
                        Interlocked.Increment(ref hidReports);
                        int p = hdrOff;
                        int dwSizeHid = Marshal.ReadInt32(buf, p);
                        int dwCount = Marshal.ReadInt32(buf, p + 4);
                        if (dwSizeHid > 0 && dwSizeHid <= 12 && dwCount > 0)
                        {
                            var bytes = new byte[12];
                            Marshal.Copy(new IntPtr(buf.ToInt64() + p + 8), bytes, 0, dwSizeHid);
                            var e = new Ev();
                            e.qpc = Stopwatch.GetTimestamp(); e.kind = 2;
                            e.a = dwSizeHid; e.b = dwCount; e.dev = hdr.hDevice;
                            e.h0 = BitConverter.ToInt32(bytes, 0);
                            e.h1 = BitConverter.ToInt32(bytes, 4);
                            e.h2 = BitConverter.ToInt32(bytes, 8);
                            Push(ref e);
                            if (hidSamplesLeft > 0) { lock (hidSamples) { if (hidSamplesLeft-- > 0) hidSamples.Add(bytes); } }
                        }
                    }
                }
                Marshal.FreeHGlobal(buf);
            }
        }
        return DefWindowProcW(h, msg, w, l);
    }
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);

    // ---------------- Writer ----------------
    static void Writer(string path)
    {
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16))
        using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
        {
            sw.WriteLine("{\"meta\":\"tp-sniffer\",\"qpcFreq\":" + qpcFreq + ",\"started\":\"" + DateTime.Now.ToString("o") + "\"}");
            var sb = new StringBuilder(160);
            while (running || Volatile.Read(ref wIdx) > Volatile.Read(ref rIdx))
            {
                signal.Wait(100);
                signal.Reset();
                long n = 0;
                while (Volatile.Read(ref rIdx) < Volatile.Read(ref wIdx))
                {
                    long i = Volatile.Read(ref rIdx);
                    Ev e = ring[i & (CAP - 1)];
                    Volatile.Write(ref rIdx, i + 1);
                    sb.Clear();
                    sb.Append("{\"t\":").Append(Ms(e.qpc).ToString("F4", CultureInfo.InvariantCulture));
                    if (e.kind == 3)
                    {
                        sb.Append(",\"meta\":\"phase\",\"name\":\"").Append(PhaseNames[e.a]).Append("\"}");
                        sw.WriteLine(sb); sw.Flush(); continue;
                    }
                    if (e.kind == 0)
                        sb.Append(",\"src\":\"ll\",\"msg\":").Append(e.a).Append(",\"x\":").Append(e.b).Append(",\"y\":").Append(e.c)
                          .Append(",\"fl\":").Append(e.d);
                    else if (e.kind == 1)
                        sb.Append(",\"src\":\"ri\",\"dev\":\"").Append(e.dev.ToInt64().ToString("X")).Append("\",\"fl\":").Append(e.a)
                          .Append(",\"dx\":").Append(e.b).Append(",\"dy\":").Append(e.c).Append(",\"btn\":").Append(e.d);
                    else
                        sb.Append(",\"src\":\"hid\",\"dev\":\"").Append(e.dev.ToInt64().ToString("X")).Append("\",\"len\":").Append(e.a)
                          .Append(",\"cnt\":").Append(e.b)
                          .Append(",\"hex\":\"").Append(BitConverter.ToString(new byte[] {
                              (byte)e.h0, (byte)(e.h0 >> 8), (byte)(e.h0 >> 16), (byte)(e.h0 >> 24),
                              (byte)e.h1, (byte)(e.h1 >> 8), (byte)(e.h1 >> 16), (byte)(e.h1 >> 24),
                              (byte)e.h2, (byte)(e.h2 >> 8), (byte)(e.h2 >> 16), (byte)(e.h2 >> 24) }).Replace("-", "")).Append('"');
                    sb.Append('}');
                    sw.WriteLine(sb);
                    if (++n % 256 == 0) sw.Flush();
                }
                sw.Flush();
            }
            sw.WriteLine("{\"meta\":\"end\",\"dropped\":" + Interlocked.Read(ref dropped) + ",\"hidReports\":" + Interlocked.Read(ref hidReports) + "}");
        }
    }

    static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        int seconds = 20; string outPath = "capture_baseline.jsonl"; int delay = 0;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--seconds" && i + 1 < args.Length) int.TryParse(args[++i], out seconds);
            else if (args[i] == "--out" && i + 1 < args.Length) outPath = args[++i];
            else if (args[i] == "--delay" && i + 1 < args.Length) int.TryParse(args[++i], out delay);
            else if (args[i] == "--beeps") { useBeeps = true; }
            else if (args[i] == "--pause") { pauseAtEnd = true; }
            else if (args[i] == "--phases") { usePhases = true; seconds = 40; }
        }
        if (delay > 0)
        {
            Console.WriteLine("Preparando... a captura comeca em " + delay + "s");
            for (int i = delay; i > 0; i--) { Console.Write(" " + i + "..."); Thread.Sleep(1000); }
            Console.WriteLine();
        }
        qpcFreq = Stopwatch.Frequency; qpcStart = Stopwatch.GetTimestamp();

        var wt = new Thread(() => Writer(outPath)); wt.IsBackground = true; wt.Start();

        // class + message-only window
        string cls = "TpSnifferWnd_" + Guid.NewGuid().ToString("N");
        var wc = new WNDCLASSEX();
        wc.cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX));
        wndProc = WndProc;
        wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc);
        wc.hInstance = GetModuleHandleW(null);
        wc.lpszClassName = cls;
        if (RegisterClassExW(ref wc) == 0) { Console.WriteLine("RegisterClassEx falhou: " + Marshal.GetLastWin32Error()); return; }
        hwnd = CreateWindowExW(0, cls, "tpsniff", 0, 0, 0, 0, 0, new IntPtr(-3) /*HWND_MESSAGE*/, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) { Console.WriteLine("CreateWindowEx falhou: " + Marshal.GetLastWin32Error()); return; }

        var rid = new RAWINPUTDEVICE[2];
        rid[0] = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = 0x00000100 /*RIDEV_INPUTSINK*/, hwndTarget = hwnd };
        rid[1] = new RAWINPUTDEVICE { usUsagePage = 0x0D, usUsage = 0x05, dwFlags = 0x00000100, hwndTarget = hwnd };
        bool riOk = RegisterRawInputDevices(rid, 2, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
        Console.WriteLine("RegisterRawInputDevices (mouse+digitizer): " + (riOk ? "OK" : "FAIL " + Marshal.GetLastWin32Error()));

        hookProc = HookCb;
        IntPtr hook = SetWindowsHookExW(WH_MOUSE_LL, hookProc, GetModuleHandleW(null), 0);
        Console.WriteLine("WH_MOUSE_LL hook: " + (hook == IntPtr.Zero ? "FAIL " + Marshal.GetLastWin32Error() : "OK"));
        if (hook == IntPtr.Zero) return;

        Console.WriteLine(string.Format("Capturando {0}s -> {1}", seconds, Path.GetFullPath(outPath)));
        if (usePhases)
            Console.WriteLine("Roteiro: 0-3s PARADO | 3-30s dedo no TOUCHPAD | 30-40s PARADO (carregador plugado)");
        else
            Console.WriteLine("Acao: 0-5s mova o dedo normalmente; 5-15s deixe PARADO com o carregador plugado.");
        var sw = Stopwatch.StartNew();
        var sched = new Thread(() =>
        {
            int lastTick = -1;
            while (true)
            {
                double t = sw.Elapsed.TotalSeconds;
                int idx = Volatile.Read(ref phaseIdx);
                if (usePhases && idx < PhaseAt.Length && t >= PhaseAt[idx])
                {
                    var pe = new Ev(); pe.qpc = Stopwatch.GetTimestamp(); pe.kind = 3; pe.a = idx;
                    Push(ref pe);
                    Console.WriteLine("[fase] " + PhaseNames[idx] + " @ " + t.ToString("F1", CultureInfo.InvariantCulture) + "s");
                    switch (idx)
                    {
                        case 0: Beep(1200, 600, 1); break; // longo: comeca (ficar parado)
                        case 1: Beep(1500, 120, 2); break; // 2 curtos: TOUCHPAD
                        case 2: Beep(1500, 120, 3); break; // 3 curtos: parado
                    }
                    Interlocked.Increment(ref phaseIdx);
                    continue;
                }
                int sec = (int)t;
                if (sec != lastTick)
                {
                    lastTick = sec;
                    Console.WriteLine("  t=" + sec + "s  ll=" + Interlocked.Read(ref llCount) + "  ri=" + Interlocked.Read(ref riCount) + "  hid=" + Interlocked.Read(ref hidReports));
                }
                if (t >= seconds) break;
                Thread.Sleep(50);
            }
            Beep(700, 800, 1); // grave longo: terminou
            PostMessageW(hwnd, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero);
        });
        sched.IsBackground = true;
        sched.Start();

        MSG msg;
        while (GetMessageW(out msg, IntPtr.Zero, 0, 0)) { TranslateMessage(ref msg); DispatchMessageW(ref msg); }

        UnhookWindowsHookEx(hook);
        running = false;
        signal.Set();
        wt.Join(5000);

        Console.WriteLine();
        Console.WriteLine("RESUMO: llEvents=" + Interlocked.Read(ref llCount) + "  riEvents=" + Interlocked.Read(ref riCount) + "  hidReports=" + Interlocked.Read(ref hidReports) + "  dropped=" + Interlocked.Read(ref dropped));
        lock (hidSamples)
        {
            Console.WriteLine("HID samples recebidos: " + hidSamples.Count);
            foreach (var b in hidSamples)
                Console.WriteLine("  " + BitConverter.ToString(b));
        }
        if (pauseAtEnd)
        {
            Console.WriteLine();
            Console.WriteLine("Pressione ENTER para fechar esta janela...");
            try { Console.ReadLine(); } catch { }
        }
    }
}
