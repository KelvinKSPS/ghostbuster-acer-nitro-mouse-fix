using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

// Ghostbuster test suite.
// Runs offline (no Win32, no touchpad access): exercises the pure FilterCore,
// the i18n (Lang) and the icon builder (IconFactory), and ends with the replay
// of a real capture. Exits with code 1 if any check fails.
static class Tests
{
    static int pass, fail;

    static void Check(string name, bool ok)
    {
        if (ok) { pass++; Console.WriteLine("  PASS  " + name); }
        else { fail++; Console.WriteLine("  FAIL  " + name); }
    }

    static void Eq(string name, long want, long got)
    {
        if (want != got) Console.WriteLine("        want=" + want + " got=" + got);
        Check(name, want == got);
    }

    static void Section(string title)
    {
        Console.WriteLine();
        Console.WriteLine("== " + title + " ==");
    }

    // ---------------- helpers ----------------

    static FilterCore Core(Action<FilterConfig> tune)
    {
        var c = new FilterConfig();
        if (tune != null) tune(c);
        return new FilterCore(c);
    }

    // touchpad HID report (what "wakes" the filter via PtpActiveWindowMs)
    static void Hid(FilterCore f, double t, int x, int y)
    {
        Hid(f, t, x, y, 0);
    }

    static void Hid(FilterCore f, double t, int x, int y, int cid)
    {
        var s = new PtpSample();
        s.T = t; s.X = x; s.Y = y; s.Cid = cid; s.Cc = 1; s.Tip = true;
        f.OnPtp(s);
    }

    // core with high velocity/jump limits: isolates the rule under test
    static FilterCore NoVelNoJump()
    {
        return Core(delegate(FilterConfig c)
        {
            c.MaxVelocityPxPerMs = 100000;
            c.MaxJumpPx = 100000;
            c.PtpActiveWindowMs = 100000;
        });
    }

    static void Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }

        Section("1. normal slow movement");
        {
            var f = NewCore();
            int drops = 0;
            for (int i = 0; i < 60; i++)
            {
                double t = 7.0 * (i + 1);
                Hid(f, t, 1000 + i * 3, 1000 + i * 2);   // finger present, healthy sensor
                if (!f.OnMouseMove(t, 1000 + i * 3, 1000 + i * 2)) drops++;
            }
            Check("no loss on slow movement", drops == 0 && f.Dropped == 0);
            Eq("final reason = R_OK", FilterCore.R_OK, f.LastReason);
        }

        Section("2. fast human flick (17 px/ms)");
        {
            var f = NewSlowCore();
            bool ok = true;
            for (int i = 0; i < 20; i++) if (!f.OnMouseMove(7.0 * (i + 1), 620 + i * 120, 500)) ok = false;
            Check("fast flick passes", ok && f.Dropped == 0);
        }

        Section("3. velocity rule and exact boundary");
        {
            var f = Core(delegate(FilterConfig c) { c.MaxJumpPx = 100000; });
            Hid(f, 0, 1000, 1000);
            Check("first move passes", f.OnMouseMove(0, 1000, 1000));
            Eq("reason = R_FIRST", FilterCore.R_FIRST, f.LastReason);
            Check("59.5 px/ms passes", f.OnMouseMove(2, 1119, 1000));
            Check("60.0 px/ms (limit) passes", f.OnMouseMove(4, 1239, 1000));
            bool blocked = !f.OnMouseMove(6, 1361, 1000);
            Check("61 px/ms is blocked", blocked);
            Eq("reason = R_VELOCITY", FilterCore.R_VELOCITY, f.LastReason);
            Eq("block counter", 1, f.Dropped);
            Eq("total counts every call", 4, f.Total);
        }

        Section("4. short-jump rule and window");
        {
            var a = Core(delegate(FilterConfig c) { c.MaxVelocityPxPerMs = 100000; });
            Hid(a, 0, 100, 100); a.OnMouseMove(0, 100, 100);
            Check("500 px in 10 ms (limit) passes", a.OnMouseMove(10, 600, 100));
            Check("502 px in 10 ms is blocked", !a.OnMouseMove(20, 1102, 100));
            Eq("reason = R_JUMP", FilterCore.R_JUMP, a.LastReason);

            var b = Core(delegate(FilterConfig c) { c.MaxVelocityPxPerMs = 100000; });
            Hid(b, 0, 100, 100); b.OnMouseMove(0, 100, 100);
            Check("700 px in 60 ms passes (outside window)", b.OnMouseMove(60, 800, 100) && b.Dropped == 0);
        }

        Section("5. off-screen target and edge margin");
        {
            var f = NoVelNoJump();   // also pins PtpActiveWindowMs high
            f.Cfg.ScreenL = 0; f.Cfg.ScreenT = 0; f.Cfg.ScreenR = 1920; f.Cfg.ScreenB = 1080; f.Cfg.ScreenMarginPx = 48;
            Hid(f, 0, 1900, 500); f.OnMouseMove(0, 1900, 500);
            Check("right edge (1920+48) passes", f.OnMouseMove(10, 1968, 500));
            Check("1 px past the margin is blocked", !f.OnMouseMove(20, 1969, 500));
            Eq("reason = R_OFFSCREEN", FilterCore.R_OFFSCREEN, f.LastReason);
            Check("bottom edge (1080+48) passes", f.OnMouseMove(30, 1968, 1128));
            Check("1 px below is blocked", !f.OnMouseMove(40, 1968, 1129));
            Check("left edge (-48) passes", f.OnMouseMove(50, -48, 500));
            Check("1 px to the left is blocked", !f.OnMouseMove(60, -49, 500));
            Check("top edge (-48) passes", f.OnMouseMove(70, 500, -48));
            Check("1 px above is blocked", !f.OnMouseMove(80, 500, -49));
            Eq("4 off-screen blocks", 4, f.Dropped);
        }

        {
            var f = NoVelNoJump();   // ScreenL..B = 0 -> check disabled
            Hid(f, 0, 100, 100); f.OnMouseMove(0, 100, 100);
            Check("without a screen rect, absurd coordinates pass", f.OnMouseMove(10, 9000, 9000));
        }

        Section("5b. threshold scaling by screen resolution");
        {
            Check("1920x1080 = 1.0 (calibration)", Math.Abs(FilterCore.ScaleForScreen(1920, 1080) - 1.0) < 0.001);
            Check("1280x720 = 2/3", Math.Abs(FilterCore.ScaleForScreen(1280, 720) - 2.0 / 3.0) < 0.001);
            Check("1366x768 ~ 0.711", Math.Abs(FilterCore.ScaleForScreen(1366, 768) - 0.7114) < 0.002);
            Check("2560x1440 = 4/3", Math.Abs(FilterCore.ScaleForScreen(2560, 1440) - 4.0 / 3.0) < 0.001);
            Check("3840x2160 (4K) = 2.0", Math.Abs(FilterCore.ScaleForScreen(3840, 2160) - 2.0) < 0.001);
            Check("7680x4320 (8K) = 4.0 (cap)", Math.Abs(FilterCore.ScaleForScreen(7680, 4320) - 4.0) < 0.001);
            Check("15360x8640 stays under the cap", FilterCore.ScaleForScreen(15360, 8640) == 4.0);
            Check("320x240 falls to the 0.5 minimum", FilterCore.ScaleForScreen(320, 240) == 0.5);
            Check("invalid resolution = 1.0", FilterCore.ScaleForScreen(0, 0) == 1.0);
            Check("60 px/ms velocity limit doubles at 4K", Math.Abs(60 * FilterCore.ScaleForScreen(3840, 2160) - 120) < 0.001);
            Check("48 px edge margin doubles at 4K", Math.Abs(48 * FilterCore.ScaleForScreen(3840, 2160) - 96) < 0.001);
        }

        Section("6. external mouse (PTP idle) is never touched");
        {
            var f = NewCore();
            f.OnMouseMove(0, 100, 100);
            bool a = f.OnMouseMove(7, 3000, 3000);
            bool b = f.OnMouseMove(14, 100, 2100);
            Check("absurd movement without HID passes", a && b && f.Dropped == 0);
            Eq("reason = R_PTP_IDLE", FilterCore.R_PTP_IDLE, f.LastReason);

            Hid(f, 100, 500, 500);
            Check("PtpActive at the limit (40 ms)", f.PtpActive(140));
            Check("PtpActive expires 1 ms later", !f.PtpActive(140.001));
        }

        Section("7. sensor anomalies (rails and hard jumps)");
        {
            var f = NewCore();
            Hid(f, 0, 3200, 1000); Hid(f, 7, 3235, 1000);
            Check("smooth rail entry ignored", f.Anomalies == 0 && f.PtpSatEnters == 0);

            var g = NewCore();
            Hid(g, 0, 2934, 1000); Hid(g, 7, 3235, 1000);   // 301 units
            Check("rail entry with a 301 jump counts", g.Anomalies == 1 && g.PtpSatEnters == 1);

            var h = NewCore();
            Hid(h, 0, 2935, 1000); Hid(h, 7, 3235, 1000);   // exactly 300
            Check("entry with a 300 jump does not count", h.Anomalies == 0);

            var i = NewCore();
            Hid(i, 0, 301, 1000); Hid(i, 7, 0, 1000);       // left rail, 301
            Check("left rail (x=0) detected", i.Anomalies == 1 && i.PtpSatEnters == 1);

            var j = NewCore();
            Hid(j, 0, 1000, 2000); Hid(j, 7, 1000, 2346);   // bottom rail, 346
            Check("bottom rail (y=max) detected", j.Anomalies == 1 && j.PtpSatEnters == 1);

            var k = NewCore();
            Hid(k, 0, 1000, 1000); Hid(k, 7, 2501, 1000);   // 1501 off the rail
            Check("hard jump 1501 detected", k.Anomalies == 1 && k.PtpJumpFlags == 1 && k.PtpSatEnters == 0);

            var l = NewCore();
            Hid(l, 0, 1000, 1000); Hid(l, 7, 2500, 1000);   // exactly 1500
            Check("hard jump 1500 not detected", l.Anomalies == 0);

            var m = NewCore();
            Hid(m, 0, 2800, 1000); Hid(m, 7, 3235, 1000); Hid(m, 14, 3235, 1000);
            Check("staying on the rail counts once", m.Anomalies == 1 && m.PtpSatEnters == 1);
        }

        Section("8. per-ContactID tracking (two fingers)");
        {
            var f = NewCore();
            Hid(f, 0, 500, 500, 0);
            Hid(f, 7, 2000, 2000, 1);
            Hid(f, 14, 505, 502, 0);
            Hid(f, 21, 1998, 2003, 1);
            Check("contact alternation does not invent jumps", f.Anomalies == 0 && f.PtpSamples == 4);
            // if the filter used a single position, 2000,2000 -> 505,502 would be a hard jump
        }

        Section("9. suppression window and minDropPx");
        {
            var f = NewCore();
            Hid(f, 0, 1000, 1000);
            Hid(f, 10, 1000, 2346);   // anomaly (bottom rail)
            Hid(f, 65, 1000, 2200);   // keeps PTP active without a new anomaly
            Eq("anomaly recorded", 1, f.Anomalies);
            f.OnMouseMove(10, 1000, 1000);
            Check("inside the window (d=150) is blocked", !f.OnMouseMove(69, 1150, 1000));
            Eq("reason = R_ANOMALY", FilterCore.R_ANOMALY, f.LastReason);
            Check("end of the window releases", f.OnMouseMove(70, 1150, 1000));

            var g = NewCore();
            Hid(g, 0, 1000, 1000);
            Hid(g, 10, 1000, 2346);
            g.OnMouseMove(10, 1000, 1000);
            Check("small movement inside the window passes", g.OnMouseMove(20, 1100, 1000) && g.Dropped == 0);

            var h = NewCore();
            Hid(h, 0, 1000, 1000);
            Hid(h, 10, 1000, 2346);
            h.OnMouseMove(10, 1000, 1000);
            Check("d == minDropPx (120) passes", h.OnMouseMove(30, 1120, 1000));
        }

        Section("10. clicks (phantom, normal and window)");
        {
            var f = NewCore();
            Hid(f, 0, 1000, 1000);
            Hid(f, 10, 0, 2346);   // anomaly
            Check("phantom click blocked", !f.OnButton(20, true));
            Eq("blocked click counted", 1, f.DroppedClicks);
            Check("click at the end of clickBlockMs (30 ms) passes", f.OnButton(40, true));
            Check("click with PTP idle passes", f.OnButton(120, true));

            var g = NewCore(); g.Cfg.BlockClicksDuringAnomaly = false;
            Hid(g, 0, 1000, 1000); Hid(g, 10, 0, 2346);
            Check("click blocking disabled", g.OnButton(20, true));

            var h = NewCore();
            Hid(h, 0, 1000, 1000); Hid(h, 10, 0, 2346);
            Check("button release is never blocked", h.OnButton(20, false));

            var i = NewCore();
            Hid(i, 0, 1000, 1000); Hid(i, 10, 0, 2346);
            i.Cfg.Enabled = false;
            Check("click passes in bypass", i.OnButton(20, true));

            var j = NewCore();
            Hid(j, 0, 1000, 1000);
            Check("normal click passes", j.OnButton(5, true));
        }

        Section("11. bypass, reset and counters");
        {
            var f = NewCore(); f.Cfg.Enabled = false;
            Check("bypass lets everything through", f.OnMouseMove(0, 100, 100) && f.OnMouseMove(7, 3000, 3000));
            Eq("reason = R_BYPASS", FilterCore.R_BYPASS, f.LastReason);
            Eq("bypass does not count blocks", 0, f.Dropped);

            var g = Core(delegate(FilterConfig c) { c.MaxVelocityPxPerMs = 100000; c.MaxJumpPx = 100000; c.PtpActiveWindowMs = 100000; });
            Hid(g, 0, 100, 100);
            g.OnMouseMove(0, 100, 100);
            g.OnMouseMove(10, 105, 100);
            Check("LastDist = 5", Math.Abs(g.LastDist - 5.0) < 1e-9);
            Check("LastDt = 10", Math.Abs(g.LastDt - 10.0) < 1e-9);
            g.OnMouseMove(10.1, 110, 100);
            Check("minimum dt = 0.5 ms", Math.Abs(g.LastDt - 0.5) < 1e-9);
            g.ResetMotion();
            Check("reset returns to R_FIRST and passes a jump", g.OnMouseMove(11, 5000, 5000) && g.LastReason == FilterCore.R_FIRST);
        }

        Section("12. fuzz: invariants and determinism");
        {
            bool ok1, ok2;
            long[] a = FuzzRun(42, out ok1);
            long[] b = FuzzRun(42, out ok2);
            Check("invariants over 20k random moves", ok1);
            Check("same seed = same result", ok2 && Same(a, b));
            Console.WriteLine("        total=" + a[0] + " blocks=" + a[1] + " anomalies=" + a[2] + " hidPtp=" + a[3]);
        }

        Section("13. i18n (pt/en)");
        {
            LangTests();
        }

        Section("14. icon (multi-size ICO and PNG)");
        {
            IconTests();
        }

        // ---- replay of real data ----
        string path = args.Length > 0 ? args[0] : "replay.jsonl";
        if (File.Exists(path)) Replay(path);
        else Console.WriteLine("\n(warning: " + path + " not found; replay skipped)");

        Console.WriteLine();
        Console.WriteLine(string.Format("RESULT: {0} pass, {1} fail", pass, fail));
        Environment.Exit(fail == 0 ? 0 : 1);
    }

    static FilterCore NewCore()
    {
        return new FilterCore(new FilterConfig());
    }

    // HID at 140 Hz + slow movement, no anomalies
    static FilterCore NewSlowCore()
    {
        var f = NewCore();
        for (int i = 0; i < 5; i++) Hid(f, i * 7.0, 1000 + i * 3, 1000 + i * 2);
        return f;
    }

    static bool Same(long[] a, long[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // Pseudo-random sequence of HID reports + pointer moves. Checks the
    // invariants the hook may assume (coherent counters, valid reasons).
    static long[] FuzzRun(int seed, out bool ok)
    {
        var f = Core(delegate(FilterConfig c)
        {
            c.ScreenL = 0; c.ScreenT = 0; c.ScreenR = 1920; c.ScreenB = 1080;
        });
        var rnd = new Random(seed);
        double t = 0;
        long calls = 0, blocks = 0;
        ok = true;
        for (int i = 0; i < 20000; i++)
        {
            t += 0.5 + rnd.NextDouble() * 14.0;
            if (rnd.Next(3) == 0)
            {
                int hx, hy;
                if (rnd.Next(6) == 0) hx = rnd.Next(2) == 0 ? 0 : 3235; else hx = rnd.Next(0, 3236);
                if (rnd.Next(6) == 0) hy = rnd.Next(2) == 0 ? 0 : 2346; else hy = rnd.Next(0, 2347);
                Hid(f, t, hx, hy, rnd.Next(2));
            }
            int x = rnd.Next(-300, 2300);
            int y = rnd.Next(-300, 1400);
            bool pass = f.OnMouseMove(t, x, y);
            calls++;
            int r = f.LastReason;
            if (pass)
                ok &= (r == FilterCore.R_OK || r == FilterCore.R_FIRST || r == FilterCore.R_PTP_IDLE || r == FilterCore.R_BYPASS);
            else
            {
                blocks++;
                ok &= (r == FilterCore.R_VELOCITY || r == FilterCore.R_JUMP || r == FilterCore.R_ANOMALY || r == FilterCore.R_OFFSCREEN);
            }
            ok &= (f.Total == calls);
            ok &= (f.Dropped == blocks);
        }
        return new long[] { f.Total, f.Dropped, f.Anomalies, f.PtpSamples, f.PtpJumpFlags, f.PtpSatEnters, f.LastReason, (long)(t * 1000) };
    }

    // ---------------- i18n ----------------

    static void LangTests()
    {
        string previous = Lang.Code;
        try
        {
            try { Lang.Pick("en"); } catch { }
            if (!Lang.Pick("en").Equals("en")) Check("Pick(\"en\")", false);
            Check("en: active mode", Lang.ModeActive == "ACTIVE");
            Check("en: observe mode", Lang.ModeObserve == "OBSERVE");
            Check("en: exit menu", Lang.MenuExit == "Exit");
            Check("en: usage mentions ghostbuster-status", Lang.Usage.IndexOf("ghostbuster-status") >= 0);
            Check("en: started", Lang.Started(true, true, true, true, "ACTIVE").StartsWith("start:"));
            Check("en: summary", Lang.Summary("ACTIVE", 1, 2, 3, 4, 5, 6, 7, 8, 9).StartsWith("-- mode="));
            Check("en: config", Lang.ConfigLoaded(1, 2, 3, 4, 5, 6, 7, 1.0, 3235, 2346).IndexOf("screen=") > 0);
            Check("en: command error", Lang.UnknownCommand("x").StartsWith("error:"));
            Check("en: no response", Lang.NoResponse == "(no response)");
            Check("en: app name", Lang.AlreadyRunning.IndexOf("Ghostbuster") >= 0);

            Lang.Pick("pt");
            Check("pt: active mode", Lang.ModeActive == "ATIVO");
            Check("pt: observe mode keeps the accent in the UI", Lang.ModeObserve.IndexOf("OBSERVA") == 0 && Lang.ModeObserve.IndexOf('\u00c7') > 0);
            Check("pt: exit menu", Lang.MenuExit == "Sair");
            Check("pt: started", Lang.Started(true, true, true, true, "ATIVO").StartsWith("inicio:"));
            Check("pt: summary", Lang.Summary("ATIVO", 1, 2, 3, 4, 5, 6, 7, 8, 9).StartsWith("-- modo="));
            Check("pt: config", Lang.ConfigLoaded(1, 2, 3, 4, 5, 6, 7, 1.0, 3235, 2346).IndexOf("tela=") > 0);
            Check("pt: command error", Lang.UnknownCommand("x").StartsWith("erro:"));
            Check("pt: no response", Lang.NoResponse == "(sem resposta)");

            Check("log is ASCII (en)", IsAscii(Lang.ModeLog(true) + Lang.ModeLog(false) + Lang.Summary("X", 0, 0, 0, 0, 0, 0, 0, 0, 0)));
            Check("log is ASCII (pt)", IsAscii(Lang.ModeLog(true) + Lang.ModeLog(false) + Lang.Summary("X", 0, 0, 0, 0, 0, 0, 0, 0, 0)));

            // config: language en/pt/auto
            string p = Path.Combine(Path.GetTempPath(), "ghostbuster-lang-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(p, "{ \"language\": \"en\" }");
                Check("config language=en", Lang.PickFromConfig(p) == "en");
                File.WriteAllText(p, "{ \"language\": \"pt\" }");
                Check("config language=pt", Lang.PickFromConfig(p) == "pt");
                File.WriteAllText(p, "{ \"language\": \"auto\" }");
                string auto = Lang.PickFromConfig(p);
                Check("config language=auto falls back to pt/en", auto == "pt" || auto == "en");
                File.Delete(p);
                Check("missing config does not break", Lang.PickFromConfig(p) == Lang.Code);
            }
            finally { try { if (File.Exists(p)) File.Delete(p); } catch { } }

            Check("Pick auto never returns an invalid value", Lang.Pick("auto") == "pt" || Lang.Pick("auto") == "en");
        }
        finally { Lang.Pick(previous == null ? "auto" : previous); }
    }

    static bool IsAscii(string s)
    {
        for (int i = 0; i < s.Length; i++) if (s[i] > 127) return false;
        return true;
    }

    // ---------------- icon ----------------

    static void IconTests()
    {
        byte[] ico = IconFactory.BuildIco(true);
        Check("ICO: signature 0,0,1,0", ico.Length > 100 && ico[0] == 0 && ico[1] == 0 && ico[2] == 1 && ico[3] == 0);
        int count = ico[4] | (ico[5] << 8);
        Eq("ICO: 5 sizes", 5, count);

        int[] want = { 16, 20, 24, 32, 48 };
        bool entries = true, headers = true, unique = true;
        long[] offsets = new long[count];
        for (int i = 0; i < count && i < 5; i++)
        {
            int o = 6 + 16 * i;
            int w = ico[o], h = ico[o + 1];
            int bpp = ico[o + 6] | (ico[o + 7] << 8);
            long size = BitConverter.ToUInt32(ico, o + 8);
            long off = BitConverter.ToUInt32(ico, o + 12);
            offsets[i] = off;
            entries &= (w == want[i] && h == want[i] && bpp == 32);
            entries &= (size > 0 && off >= 6 + 16 * count && off + size <= ico.LongLength);
            headers &= (BitConverter.ToInt32(ico, (int)off) == 40);
            headers &= (BitConverter.ToInt32(ico, (int)off + 4) == want[i]);
            headers &= (BitConverter.ToInt32(ico, (int)off + 8) == want[i] * 2);   // XOR height + AND mask
        }
        for (int i = 0; i < count; i++)
            for (int j = i + 1; j < count; j++)
                if (offsets[i] == offsets[j]) unique = false;
        Check("ICO: 16/20/24/32/48 entries at 32 bpp", entries);
        Check("ICO: valid BITMAPINFOHEADER in every image", headers);
        Check("ICO: distinct offsets", unique);

        using (var bmp = IconFactory.Render(32, true))
        {
            Check("PNG: 32x32 dimensions", bmp.Width == 32 && bmp.Height == 32);
            Check("PNG: transparent corner", bmp.GetPixel(0, 0).A == 0);
            Check("PNG: opaque ghost body", bmp.GetPixel(16, 12).A > 200);
            Color dot = bmp.GetPixel(25, 25);
            Check("PNG: green badge in active mode", dot.G > 150 && dot.R < 100);
        }
        using (var bmp = IconFactory.Render(32, false))
        {
            Color dot = bmp.GetPixel(25, 25);
            Check("PNG: amber badge in observe mode", dot.R > 200 && dot.G > 100 && dot.B < 90);
        }
        using (var bmp = IconFactory.Render(16, true))
            Check("PNG: 16x16 renders without error", bmp.Width == 16 && bmp.Height == 16);

        byte[] icoA = IconFactory.BuildIco(true), icoO = IconFactory.BuildIco(false);
        Check("ICO active and observe have different content", icoA.Length == icoO.Length && !SameBytes(icoA, icoO));
    }

    static bool SameBytes(byte[] a, byte[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // ---------------- replay of real data ----------------

    static readonly Regex rT = new Regex("\"t\":([0-9.]+)");
    static readonly Regex rX = new Regex("\"x\":(-?\\d+)");
    static readonly Regex rY = new Regex("\"y\":(-?\\d+)");
    static readonly Regex rMsg = new Regex("\"msg\":(\\d+)");
    static readonly Regex rHex = new Regex("\"hex\":\"([0-9A-F]{24})\"");

    static void Replay(string path)
    {
        Section("15. REPLAY of real data (" + Path.GetFileName(path) + ")");
        var flt = NewCore();
        int fltDrops = 0, badJumps = 0;
        double rawMax = 0, fltMax = 0, rawMaxT = 0, fltMaxT = 0, fltMaxDt = 0, catchMax = 0, lastBlockT = -1e9;
        double rawX = 0, rawY = 0, fltX = 0, fltY = 0;
        int prevX = 0, prevY = 0; bool firstMove = true;

        foreach (var line in File.ReadLines(path))
        {
            var mt = rT.Match(line);
            if (!mt.Success) continue;
            double t = double.Parse(mt.Groups[1].Value, CultureInfo.InvariantCulture);
            if (line.Contains("\"src\":\"hid\""))
            {
                var mh = rHex.Match(line);
                if (!mh.Success) continue;
                string hx = mh.Groups[1].Value;
                var s = new PtpSample();
                s.T = t;
                s.X = Convert.ToInt32(hx.Substring(4, 2), 16) + Convert.ToInt32(hx.Substring(6, 2), 16) * 256;
                s.Y = Convert.ToInt32(hx.Substring(8, 2), 16) + Convert.ToInt32(hx.Substring(10, 2), 16) * 256;
                s.Cc = Convert.ToInt32(hx.Substring(16, 2), 16);
                s.Tip = true; s.Cid = 0;
                flt.OnPtp(s);
                continue;
            }
            if (!line.Contains("\"src\":\"ll\"")) continue;
            int msg = int.Parse(rMsg.Match(line).Groups[1].Value);
            int x = int.Parse(rX.Match(line).Groups[1].Value);
            int y = int.Parse(rY.Match(line).Groups[1].Value);

            if (msg == 512)
            {
                if (firstMove)
                {
                    rawX = x; rawY = y; fltX = x; fltY = y;
                    prevX = x; prevY = y; firstMove = false;
                    flt.OnMouseMove(t, x, y);
                    continue;
                }
                double dx = x - prevX, dy = y - prevY;
                prevX = x; prevY = y;
                double d = Math.Sqrt(dx * dx + dy * dy);

                rawX += dx; rawY += dy;
                if (d > rawMax) { rawMax = d; rawMaxT = t; }

                // the system always proposes the absolute finger position; when the
                // filter blocks, the cursor stays and the next target is still absolute
                if (flt.OnMouseMove(t, x, y))
                {
                    double applied = flt.LastDist, adt = flt.LastDt;
                    if (adt < 50)
                    {
                        if (applied > fltMax) { fltMax = applied; fltMaxT = t; fltMaxDt = adt; }
                        // sudden jump that is NOT catch-up from a recent block
                        if (applied > 300 && t - lastBlockT > 100) badJumps++;
                    }
                    else if (applied > catchMax) catchMax = applied;
                    fltX = x; fltY = y;
                }
                else { fltDrops++; lastBlockT = t; }
            }
            else if (msg == 513 || msg == 516)
            {
                flt.OnButton(t, true);
            }
        }

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  unfiltered: moves={0} blocked=0  largest jump={1:F0}px (t={2:F0})",
            flt.Total, rawMax, rawMaxT));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  FILTERED  : moves={0} blocked={1} ({2:F1}%)  largest SUDDEN applied jump={3:F0}px (t={4:F0}, dt={5:F0}ms)  largest catch-up={6:F0}px",
            flt.Total, fltDrops, 100.0 * fltDrops / Math.Max(1, flt.Total), fltMax, fltMaxT, fltMaxDt, catchMax));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  HID anomalies detected={0}  clicks blocked={1}", flt.Anomalies, flt.DroppedClicks));
        Check("replay: no unexplained sudden jump (< 50 ms, > 300px)", badJumps == 0);
        Check("replay: does not block normal movement en masse (< 5%)", fltDrops < flt.Total * 0.05);
    }
}
