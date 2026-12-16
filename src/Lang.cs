using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

// Textos de interface em portugues e ingles.
// Os tokens do log (ok/velocity/jump/...) permanecem em ingles sempre, para serem
// legiveis por maquina; so as frases sao traduzidas.
public static class Lang
{
    public static string Code = "pt";

    static bool En { get { return Code == "en"; } }

    public static string Pick(string setting)
    {
        string s = (setting ?? "auto").Trim().ToLowerInvariant();
        if (s == "en" || s == "pt") Code = s;
        else Code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? "pt" : "en";
        return Code;
    }

    public static string PickFromConfig(string configPath)
    {
        try
        {
            if (File.Exists(configPath))
            {
                string txt = File.ReadAllText(configPath);
                var m = Regex.Match(txt, "\"language\"\\s*:\\s*\"(auto|pt|en)\"");
                if (m.Success) return Pick(m.Groups[1].Value);
            }
        }
        catch { }
        return Pick("auto");
    }

    // ---- estados ----
    public static string ModeActive { get { return En ? "ACTIVE" : "ATIVO"; } }
    public static string ModeObserve { get { return En ? "OBSERVE" : "OBSERVAÇÃO"; } }
    public static string Mode(bool active) { return active ? ModeActive : ModeObserve; }
    // versao ASCII para o log (arquivo UTF-8 sem BOM, lido por varias ferramentas)
    public static string ModeLog(bool active) { return En ? (active ? "ACTIVE" : "OBSERVE") : (active ? "ATIVO" : "OBSERVACAO"); }

    // ---- bandeja ----
    public static string MenuToActive { get { return En ? "Enable BLOCKING" : "Ativar BLOQUEIO"; } }
    public static string MenuToObserve { get { return En ? "Switch to OBSERVE" : "Mudar para OBSERVAÇÃO"; } }
    public static string MenuOpenLog { get { return En ? "Open log" : "Abrir log"; } }
    public static string MenuExit { get { return En ? "Exit" : "Sair"; } }
    public static string Tip(string mode, long total, long wouldDrop, long hid)
    {
        return En
            ? string.Format("{0} | {1} ev / would block {2} | hid {3}", mode, total, wouldDrop, hid)
            : string.Format("{0} | {1} ev / bloquearia {2} | hid {3}", mode, total, wouldDrop, hid);
    }

    // ---- log ----
    public static string Started(object rawInput, object hook, object hotkey, object preparsed, string mode)
    {
        return En
            ? string.Format("start: rawInput={0} hook={1} hotkey={2} preparsed={3} mode={4}", rawInput, hook, hotkey, preparsed, mode)
            : string.Format("inicio: rawInput={0} hook={1} hotkey={2} preparsed={3} modo={4}", rawInput, hook, hotkey, preparsed, mode);
    }
    public static string Ended(long total, long wouldDrop, long anomalies, long hid)
    {
        return En
            ? string.Format("end: total={0} wouldBlock={1} anomalies={2} hidPtp={3}", total, wouldDrop, anomalies, hid)
            : string.Format("fim: total={0} bloquearia={1} anomalias={2} hidPtp={3}", total, wouldDrop, anomalies, hid);
    }
    public static string ModeChanged(string mode)
    {
        return En ? "mode -> " + mode : "modo -> " + mode;
    }
    public static string ConfigLoaded(double minDrop, double maxJump, double vel, int l, int t, int r, int b, double scale, int sensorX, int sensorY)
    {
        return En
            ? string.Format(CultureInfo.InvariantCulture, "config: minDropPx={0:F0} maxJumpPx={1:F0} velMax={2:F0} screen=({3},{4})-({5},{6}) scale={7:F2} sensor=({8},{9})", minDrop, maxJump, vel, l, t, r, b, scale, sensorX, sensorY)
            : string.Format(CultureInfo.InvariantCulture, "config: minDropPx={0:F0} maxJumpPx={1:F0} velMax={2:F0} tela=({3},{4})-({5},{6}) escala={7:F2} sensor=({8},{9})", minDrop, maxJump, vel, l, t, r, b, scale, sensorX, sensorY);
    }
    public static string Summary(string mode, long total, long wouldDrop, long anomalies, long clicks, long hid, long rails, long hard, long inj, long injBig)
    {
        return En
            ? string.Format("-- mode={0} total={1} wouldBlock={2} hidAnomalies={3} clicks={4} hidPtp={5} rails={6} hardJumps={7} injected={8} injectedBig={9}",
                mode, total, wouldDrop, anomalies, clicks, hid, rails, hard, inj, injBig)
            : string.Format("-- modo={0} total={1} seriamBloqueados={2} anomaliasHID={3} cliques={4} hidPtp={5} trilho={6} saltosDuros={7} injetados={8} injGrandes={9}",
                mode, total, wouldDrop, anomalies, clicks, hid, rails, hard, inj, injBig);
    }
    public static string WarnNoPreparsed
    {
        get
        {
            return En
                ? "WARNING: could not get PTP preparsed data; HID decoding disabled"
                : "AVISO: nao obtive preparsed data do PTP; decodificacao HID desativada";
        }
    }
    public static string ConfigError(string msg)
    {
        return En ? "config error: " + msg : "erro config: " + msg;
    }
    public static string Exception(string msg)
    {
        return En ? "EXCEPTION: " + msg : "EXCECAO: " + msg;
    }
    public static string AlreadyRunning
    {
        get { return En ? "Ghostbuster is already running." : "O Ghostbuster ja esta em execucao."; }
    }
    public static string StatusNotRunning
    {
        get { return En ? "Ghostbuster is not running (status.json missing)" : "O Ghostbuster nao esta rodando (status.json ausente)"; }
    }
    public static string UnknownCommand(string cmd)
    {
        return En
            ? "error: unknown command \"" + cmd + "\" (use status|active|observe|reload|quit)"
            : "erro: comando desconhecido \"" + cmd + "\" (use status|active|observe|reload|quit)";
    }

    // ---- tp-status ----
    public static string Usage
    {
        get { return En ? "usage: ghostbuster-status [status|active|observe|bypass|reload|quit]" : "uso: ghostbuster-status [status|active|observe|bypass|reload|quit]"; }
    }
    public static string NotRunning(string why)
    {
        return En
            ? "Ghostbuster is not running or did not answer (" + why + ")."
            : "O Ghostbuster nao esta rodando ou nao respondeu (" + why + ").";
    }
    public static string NoResponse
    {
        get { return En ? "(no response)" : "(sem resposta)"; }
    }
}
