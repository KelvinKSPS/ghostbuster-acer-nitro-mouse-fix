using System;
using System.Runtime.InteropServices;
using System.Threading;

// Probe: finds out in which coordinate space the mouse hook delivers positions
// under each DPI awareness mode. Moves the cursor to the bottom-right corner and
// compares: screen metrics vs GetCursorPos vs the coordinates seen by the hook.
static class DpiProbe
{
    delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    static HookProc hookProc;   // enraizado
    static IntPtr hook;
    static int maxX, maxY;

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookExW(int id, HookProc cb, IntPtr h, uint tid);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG m, IntPtr h, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandleW(string n);

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; }

    static void MoveAbs(int x, int y)
    {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
        var inp = new INPUT[1];
        inp[0].type = 0;
        inp[0].mi.dx = (int)Math.Round(x * 65535.0 / (w - 1));
        inp[0].mi.dy = (int)Math.Round(y * 65535.0 / (h - 1));
        inp[0].mi.dwFlags = 0x0001 | 0x8000;   // MOVE | ABSOLUTE
        SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
    }

    static IntPtr Cb(int n, IntPtr w, IntPtr l)
    {
        if (n >= 0)
        {
            int x = Marshal.ReadInt32(l, 0), y = Marshal.ReadInt32(l, 4);
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }
        return CallNextHookEx(hook, n, w, l);
    }

    static void Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "sys";
        if (mode == "pmv2")
            Console.WriteLine("pmv2 ok=" + SetProcessDpiAwarenessContext(new IntPtr(-4)));
        else
            Console.WriteLine("sys ok=" + SetProcessDPIAware());

        Console.WriteLine("metrics=" + GetSystemMetrics(0) + "x" + GetSystemMetrics(1) + "  dpi=" + GetDpiForSystem());

        hookProc = Cb;
        hook = SetWindowsHookExW(14, hookProc, GetModuleHandleW(null), 0);
        Console.WriteLine("hook=" + (hook != IntPtr.Zero));

        POINT orig; GetCursorPos(out orig);
        MoveAbs(1919, 1079); Pump(500);
        POINT corner; GetCursorPos(out corner);
        MoveAbs(0, 0); Pump(300);
        MoveAbs(900, 500); Pump(200);

        Console.WriteLine("cursor no canto: (" + corner.x + "," + corner.y + ")");
        Console.WriteLine("hook max:        (" + maxX + "," + maxY + ")");
        UnhookWindowsHookEx(hook);
        SetCursorPos(orig.x, orig.y);
    }

    static void Pump(int ms)
    {
        int end = Environment.TickCount + ms;
        MSG m;
        while (Environment.TickCount < end)
        {
            while (PeekMessageW(out m, IntPtr.Zero, 0, 0, 1))
            {
                TranslateMessage(ref m);
                DispatchMessageW(ref m);
            }
            Thread.Sleep(5);
        }
    }
}
