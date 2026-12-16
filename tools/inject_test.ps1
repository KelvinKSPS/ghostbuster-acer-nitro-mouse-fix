Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Inj {
  [StructLayout(LayoutKind.Sequential)]
  public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
  [StructLayout(LayoutKind.Explicit)]
  public struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; }
  [DllImport("user32.dll", SetLastError=true)] public static extern uint SendInput(uint n, INPUT[] p, int cb);
  public static void Move(int dx, int dy) {
    var a = new INPUT[1]; a[0].type = 0; a[0].mi.dx = dx; a[0].mi.dy = dy; a[0].mi.dwFlags = 0x0001;
    SendInput(1, a, Marshal.SizeOf(typeof(INPUT)));
  }
}
"@
1..6 | ForEach-Object { [Inj]::Move(40, 12); Start-Sleep -Milliseconds 90 }
"Injected 6 relative moves (40,12)"
