global using System;
global using System.Collections.Generic;
global using System.Diagnostics;
global using System.IO;
global using System.Linq;
global using System.Text;
global using System.Text.Json;
global using System.Threading;
global using System.Threading.Tasks;

namespace VaultSync;

internal static class Local
{
    internal static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexVaultSync");
    internal static readonly string CodexHome = Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Profile, ".codex");
    internal static readonly string DefaultVault = Path.Combine(Profile, "Codex Vault");
    internal static string SettingsPath => Path.Combine(Data,"settings.json");
    internal static string SkillPath => Path.Combine(CodexHome, "skills", "codex-vault", "SKILL.md");
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    internal static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void Save<T>(string name, T obj) =>
        Write(Path.Combine(Data, name), JsonSerializer.Serialize(obj, Json));

    internal static T? Read<T>(string name)
    {
        var path = Path.Combine(Data, name);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default;
    }

    internal static ProcessStartInfo Command(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Profile,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    internal static string? Find(string exe)
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
            .Prepend(Path.Combine(Profile, @"AppData\Local\Microsoft\WinGet\Links"));
        return paths.Where(Path.IsPathFullyQualified).Select(d => Path.Combine(d, exe)).FirstOrDefault(File.Exists);
    }

    static string? cachedCodex;
    internal static string CodexExe()
    {
        if (File.Exists(cachedCodex)) return cachedCodex;
        var found = Find("codex.exe");
        if (found != null) return cachedCodex = found;
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        using var p = Process.Start(Command(shell, "-NoProfile", "-NonInteractive", "-Command",
            "(Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1).InstallLocation"))!;
        if (!p.WaitForExit(15000)) { p.Kill(); throw new TimeoutException("Windows package lookup timed out."); }
        var root = p.StandardOutput.ReadToEnd().Trim();
        var path = Path.Combine(root, @"app\resources\codex.exe");
        if (Path.IsPathFullyQualified(root) && File.Exists(path)) return cachedCodex = path;
        throw new FileNotFoundException("Install Codex desktop or put a current codex.exe on PATH.");
    }
}

internal record Settings(string Vault, string Device)
{
    public string Shared => Path.Combine(Vault, "Conversations");
    public string Mine => Path.Combine(Shared, Device);
    public string Index => Path.Combine(Vault, "Codex Library.md");

    internal static Settings Create(string vault)
    {
        if (!Path.IsPathFullyQualified(vault)) throw new ArgumentException("Choose an absolute vault path.");
        vault = Path.TrimEndingDirectorySeparator(Path.GetFullPath(vault));
        if (vault.StartsWith(@"\\") || vault.StartsWith(Local.CodexHome, StringComparison.OrdinalIgnoreCase)
            || vault.StartsWith(Local.Data, StringComparison.OrdinalIgnoreCase) || vault.Length > 110
            || Path.GetPathRoot(vault) == vault)
            throw new ArgumentException("Choose a short local folder outside Codex and its application data.");
        var settings = new Settings(vault, Environment.MachineName + "-" + Guid.NewGuid().ToString("N")[..10]);
        if (File.Exists(settings.Index) || Directory.Exists(settings.Shared))
            throw new IOException("Choose a vault without a Conversations folder or Codex Library.md. Syncthing will download remote notes.");
        Directory.CreateDirectory(settings.Mine);
        Local.Save("settings.json", settings);
        return settings;
    }
}
