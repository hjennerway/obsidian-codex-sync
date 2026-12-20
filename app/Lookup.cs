using System.Text.RegularExpressions;

namespace VaultSync;

internal static class Lookup
{
    internal record Hit(string Title, string Project, DateTimeOffset Updated, string File, int? Line);
    static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "the","new","this","that","with","our","for","old","how","what","when","where","which","now",
        "please","can","you","help","start","finish","work","working","project","code","make","continue",
        "previous","last","time","chat","conversation","resume","again","earlier","same","from","yesterday",
        "could","would","want","need","change","update","add","fix","and","are","use","was","about","next"
    };

    static HashSet<string> Projects(string cwd)
    {
        var dir = new DirectoryInfo(cwd);
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dir.Name };
        while (dir != null)
        {
            if (Path.Exists(Path.Combine(dir.FullName,".git"))) { projects.Add(dir.Name); break; }
            dir = dir.Parent;
        }
        projects.RemoveWhere(p => p.Length < 2 || p.Equals("General",StringComparison.OrdinalIgnoreCase));
        return projects;
    }

    // Return leads, not transcript text. A model can inspect a small relevant passage after checking each title.
    internal static List<Hit> Search(Settings settings, string cwd, string query, bool recent, string? current)
    {
        var terms = Regex.Matches(query, @"[\p{L}\p{N}]{2,40}").Select(m=>m.Value)
            .Where(t=>!Generic.Contains(t)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
        if (terms.Length==0 && !recent) return [];
        var projects = Projects(cwd);
        var results = new List<(int Score,Hit Note)>();
        foreach (var (id,entry) in Library.Catalog(settings))
        {
            if (string.Equals(id,current,StringComparison.OrdinalIgnoreCase)) continue;
            bool local = projects.Contains(entry.Project);
            var file = Path.GetFullPath(entry.Link+".md", settings.Vault);
            if (terms.Length==0)
            {
                if (local) results.Add((1,new(entry.Title,entry.Project,entry.Updated,file,null)));
                continue;
            }
            static bool Has(string text,string term) => text.Contains(term,StringComparison.OrdinalIgnoreCase);
            int title = terms.Count(t=>Has(entry.Title,t)), project = terms.Count(t=>Has(entry.Project,t));
            // Only inspect generated notes. Avoid reading large pasted logs into the model's context.
            string body;
            try
            {
                if (new FileInfo(file).Length > 8 * 1024 * 1024) continue;
                body=System.IO.File.ReadAllText(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            int start=body.IndexOf("\n## ",StringComparison.Ordinal);
            int firstLine = start<0 ? 0 : body.AsSpan(0,start+1).Count('\n') + 1;
            body=start<0 ? "" : body[(start+1)..];
            int matched=terms.Count(t=>Has(entry.Title,t)||Has(entry.Project,t)||Has(body,t));
            if (matched==0 || (matched<2 && (terms.Length>=3 || (!local && title+project==0 && terms[0].Length<6)))) continue;
            int score=matched*10 + title*3 + project*2 + (local ? 6 : 0);
            // Report the latest line with the greatest overlap to help target a narrow excerpt.
            int? line=null;
            if (body.Length>0)
            {
                int best=0;
                foreach (var row in body.Split('\n'))
                {
                    int n=terms.Count(t=>Has(row,t));
                    if (n>0 && n>=best) { best=n; line=firstLine; }
                    ++firstLine;
                }
                score+=best;
            }
            results.Add((score,new(entry.Title,entry.Project,entry.Updated,file,line)));
        }
        return results.OrderByDescending(x=>x.Score).ThenByDescending(x=>x.Note.Updated)
            .ThenBy(x=>x.Note.File).Take(3).Select(x=>x.Note).ToList();
    }

    internal static int Run(string[] args)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)) { AutoFlush=true };
        try
        {
            // Codex's Windows sandbox can redirect LOCALAPPDATA to an isolated container.
            var path=Local.SettingsPath;
            if (!System.IO.File.Exists(path))
                path=Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? Local.Profile,
                    @"AppData\Local\CodexVaultSync\settings.json");
            var settings=JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(path))!;
            var current=Environment.GetEnvironmentVariable("CODEX_THREAD_ID") ?? Environment.GetEnvironmentVariable("CODEX_SESSION_ID");
            var hits=Search(settings,Environment.CurrentDirectory,args.ElementAtOrDefault(1) ?? "",args.Contains("--recent"),current);
            output.WriteLine(JsonSerializer.Serialize(hits));
            return 0;
        }
        catch (Exception)
        {
            output.WriteLine("{\"error\":\"Local Codex vault unavailable\"}");
            return 1;
        }
    }
}
