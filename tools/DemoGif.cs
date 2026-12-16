using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

// demo-gif: renders an animated before/after GIF from a real capture (replay.jsonl).
// Left pane: the cursor as the device asked for it. Right pane: what the filter
// actually applied. Same data the replay test uses - nothing is fabricated.
static class DemoGif
{
    static readonly Regex rT = new Regex("\"t\":([0-9.]+)");
    static readonly Regex rX = new Regex("\"x\":(-?\\d+)");
    static readonly Regex rY = new Regex("\"y\":(-?\\d+)");
    static readonly Regex rMsg = new Regex("\"msg\":(\\d+)");
    static readonly Regex rHex = new Regex("\"hex\":\"([0-9A-F]{24})\"");

    struct Pt { public double T; public float X, Y; }

    const int PW = 320, PH = 180;            // pane size (1920x1080 at 1/6)
    const int W = PW * 2 + 30, H = PH + 56;  // canvas
    static readonly Color Back = Color.FromArgb(255, 11, 16, 24);
    static readonly Color PaneBg = Color.FromArgb(255, 16, 24, 38);
    static readonly Color Border = Color.FromArgb(255, 36, 52, 79);
    static readonly Color TextMain = Color.FromArgb(255, 226, 232, 240);
    static readonly Color TextDim = Color.FromArgb(255, 148, 163, 184);
    static readonly Color RawTrail = Color.FromArgb(190, 248, 113, 113);
    static readonly Color RawDot = Color.FromArgb(255, 239, 68, 68);
    static readonly Color FltTrail = Color.FromArgb(190, 74, 222, 128);
    static readonly Color FltDot = Color.FromArgb(255, 34, 197, 94);

    static void Main(string[] args)
    {
        string path = args.Length > 0 ? args[0] : "replay.jsonl";
        string outPath = args.Length > 1 ? args[1] : "assets/demo.gif";
        int fps = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 12;
        double w0 = args.Length > 3 ? double.Parse(args[3], CultureInfo.InvariantCulture) : -1;
        double w1 = args.Length > 4 ? double.Parse(args[4], CultureInfo.InvariantCulture) : -1;

        var raw = new List<Pt>();
        var flt = new List<Pt>();
        double maxRawJump = 0, maxRawJumpT = 0;
        int blocked = 0;
        int fltBlocksAt = -1;

        var core = new FilterCore(new FilterConfig());
        double rawX = 0, rawY = 0, fltX = 0, fltY = 0;
        int prevX = 0, prevY = 0; bool first = true;
        int fltBlocks = 0;
        var blockTimes = new List<double>();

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
                core.OnPtp(s);
                continue;
            }
            if (!line.Contains("\"src\":\"ll\"")) continue;
            int msg = int.Parse(rMsg.Match(line).Groups[1].Value);
            int x = int.Parse(rX.Match(line).Groups[1].Value);
            int y = int.Parse(rY.Match(line).Groups[1].Value);
            if (msg != 512) continue;

            if (first)
            {
                fltX = x; fltY = y; prevX = x; prevY = y; first = false;
                core.OnMouseMove(t, x, y);
                raw.Add(new Pt { T = t, X = x, Y = y });
                flt.Add(new Pt { T = t, X = x, Y = y });
                continue;
            }
            prevX = x; prevY = y;
            double d = Math.Sqrt((x - rawX) * (x - rawX) + (y - rawY) * (y - rawY));
            if (d > maxRawJump) { maxRawJump = d; maxRawJumpT = t; }
            rawX = x; rawY = y;
            raw.Add(new Pt { T = t, X = x, Y = y });

            // o sistema propoe sempre a posicao absoluta do dedo; se o filtro
            // bloqueia, o cursor fica onde estava e o proximo alvo continua absoluto
            bool pass = core.OnMouseMove(t, x, y);
            if (pass) { fltX = x; fltY = y; }
            else { fltBlocks++; blockTimes.Add(t); if (fltBlocksAt < 0 && fltBlocks > 0) fltBlocksAt = fltBlocks; }
            flt.Add(new Pt { T = t, X = (float)fltX, Y = (float)fltY });
        }

        if (w0 < 0) w0 = Math.Max(0, maxRawJumpT - 5000);
        if (w1 < 0) w1 = Math.Max(w0 + 1000, maxRawJumpT + 5000);

        if (args.Length > 5 && args[5] == "debug")
        {
            for (double tt = w0; tt <= w1; tt += 1000)
            {
                Pt r = LastBefore(raw, tt), q = LastBefore(flt, tt);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "t={0:F0} raw=({1:F0},{2:F0}) flt=({3:F0},{4:F0})", tt, r.X, r.Y, q.X, q.Y));
            }
        }

        int frames = (int)Math.Max(2, Math.Round((w1 - w0) / 1000.0 * fps));
        int delayCs = Math.Max(2, (int)Math.Round(100.0 / fps));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "janela {0:F0}-{1:F0} ms  fps={2}  quadros={3}  maior salto cru={4:F0}px em t={5:F0}  bloqueios={6}",
            w0, w1, fps, frames, maxRawJump, maxRawJumpT, fltBlocks));

        if (outPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            using (var one = RenderFrame((w0 + w1) / 2, w0, raw, flt, blockTimes))
                one.Save(outPath, ImageFormat.Png);
            Console.WriteLine("png: " + Path.GetFullPath(outPath));
            return;
        }

        var bmps = new List<Bitmap>();
        for (int i = 0; i < frames; i++)
        {
            double tf = w0 + (w1 - w0) * i / (frames - 1);
            bmps.Add(RenderFrame(tf, w0, raw, flt, blockTimes));
        }
        SaveGif(bmps, delayCs, outPath);
        foreach (var b in bmps) b.Dispose();
        Console.WriteLine("gif: " + Path.GetFullPath(outPath) + "  " + new FileInfo(outPath).Length / 1024 + " KB");
    }

    static Pt LastBefore(List<Pt> pts, double t)
    {
        Pt last = new Pt(); bool has = false;
        foreach (var p in pts) { if (p.T > t) break; last = p; has = true; }
        if (!has && pts.Count > 0) last = pts[0];
        return last;
    }

    static Bitmap RenderFrame(double tf, double w0, List<Pt> raw, List<Pt> flt, List<double> blockTimes)
    {
        var bmp = new Bitmap(W, H);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            g.Clear(Back);
            using (var big = new Font("Segoe UI", 13f, FontStyle.Bold))
            using (var small = new Font("Segoe UI", 9f))
            using (var tiny = new Font("Segoe UI", 8f))
            {
                int blockedNow = 0;
                foreach (double bt in blockTimes) if (bt <= tf) blockedNow++;

                DrawPane(g, 10, 30, "WITHOUT Ghostbuster", RawTrail, RawDot, raw, tf, TextDim, big);
                DrawPane(g, 20 + PW, 30, "WITH Ghostbuster", FltTrail, FltDot, flt, tf, TextMain, big);

                using (var brush = new SolidBrush(TextDim))
                    g.DrawString(string.Format(CultureInfo.InvariantCulture,
                        "Simulated from a real capture (replay.jsonl) - {0:F1} s  |  blocks so far: {1}",
                        (tf - w0) / 1000.0, blockedNow), tiny, brush, 12, H - 18);
            }
        }
        return bmp;
    }

    static void DrawPane(Graphics g, int ox, int oy, string title, Color trail, Color dot, List<Pt> pts, double tf, Color titleColor, Font titleFont)
    {
        var rect = new Rectangle(ox, oy, PW, PH);
        using (var bg = new SolidBrush(PaneBg)) g.FillRectangle(bg, rect);
        using (var pen = new Pen(Border, 1f)) g.DrawRectangle(pen, rect);

        using (var tb = new SolidBrush(titleColor))
            g.DrawString(title, titleFont, tb, ox + 8, oy - 24);

        var old = g.Clip;
        g.SetClip(rect);
        float sx = PW / 1920f, sy = PH / 1080f;

        var oldSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;   // aliased trails compress far better in GIF
        using (var pen = new Pen(trail, 1.4f))
        {
            pen.LineJoin = LineJoin.Round;
            Pt prev = new Pt(); bool has = false;
            foreach (var p in pts)
            {
                if (p.T > tf) break;
                float px = ox + p.X * sx, py = oy + p.Y * sy;
                if (has) g.DrawLine(pen, ox + prev.X * sx, oy + prev.Y * sy, px, py);
                prev = p; has = true;
            }
        }
        g.SmoothingMode = oldSmooth;

        Pt last = new Pt(); bool hasLast = false;
        foreach (var p in pts) { if (p.T > tf) break; last = p; hasLast = true; }
        if (hasLast)
        {
            float px = ox + last.X * sx, py = oy + last.Y * sy;
            using (var b = new SolidBrush(dot)) g.FillEllipse(b, px - 4, py - 4, 8, 8);
        }
        g.Clip = old;
    }

    // ---- GIF encoding (GDI+ multiframe) + NETSCAPE loop extension ----
    // FrameDelay nao existe em Encoder: e acessado pelo GUID da propriedade do GDI+.
    static readonly Encoder FrameDelayEnc = new Encoder(new Guid("6aedbd6d-3fb5-418a-83a6-7f45229dc872"));

    static void SaveGif(List<Bitmap> frames, int delayCs, string path)
    {
        ImageCodecInfo gif = null;
        foreach (var e in ImageCodecInfo.GetImageEncoders())
            if (e.FormatID == ImageFormat.Gif.Guid) gif = e;

        using (var p0 = new EncoderParameters(2))
        {
            p0.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.MultiFrame);
            p0.Param[1] = new EncoderParameter(FrameDelayEnc, (long)delayCs);
            frames[0].Save(path, gif, p0);

            using (var pn = new EncoderParameters(2))
            {
                pn.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.FrameDimensionTime);
                pn.Param[1] = new EncoderParameter(FrameDelayEnc, (long)delayCs);
                for (int i = 1; i < frames.Count; i++) frames[0].SaveAdd(frames[i], pn);

                pn.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.Flush);
                frames[0].SaveAdd(pn);
            }
        }
        AddLoopExtension(path);
        SetFrameDelays(path, delayCs);
    }

    // Inserts "loop forever" (NETSCAPE2.0) right after the global color table.
    static void AddLoopExtension(string path)
    {
        try
        {
            byte[] b = File.ReadAllBytes(path);
            if (b.Length < 14 || b[0] != (byte)'G' || b[1] != (byte)'I' || b[2] != (byte)'F') return;
            int packed = b[10];
            int gct = (packed & 0x80) != 0 ? 3 * (1 << ((packed & 7) + 1)) : 0;
            int pos = 13 + gct;
            if (pos + 3 <= b.Length && b[pos] == 0x21 && b[pos + 1] == 0xFF && b[pos + 2] == 0x0B) return; // already there
            byte[] ext = { 0x21, 0xFF, 0x0B,
                (byte)'N', (byte)'E', (byte)'T', (byte)'S', (byte)'C', (byte)'A', (byte)'P', (byte)'E', (byte)'2', (byte)'.', (byte)'0',
                0x03, 0x01, 0x00, 0x00, 0x00 };
            var result = new byte[b.Length + ext.Length];
            Array.Copy(b, 0, result, 0, pos);
            Array.Copy(ext, 0, result, pos, ext.Length);
            Array.Copy(b, pos, result, pos + ext.Length, b.Length - pos);
            File.WriteAllBytes(path, result);
        }
        catch { }
    }

    // GDI+ does not always honor the FrameDelay parameter: rewrite the delay of
    // every Graphic Control Extension so playback speed is deterministic.
    static void SetFrameDelays(string path, int delayCs)
    {
        try
        {
            byte[] b = File.ReadAllBytes(path);
            for (int i = 0; i + 5 < b.Length; i++)
            {
                if (b[i] == 0x21 && b[i + 1] == 0xF9 && b[i + 2] == 0x04)
                {
                    b[i + 4] = (byte)(delayCs & 0xFF);
                    b[i + 5] = (byte)((delayCs >> 8) & 0xFF);
                }
            }
            File.WriteAllBytes(path, b);
        }
        catch { }
    }
}
