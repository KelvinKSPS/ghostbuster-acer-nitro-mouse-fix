using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

// Suite de testes do Ghostbuster.
// Roda offline (sem Win32, sem tocar no touchpad): exercita o FilterCore puro,
// o i18n (Lang) e o gerador de icone (IconFactory), e termina com o replay de
// uma captura real. Sai com codigo 1 se qualquer verificacao falhar.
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

    // relatorio HID do touchpad (o que "acorda" o filtro por PtpActiveWindowMs)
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

    // core com limites de velocidade/salto altos: isola a regra sob teste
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

        Section("1. movimento lento normal");
        {
            var f = NewCore();
            int drops = 0;
            for (int i = 0; i < 60; i++)
            {
                double t = 7.0 * (i + 1);
                Hid(f, t, 1000 + i * 3, 1000 + i * 2);   // dedo presente, sensor saudavel
                if (!f.OnMouseMove(t, 1000 + i * 3, 1000 + i * 2)) drops++;
            }
            Check("zero perda em movimento lento", drops == 0 && f.Dropped == 0);
            Eq("reason final = R_OK", FilterCore.R_OK, f.LastReason);
        }

        Section("2. flick humano rapido (17 px/ms)");
        {
            var f = NewSlowCore();
            bool ok = true;
            for (int i = 0; i < 20; i++) if (!f.OnMouseMove(7.0 * (i + 1), 620 + i * 120, 500)) ok = false;
            Check("flick rapido passa", ok && f.Dropped == 0);
        }

        Section("3. regra de velocidade e limite exato");
        {
            var f = Core(delegate(FilterConfig c) { c.MaxJumpPx = 100000; });
            Hid(f, 0, 1000, 1000);
            Check("primeiro movimento passa", f.OnMouseMove(0, 1000, 1000));
            Eq("reason = R_FIRST", FilterCore.R_FIRST, f.LastReason);
            Check("59.5 px/ms passa", f.OnMouseMove(2, 1119, 1000));
            Check("60.0 px/ms (limite) passa", f.OnMouseMove(4, 1239, 1000));
            bool blocked = !f.OnMouseMove(6, 1361, 1000);
            Check("61 px/ms bloqueia", blocked);
            Eq("reason = R_VELOCITY", FilterCore.R_VELOCITY, f.LastReason);
            Eq("contador de bloqueios", 1, f.Dropped);
            Eq("total conta todas as chamadas", 4, f.Total);
        }

        Section("4. regra de salto curto e janela");
        {
            var a = Core(delegate(FilterConfig c) { c.MaxVelocityPxPerMs = 100000; });
            Hid(a, 0, 100, 100); a.OnMouseMove(0, 100, 100);
            Check("500 px em 10 ms (limite) passa", a.OnMouseMove(10, 600, 100));
            Check("502 px em 10 ms bloqueia", !a.OnMouseMove(20, 1102, 100));
            Eq("reason = R_JUMP", FilterCore.R_JUMP, a.LastReason);

            var b = Core(delegate(FilterConfig c) { c.MaxVelocityPxPerMs = 100000; });
            Hid(b, 0, 100, 100); b.OnMouseMove(0, 100, 100);
            Check("700 px em 60 ms passa (fora da janela)", b.OnMouseMove(60, 800, 100) && b.Dropped == 0);
        }

        Section("5. alvo fora da tela e margem de borda");
        {
            var f = NoVelNoJump();   // tambem fixa PtpActiveWindowMs alto
            f.Cfg.ScreenL = 0; f.Cfg.ScreenT = 0; f.Cfg.ScreenR = 1920; f.Cfg.ScreenB = 1080; f.Cfg.ScreenMarginPx = 48;
            Hid(f, 0, 1900, 500); f.OnMouseMove(0, 1900, 500);
            Check("borda direita (1920+48) passa", f.OnMouseMove(10, 1968, 500));
            Check("1 px alem da margem bloqueia", !f.OnMouseMove(20, 1969, 500));
            Eq("reason = R_OFFSCREEN", FilterCore.R_OFFSCREEN, f.LastReason);
            Check("borda inferior (1080+48) passa", f.OnMouseMove(30, 1968, 1128));
            Check("1 px abaixo bloqueia", !f.OnMouseMove(40, 1968, 1129));
            Check("borda esquerda (-48) passa", f.OnMouseMove(50, -48, 500));
            Check("1 px a esquerda bloqueia", !f.OnMouseMove(60, -49, 500));
            Check("borda superior (-48) passa", f.OnMouseMove(70, 500, -48));
            Check("1 px acima bloqueia", !f.OnMouseMove(80, 500, -49));
            Eq("4 bloqueios fora da tela", 4, f.Dropped);
        }

        {
            var f = NoVelNoJump();   // ScreenL..B = 0 -> verificacao desligada
            Hid(f, 0, 100, 100); f.OnMouseMove(0, 100, 100);
            Check("sem retangulo de tela, coordenada absurda passa", f.OnMouseMove(10, 9000, 9000));
        }

        Section("5b. escala dos limites por resolucao da tela");
        {
            Check("1920x1080 = 1.0 (calibracao)", Math.Abs(FilterCore.ScaleForScreen(1920, 1080) - 1.0) < 0.001);
            Check("1280x720 = 2/3", Math.Abs(FilterCore.ScaleForScreen(1280, 720) - 2.0 / 3.0) < 0.001);
            Check("1366x768 ~ 0.711", Math.Abs(FilterCore.ScaleForScreen(1366, 768) - 0.7114) < 0.002);
            Check("2560x1440 = 4/3", Math.Abs(FilterCore.ScaleForScreen(2560, 1440) - 4.0 / 3.0) < 0.001);
            Check("3840x2160 (4K) = 2.0", Math.Abs(FilterCore.ScaleForScreen(3840, 2160) - 2.0) < 0.001);
            Check("7680x4320 (8K) = 4.0 (limite)", Math.Abs(FilterCore.ScaleForScreen(7680, 4320) - 4.0) < 0.001);
            Check("15360x8640 nao passa do limite", FilterCore.ScaleForScreen(15360, 8640) == 4.0);
            Check("320x240 cai no minimo 0.5", FilterCore.ScaleForScreen(320, 240) == 0.5);
            Check("resolucao invalida = 1.0", FilterCore.ScaleForScreen(0, 0) == 1.0);
            Check("limite de velocidade 60 dobra em 4K", Math.Abs(60 * FilterCore.ScaleForScreen(3840, 2160) - 120) < 0.001);
            Check("margem de borda 48 dobra em 4K", Math.Abs(48 * FilterCore.ScaleForScreen(3840, 2160) - 96) < 0.001);
        }

        Section("6. mouse externo (PTP ocioso) nunca e tocado");
        {
            var f = NewCore();
            f.OnMouseMove(0, 100, 100);
            bool a = f.OnMouseMove(7, 3000, 3000);
            bool b = f.OnMouseMove(14, 100, 2100);
            Check("movimento absurdo sem HID passa", a && b && f.Dropped == 0);
            Eq("reason = R_PTP_IDLE", FilterCore.R_PTP_IDLE, f.LastReason);

            Hid(f, 100, 500, 500);
            Check("PtpActive no limite (40 ms)", f.PtpActive(140));
            Check("PtpActive 1 ms depois expira", !f.PtpActive(140.001));
        }

        Section("7. anomalias do sensor (trilhos e salto duro)");
        {
            var f = NewCore();
            Hid(f, 0, 3200, 1000); Hid(f, 7, 3235, 1000);
            Check("entrada suave no trilho ignorada", f.Anomalies == 0 && f.PtpSatEnters == 0);

            var g = NewCore();
            Hid(g, 0, 2934, 1000); Hid(g, 7, 3235, 1000);   // 301 unidades
            Check("entrada no trilho com salto 301 conta", g.Anomalies == 1 && g.PtpSatEnters == 1);

            var h = NewCore();
            Hid(h, 0, 2935, 1000); Hid(h, 7, 3235, 1000);   // exatamente 300
            Check("entrada com salto 300 nao conta", h.Anomalies == 0);

            var i = NewCore();
            Hid(i, 0, 301, 1000); Hid(i, 7, 0, 1000);       // trilho esquerdo, 301
            Check("trilho esquerdo (x=0) detectado", i.Anomalies == 1 && i.PtpSatEnters == 1);

            var j = NewCore();
            Hid(j, 0, 1000, 2000); Hid(j, 7, 1000, 2346);   // trilho inferior, 346
            Check("trilho inferior (y=max) detectado", j.Anomalies == 1 && j.PtpSatEnters == 1);

            var k = NewCore();
            Hid(k, 0, 1000, 1000); Hid(k, 7, 2501, 1000);   // 1501 fora do trilho
            Check("salto duro 1501 detectado", k.Anomalies == 1 && k.PtpJumpFlags == 1 && k.PtpSatEnters == 0);

            var l = NewCore();
            Hid(l, 0, 1000, 1000); Hid(l, 7, 2500, 1000);   // exatamente 1500
            Check("salto duro 1500 nao detectado", l.Anomalies == 0);

            var m = NewCore();
            Hid(m, 0, 2800, 1000); Hid(m, 7, 3235, 1000); Hid(m, 14, 3235, 1000);
            Check("permanencia no trilho conta uma vez", m.Anomalies == 1 && m.PtpSatEnters == 1);
        }

        Section("8. rastreamento por ContactID (dois dedos)");
        {
            var f = NewCore();
            Hid(f, 0, 500, 500, 0);
            Hid(f, 7, 2000, 2000, 1);
            Hid(f, 14, 505, 502, 0);
            Hid(f, 21, 1998, 2003, 1);
            Check("alternancia de contatos nao inventa salto", f.Anomalies == 0 && f.PtpSamples == 4);
            // se o filtro usasse uma unica posicao, 2000,2000 -> 505,502 seria salto duro
        }

        Section("9. janela de supressao e minDropPx");
        {
            var f = NewCore();
            Hid(f, 0, 1000, 1000);
            Hid(f, 10, 1000, 2346);   // anomalia (trilho inferior)
            Hid(f, 65, 1000, 2200);   // mantem o PTP ativo sem nova anomalia
            Eq("anomalia registrada", 1, f.Anomalies);
            f.OnMouseMove(10, 1000, 1000);
            Check("dentro da janela (d=150) bloqueia", !f.OnMouseMove(69, 1150, 1000));
            Eq("reason = R_ANOMALY", FilterCore.R_ANOMALY, f.LastReason);
            Check("fim da janela libera", f.OnMouseMove(70, 1150, 1000));

            var g = NewCore();
            Hid(g, 0, 1000, 1000);
            Hid(g, 10, 1000, 2346);
            g.OnMouseMove(10, 1000, 1000);
            Check("movimento pequeno na janela passa", g.OnMouseMove(20, 1100, 1000) && g.Dropped == 0);

            var h = NewCore();
            Hid(h, 0, 1000, 1000);
            Hid(h, 10, 1000, 2346);
            h.OnMouseMove(10, 1000, 1000);
            Check("d == minDropPx (120) passa", h.OnMouseMove(30, 1120, 1000));
        }

        Section("10. cliques (fantasma, normal e janela)");
        {
            var f = NewCore();
            Hid(f, 0, 1000, 1000);
            Hid(f, 10, 0, 2346);   // anomalia
            Check("clique fantasma bloqueado", !f.OnButton(20, true));
            Eq("clique bloqueado contado", 1, f.DroppedClicks);
            Check("clique no fim de clickBlockMs (30 ms) passa", f.OnButton(40, true));
            Check("clique com PTP ocioso passa", f.OnButton(120, true));

            var g = NewCore(); g.Cfg.BlockClicksDuringAnomaly = false;
            Hid(g, 0, 1000, 1000); Hid(g, 10, 0, 2346);
            Check("bloqueio de clique desligado", g.OnButton(20, true));

            var h = NewCore();
            Hid(h, 0, 1000, 1000); Hid(h, 10, 0, 2346);
            Check("soltar botao nunca e bloqueado", h.OnButton(20, false));

            var i = NewCore();
            Hid(i, 0, 1000, 1000); Hid(i, 10, 0, 2346);
            i.Cfg.Enabled = false;
            Check("clique passa no bypass", i.OnButton(20, true));

            var j = NewCore();
            Hid(j, 0, 1000, 1000);
            Check("clique normal passa", j.OnButton(5, true));
        }

        Section("11. bypass, reset e contadores");
        {
            var f = NewCore(); f.Cfg.Enabled = false;
            Check("bypass deixa tudo passar", f.OnMouseMove(0, 100, 100) && f.OnMouseMove(7, 3000, 3000));
            Eq("reason = R_BYPASS", FilterCore.R_BYPASS, f.LastReason);
            Eq("bypass nao conta bloqueio", 0, f.Dropped);

            var g = Core(delegate(FilterConfig c) { c.MaxVelocityPxPerMs = 100000; c.MaxJumpPx = 100000; c.PtpActiveWindowMs = 100000; });
            Hid(g, 0, 100, 100);
            g.OnMouseMove(0, 100, 100);
            g.OnMouseMove(10, 105, 100);
            Check("LastDist = 5", Math.Abs(g.LastDist - 5.0) < 1e-9);
            Check("LastDt = 10", Math.Abs(g.LastDt - 10.0) < 1e-9);
            g.OnMouseMove(10.1, 110, 100);
            Check("dt minimo = 0.5 ms", Math.Abs(g.LastDt - 0.5) < 1e-9);
            g.ResetMotion();
            Check("reset volta a R_FIRST e passa salto", g.OnMouseMove(11, 5000, 5000) && g.LastReason == FilterCore.R_FIRST);
        }

        Section("12. fuzz: invariantes e determinismo");
        {
            bool ok1, ok2;
            long[] a = FuzzRun(42, out ok1);
            long[] b = FuzzRun(42, out ok2);
            Check("invariantes em 20k movimentos aleatorios", ok1);
            Check("mesma seed = mesmo resultado", ok2 && Same(a, b));
            Console.WriteLine("        total=" + a[0] + " bloqueios=" + a[1] + " anomalias=" + a[2] + " hidPtp=" + a[3]);
        }

        Section("13. i18n (pt/en)");
        {
            LangTests();
        }

        Section("14. icone (ICO multi-tamanho e PNG)");
        {
            IconTests();
        }

        // ---- replay dos dados reais ----
        string path = args.Length > 0 ? args[0] : "replay.jsonl";
        if (File.Exists(path)) Replay(path);
        else Console.WriteLine("\n(aviso: " + path + " nao encontrado; replay ignorado)");

        Console.WriteLine();
        Console.WriteLine(string.Format("RESULTADO: {0} pass, {1} fail", pass, fail));
        Environment.Exit(fail == 0 ? 0 : 1);
    }

    static FilterCore NewCore()
    {
        return new FilterCore(new FilterConfig());
    }

    // HID a 140 Hz + movimento lento, sem anomalias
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

    // Sequencia pseudoaleatoria de HID + movimentos de ponteiro. Verifica as
    // invariantes que o hook pode assumir (contadores coerentes, motivos validos).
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
            Check("en: modo ativo", Lang.ModeActive == "ACTIVE");
            Check("en: modo observacao", Lang.ModeObserve == "OBSERVE");
            Check("en: menu sair", Lang.MenuExit == "Exit");
            Check("en: usage cita ghostbuster-status", Lang.Usage.IndexOf("ghostbuster-status") >= 0);
            Check("en: started", Lang.Started(true, true, true, true, "ACTIVE").StartsWith("start:"));
            Check("en: summary", Lang.Summary("ACTIVE", 1, 2, 3, 4, 5, 6, 7, 8, 9).StartsWith("-- mode="));
            Check("en: config", Lang.ConfigLoaded(1, 2, 3, 4, 5, 6, 7, 1.0, 3235, 2346).IndexOf("screen=") > 0);
            Check("en: erro de comando", Lang.UnknownCommand("x").StartsWith("error:"));
            Check("en: no response", Lang.NoResponse == "(no response)");
            Check("en: nome do app", Lang.AlreadyRunning.IndexOf("Ghostbuster") >= 0);

            Lang.Pick("pt");
            Check("pt: modo ativo", Lang.ModeActive == "ATIVO");
            Check("pt: modo observacao acentuado na UI", Lang.ModeObserve.IndexOf("OBSERVA") == 0 && Lang.ModeObserve.IndexOf('\u00c7') > 0);
            Check("pt: menu sair", Lang.MenuExit == "Sair");
            Check("pt: started", Lang.Started(true, true, true, true, "ATIVO").StartsWith("inicio:"));
            Check("pt: summary", Lang.Summary("ATIVO", 1, 2, 3, 4, 5, 6, 7, 8, 9).StartsWith("-- modo="));
            Check("pt: config", Lang.ConfigLoaded(1, 2, 3, 4, 5, 6, 7, 1.0, 3235, 2346).IndexOf("tela=") > 0);
            Check("pt: erro de comando", Lang.UnknownCommand("x").StartsWith("erro:"));
            Check("pt: no response", Lang.NoResponse == "(sem resposta)");

            Check("log ASCII (en)", IsAscii(Lang.ModeLog(true) + Lang.ModeLog(false) + Lang.Summary("X", 0, 0, 0, 0, 0, 0, 0, 0, 0)));
            Check("log ASCII (pt)", IsAscii(Lang.ModeLog(true) + Lang.ModeLog(false) + Lang.Summary("X", 0, 0, 0, 0, 0, 0, 0, 0, 0)));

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
                Check("config language=auto cai em pt/en", auto == "pt" || auto == "en");
                File.Delete(p);
                Check("config ausente nao quebra", Lang.PickFromConfig(p) == Lang.Code);
            }
            finally { try { if (File.Exists(p)) File.Delete(p); } catch { } }

            Check("Pick auto nunca retorna valor invalido", Lang.Pick("auto") == "pt" || Lang.Pick("auto") == "en");
        }
        finally { Lang.Pick(previous == null ? "auto" : previous); }
    }

    static bool IsAscii(string s)
    {
        for (int i = 0; i < s.Length; i++) if (s[i] > 127) return false;
        return true;
    }

    // ---------------- icone ----------------

    static void IconTests()
    {
        byte[] ico = IconFactory.BuildIco(true);
        Check("ICO: assinatura 0,0,1,0", ico.Length > 100 && ico[0] == 0 && ico[1] == 0 && ico[2] == 1 && ico[3] == 0);
        int count = ico[4] | (ico[5] << 8);
        Eq("ICO: 5 tamanhos", 5, count);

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
            headers &= (BitConverter.ToInt32(ico, (int)off + 8) == want[i] * 2);   // altura XOR + AND
        }
        for (int i = 0; i < count; i++)
            for (int j = i + 1; j < count; j++)
                if (offsets[i] == offsets[j]) unique = false;
        Check("ICO: entradas 16/20/24/32/48 a 32 bpp", entries);
        Check("ICO: BITMAPINFOHEADER valido em cada imagem", headers);
        Check("ICO: offsets distintos", unique);

        using (var bmp = IconFactory.Render(32, true))
        {
            Check("PNG: dimensoes 32x32", bmp.Width == 32 && bmp.Height == 32);
            Check("PNG: canto transparente", bmp.GetPixel(0, 0).A == 0);
            Check("PNG: corpo do fantasma opaco", bmp.GetPixel(16, 12).A > 200);
            Color dot = bmp.GetPixel(25, 25);
            Check("PNG: badge verde no modo ativo", dot.G > 150 && dot.R < 100);
        }
        using (var bmp = IconFactory.Render(32, false))
        {
            Color dot = bmp.GetPixel(25, 25);
            Check("PNG: badge ambar na observacao", dot.R > 200 && dot.G > 100 && dot.B < 90);
        }
        using (var bmp = IconFactory.Render(16, true))
            Check("PNG: 16x16 gera sem erro", bmp.Width == 16 && bmp.Height == 16);

        byte[] icoA = IconFactory.BuildIco(true), icoO = IconFactory.BuildIco(false);
        Check("ICO ativo e observacao tem conteudo diferente", icoA.Length == icoO.Length && !SameBytes(icoA, icoO));
    }

    static bool SameBytes(byte[] a, byte[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // ---------------- replay dos dados reais ----------------

    static readonly Regex rT = new Regex("\"t\":([0-9.]+)");
    static readonly Regex rX = new Regex("\"x\":(-?\\d+)");
    static readonly Regex rY = new Regex("\"y\":(-?\\d+)");
    static readonly Regex rMsg = new Regex("\"msg\":(\\d+)");
    static readonly Regex rHex = new Regex("\"hex\":\"([0-9A-F]{24})\"");

    static void Replay(string path)
    {
        Section("15. REPLAY dos dados reais (" + Path.GetFileName(path) + ")");
        var flt = NewCore();
        int fltDrops = 0;
        double rawMax = 0, fltMax = 0, rawMaxT = 0, fltMaxT = 0;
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

                int tx = (int)Math.Round(fltX + dx), ty = (int)Math.Round(fltY + dy);
                if (flt.OnMouseMove(t, tx, ty))
                {
                    fltX = tx; fltY = ty;
                    if (d > fltMax) { fltMax = d; fltMaxT = t; }
                }
                else fltDrops++;
            }
            else if (msg == 513 || msg == 516)
            {
                flt.OnButton(t, true);
            }
        }

        Console.WriteLine(string.Format("  sem filtro : movimentos={0} bloqueados=0  maior salto aplicado={1:F0}px (t={2:F0})",
            flt.Total, rawMax, rawMaxT));
        Console.WriteLine(string.Format("  COM filtro : movimentos={0} bloqueados={1} ({2:F1}%)  maior salto aplicado={3:F0}px (t={4:F0})",
            flt.Total, fltDrops, 100.0 * fltDrops / Math.Max(1, flt.Total), fltMax, fltMaxT));
        Console.WriteLine(string.Format("  anomalias HID detectadas={0}  cliques bloqueados={1}", flt.Anomalies, flt.DroppedClicks));
        Check("replay: maior salto residual abaixo de 300px (flick humano)", fltMax < 300);
        Check("replay: nao bloqueia movimento normal em massa (< 5%)", fltDrops < flt.Total * 0.05);
    }
}
