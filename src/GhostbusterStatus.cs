using System;
using System.IO;
using System.IO.Pipes;
using System.Text;

// ghostbuster-status: control client for Ghostbuster (the daemon is a winexe, no console).
// Usage: ghostbuster-status [status|active|observe|bypass|reload|quit]
static class GhostbusterStatus
{
    const string PipeName = "ghostbuster-ctl";

    static string ConfigPath()
    {
        try
        {
            // the exe lives in ...\Ghostbuster\bin\ -> config is one folder up
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            return Path.GetFullPath(Path.Combine(dir, "..", "config.json"));
        }
        catch { return "config.json"; }
    }

    static int Main(string[] args)
    {
        Lang.PickFromConfig(ConfigPath());
        string cmd = args.Length > 0 ? args[0].TrimStart('-').ToLowerInvariant() : "status";
        if (cmd == "help" || cmd == "?" || cmd == "h")
        {
            Console.WriteLine(Lang.Usage);
            return 0;
        }

        try
        {
            using (var cli = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut))
            {
                cli.Connect(1500);
                var sw = new StreamWriter(cli, new UTF8Encoding(false));
                var sr = new StreamReader(cli, new UTF8Encoding(false));
                sw.AutoFlush = true;
                sw.WriteLine(cmd);
                string resp = sr.ReadLine();
                Console.WriteLine(resp ?? Lang.NoResponse);
                return resp != null && (resp.StartsWith("erro") || resp.StartsWith("error")) ? 2 : 0;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine(Lang.NotRunning(ex.GetType().Name));
            return 1;
        }
    }
}
