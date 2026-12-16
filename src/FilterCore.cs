using System;

// Pure filter core: no Win32, no allocation, testable offline.
// Time units are milliseconds (double); pointer positions are physical pixels.
public class FilterConfig
{
    public bool Enabled = true;
    public double MaxVelocityPxPerMs = 60.0;   // measured human p99 = 21; noise = 260-515
    public double MinDropPx = 120.0;           // during an anomaly, only drop visible peaks
    public double SensorJumpUnits = 300.0;     // min jump for a RAIL ENTRY to be an anomaly
    public double SensorHardJumpUnits = 1500.0; // impossible jump even off the rail (~5.5 m/s)
    public int ScreenL, ScreenT, ScreenR, ScreenB;   // 0,0,0,0 = no screen check
    public int ScreenMarginPx = 48;                  // tolerance for edge overshoot
    public double PtpActiveWindowMs = 40.0;    // "finger on the touchpad" = recent HID report
    public double AnomalyHoldMs = 60.0;        // suppression window after an anomaly
    public double MaxJumpPx = 500.0;           // big jump even at "low" velocity
    public double MaxJumpWindowMs = 50.0;      // ...if it happens within this window
    public bool BlockClicksDuringAnomaly = true;
    public double ClickBlockMs = 30.0;         // only block a click right after the anomaly
    public int SensorMaxX = 3235;
    public int SensorMaxY = 2346;
}

public struct PtpSample
{
    public double T; public int X, Y, Cid, Cc; public bool Tip;
}

public class FilterCore
{
    public const int R_OK = 0, R_FIRST = 1, R_PTP_IDLE = 2, R_VELOCITY = 3, R_ANOMALY = 4, R_BYPASS = 5, R_JUMP = 6, R_CLICK = 7, R_OFFSCREEN = 10;

    const int NC = 16;   // tracked contact slots (ContactID & 15)

    public FilterConfig Cfg;
    public long Total, Dropped, Anomalies, DroppedClicks, PtpSamples, PtpJumpFlags, PtpSatEnters;
    public int LastReason;
    public double LastDist, LastDt;

    double lastHidT = -1e9, anomalyUntil = -1e9;
    readonly int[] hx = new int[NC], hy = new int[NC];
    readonly bool[] hhas = new bool[NC], hsat = new bool[NC];
    int lastX, lastY; bool hasLast; double lastT;

    public FilterCore(FilterConfig cfg) { Cfg = cfg; }

    public void ResetMotion() { hasLast = false; }

    public bool PtpActive(double t) { return (t - lastHidT) <= Cfg.PtpActiveWindowMs; }

    // Returns true if the sensor sample was classified as an anomaly.
    // Tracking is per ContactID: with two fingers the firmware alternates reports
    // between contacts, and comparing positions of different contacts invents jumps.
    public bool OnPtp(PtpSample s)
    {
        PtpSamples++;
        int i = (s.Cid < 0 ? 0 : s.Cid) & (NC - 1);
        bool anomaly = false;
        bool sat = s.X <= 0 || s.X >= Cfg.SensorMaxX || s.Y <= 0 || s.Y >= Cfg.SensorMaxY;
        double d = -1;
        if (hhas[i])
        {
            double dx = s.X - hx[i], dy = s.Y - hy[i];
            d = Math.Sqrt(dx * dx + dy * dy);
        }

        // Rail entry (sensor saturating at the logical edge) is only an anomaly if it
        // came with a jump: a finger reaching the physical edge enters the rail smoothly.
        if (sat && !hsat[i] && d > Cfg.SensorJumpUnits) { anomaly = true; PtpSatEnters++; }
        // Impossible jump for any finger, anywhere on the surface.
        else if (d > Cfg.SensorHardJumpUnits) { anomaly = true; PtpJumpFlags++; }

        hsat[i] = sat;

        hx[i] = s.X; hy[i] = s.Y; hhas[i] = true;
        lastHidT = s.T;
        if (anomaly) { Anomalies++; anomalyUntil = s.T + Cfg.AnomalyHoldMs; }
        return anomaly;
    }

    // Returns true = let it through; false = block (return 1 in the hook).
    public bool OnMouseMove(double t, int x, int y)
    {
        Total++;
        if (!Cfg.Enabled) { Track(x, y, t); LastReason = R_BYPASS; return true; }
        if (!hasLast) { Track(x, y, t); LastReason = R_FIRST; return true; }

        double dx = x - lastX, dy = y - lastY;
        double d = Math.Sqrt(dx * dx + dy * dy);
        double dt = t - lastT; if (dt < 0.5) dt = 0.5;
        double v = d / dt;
        LastDist = d; LastDt = dt;

        if (!PtpActive(t)) { Track(x, y, t); LastReason = R_PTP_IDLE; return true; } // external mouse untouched
        // Target outside the monitor rectangle: no finger can ask for that, and Windows
        // applies it anyway (the cursor flies to a corner). Applies at any dt.
        if (Cfg.ScreenR > Cfg.ScreenL && (x < Cfg.ScreenL - Cfg.ScreenMarginPx || x > Cfg.ScreenR + Cfg.ScreenMarginPx || y < Cfg.ScreenT - Cfg.ScreenMarginPx || y > Cfg.ScreenB + Cfg.ScreenMarginPx))
        { Drop(); LastReason = R_OFFSCREEN; return false; }
        if (v > Cfg.MaxVelocityPxPerMs) { Drop(); LastReason = R_VELOCITY; return false; }
        if (d > Cfg.MaxJumpPx && dt < Cfg.MaxJumpWindowMs) { Drop(); LastReason = R_JUMP; return false; }
        if (t < anomalyUntil && d > Cfg.MinDropPx) { Drop(); LastReason = R_ANOMALY; return false; }

        Track(x, y, t); LastReason = R_OK; return true;
    }

    void Drop() { Dropped++; }

    public bool OnButton(double t, bool down)
    {
        if (!Cfg.Enabled) return true;
        if (!PtpActive(t)) return true;
        if (down && Cfg.BlockClicksDuringAnomaly && t < anomalyUntil - (Cfg.AnomalyHoldMs - Cfg.ClickBlockMs)) { DroppedClicks++; LastReason = R_CLICK; return false; }
        return true;
    }

    void Track(int x, int y, double t) { lastX = x; lastY = y; lastT = t; hasLast = true; }

    // Pixel-threshold scale factor for the screen resolution.
    // Calibrated at 1920x1080 (diagonal 2202.9) -> 1.0; 4K -> 2.0; clamped to [0.5, 4].
    public static double ScaleForScreen(int w, int h)
    {
        if (w <= 0 || h <= 0) return 1.0;
        double s = Math.Sqrt((double)w * w + (double)h * h) / 2202.9;
        if (s < 0.5) s = 0.5;
        if (s > 4.0) s = 4.0;
        return s;
    }
}
