using Microsoft.Win32;
using System.Windows;
using System.Reflection;

namespace VaultSync;

internal static class Program
{
    internal static string RunKey => @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static bool Startup
    {
        get => Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue("CodexVaultSync") != null;
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("CodexVaultSync", $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue("CodexVaultSync", false);
        }
    }

    internal static void Skill(bool install, bool automatic)
    {
        var file = Local.SkillPath;
        if (File.Exists(file) && !File.ReadAllText(file).Contains("# Codex Vault Sync"))
            throw new IOException("An unrelated skill already exists at " + file);
        if (!install)
        {
            Guidance.Set(Local.CodexHome,false);
            if (File.Exists(file)) File.Delete(file);
            return;
        }
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("VaultSkill")!);
        var skill = reader.ReadToEnd().Replace("{{VAULT_EXE}}", Environment.ProcessPath!.Replace("'","''"));
        Local.Write(file,skill);
        Guidance.Set(Local.CodexHome,automatic);
    }

    internal static async Task<Report> Export(Settings settings, Action<Progress>? progress, CancellationToken token)
    {
        using var codex = new Codex();
        await codex.Initialize(token);
        var archive = new Archive(settings, Path.Combine(Local.Data,"state.json"));
        var result = await archive.Run(codex,progress,token);
        Local.Save("status.json",result);
        return result;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        // The read-only skill lookup works even while the tray instance is running.
        if (args.FirstOrDefault()=="--lookup") return Lookup.Run(args);
        bool once = args.Contains("--once");
        using var mutex = new Mutex(true, @"Local\CodexVaultSync-" + Environment.UserName, out var first);
        if (!first)
        {
            if (!once && EventWaitHandle.TryOpenExisting(@"Local\CodexVaultShow-" + Environment.UserName, out var show))
                using (show) show.Set();
            return 3;
        }
        try
        {
            Directory.CreateDirectory(Local.Data);
            var settings = Local.Read<Settings>("settings.json");
            if (once)
            {
                settings ??= Settings.Create(Local.DefaultVault);
                var result = Export(settings, p => {
                    if (p.Done % 25 == 0) Local.Save("progress.json",p);
                }, CancellationToken.None).GetAwaiter().GetResult();
                return result.Errors.Count == 0 ? 0 : 2;
            }
            if (settings != null && args.Contains("--enable")) Startup = true;
            if (settings != null && (args.Contains("--enable") || args.Contains("--enable-vault-search")))
                Skill(true,true);
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new MainWindow(settings, args.Contains("--tray"));
            app.MainWindow = window;
            app.Startup += (_,_) => window.Begin();
            return app.Run();
        }
        catch (Exception e)
        {
            if (once) Local.Save("error.json",new { At = DateTimeOffset.Now, Error = e.GetType().Name, e.Message });
            else MessageBox.Show(e.Message, "Codex Vault Sync", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }
}
