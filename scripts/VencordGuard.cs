// Keeps Vencord injected into Discord PTB. Every PTB update installs a fresh app-x.y.z folder with a stock
// app.asar, which drops the Vencord loader. This runs in the background, notices that, and re-injects.
// Build: C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /out:VencordGuard.exe VencordGuard.cs
// Args: --once (single check, no waiting), --root <dir> (DiscordPTB folder, for testing)
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

internal static class VencordGuard
{
    private const string Patcher = @"D:\Projects\Vencord\dist\patcher.js";
    // asar archive containing index.js = require("D:\\Projects\\Vencord\\dist\\patcher.js"), same as the Vencord installer writes
    private const string LoaderAsar = "BAAAAGAAAABcAAAAWAAAAHsiZmlsZXMiOnsiaW5kZXguanMiOnsic2l6ZSI6NTAsIm9mZnNldCI6IjAifSwicGFja2FnZS5qc29uIjp7InNpemUiOjQzLCJvZmZzZXQiOiI1MCJ9fX1yZXF1aXJlKCJEOlxcUHJvamVjdHNcXFZlbmNvcmRcXGRpc3RcXHBhdGNoZXIuanMiKXsKCSJuYW1lIjogImRpc2NvcmQiLAoJIm1haW4iOiAiaW5kZXguanMiCn0=";

    private static string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscordPTB");
    private static readonly string LogFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VencordGuard.log");
    private static string pendingApp;
    private static string lastError;

    private static void Main(string[] args)
    {
        bool once = args.Contains("--once");
        int rootIndex = Array.IndexOf(args, "--root");
        if (rootIndex >= 0 && rootIndex + 1 < args.Length)
            root = Path.GetFullPath(args[rootIndex + 1]);

        bool firstInstance;
        using (new Mutex(true, @"Local\VencordGuardPTB" + (rootIndex >= 0 ? "-test" : ""), out firstInstance))
        {
            if (!firstInstance && !once)
                return;

            Log("started, watching " + root);
            while (true)
            {
                try
                {
                    Check(once);
                    lastError = null;
                }
                catch (Exception e)
                {
                    if (e.Message != lastError)
                        Log("error: " + e.Message);
                    lastError = e.Message;
                }
                if (once)
                    return;
                Thread.Sleep(15000);
            }
        }
    }

    private static void Check(bool once)
    {
        string app = LatestApp();
        if (app == null || IsPatched(app))
        {
            pendingApp = null;
            return;
        }
        if (!File.Exists(Patcher))
            throw new FileNotFoundException("Vencord build missing, run pnpm build: " + Patcher);

        // Give the updater time to finish: only act once the same unpatched version is seen twice in a row
        if (!once && pendingApp != app)
        {
            pendingApp = app;
            Log("unpatched version detected: " + Path.GetFileName(app));
            return;
        }
        if (ProcessesUnderRoot().Any(p => !p.ProcessName.Equals("DiscordPTB", StringComparison.OrdinalIgnoreCase)))
            return;

        Repair(app);
        pendingApp = null;
    }

    private static string LatestApp()
    {
        if (!Directory.Exists(root))
            return null;
        Version unused;
        return Directory.GetDirectories(root, "app-*")
            .Where(d => Version.TryParse(Path.GetFileName(d).Substring(4), out unused))
            .OrderByDescending(d => Version.Parse(Path.GetFileName(d).Substring(4)))
            .FirstOrDefault();
    }

    private static bool IsPatched(string app)
    {
        string asar = Path.Combine(app, @"resources\app.asar");
        return File.Exists(asar) && new FileInfo(asar).Length < 4096
            && File.ReadAllBytes(asar).SequenceEqual(Convert.FromBase64String(LoaderAsar));
    }

    private static void Repair(string app)
    {
        string asar = Path.Combine(app, @"resources\app.asar");
        string original = Path.Combine(app, @"resources\_app.asar");

        Process[] discord = ProcessesUnderRoot().ToArray();
        bool wasRunning = discord.Length > 0;
        foreach (Process p in discord)
            try { p.Kill(); } catch { }
        foreach (Process p in discord)
            try { p.WaitForExit(10000); } catch { }
        if (wasRunning)
            Thread.Sleep(1500);

        if (File.Exists(asar) && new FileInfo(asar).Length >= 4096)
        {
            if (File.Exists(original))
                File.Delete(original);
            File.Move(asar, original);
        }
        if (!File.Exists(original))
            throw new FileNotFoundException("Discord's original app.asar is missing", original);

        File.WriteAllBytes(asar, Convert.FromBase64String(LoaderAsar));
        Log("injected Vencord into " + Path.GetFileName(app));

        string launcher = Path.Combine(root, "DiscordPTB.exe");
        if (wasRunning && File.Exists(launcher))
        {
            Process.Start(launcher, "--processStart DiscordPTB.exe");
            Log("restarted Discord PTB");
        }
    }

    private static Process[] ProcessesUnderRoot()
    {
        string prefix = root.TrimEnd('\\') + "\\";
        return Process.GetProcesses().Where(p =>
        {
            try { return p.MainModule.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }).ToArray();
    }

    private static void Log(string message)
    {
        try
        {
            if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 512 * 1024)
                File.Delete(LogFile);
            File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine);
        }
        catch { }
    }
}
