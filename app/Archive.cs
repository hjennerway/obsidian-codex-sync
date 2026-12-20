using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace VaultSync;

internal record Stamp(long Updated, bool Archived, string TitleHash, string Relative, string Digest, bool Active);
internal record Progress(int Done, int Total, int Written, int Failed);
internal record Report(DateTimeOffset Finished, int Total, int Written, int Library, List<string> Errors);
internal sealed class Archive(Settings settings, string stateFile)
{
    static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static string Date(long at) => DateTimeOffset.FromUnixTimeSeconds(at).UtcDateTime.ToString("yyyy-MM-dd HH:mm");
    internal static string OneLine(string text, int max)
    {
        text = Regex.Replace(text, @"\s+", " ").Trim();
        if (text.Length <= max) return text;
        return text[..(char.IsHighSurrogate(text[max-1]) ? max-1 : max)].TrimEnd() + "…";
    }
    internal static string Safe(string text) => Regex.Replace(text, @"[^\p{L}\p{N} ._-]", "_").Trim(' ', '.');
    internal static string Label(string text) => Regex.Replace(OneLine(text, 110), @"[\[\]<>|#\\!]", " ");

    // A fence longer than any run inside the body prevents embeds and HTML from becoming active in Obsidian.
    internal static string Render(Chat chat, Transcript transcript, string device)
    {
        var output = new StringBuilder();
        string title = OneLine(chat.Title, 110);
        if (title.Length == 0) title = "Conversation " + chat.Id[..8];
        output.AppendLine("---").AppendLine("codex-vault: 1")
            .AppendLine("title: " + JsonSerializer.Serialize(title))
            .AppendLine("project: " + JsonSerializer.Serialize(OneLine(chat.Project, 100)))
            .AppendLine("updated: " + DateTimeOffset.FromUnixTimeSeconds(chat.Updated).ToString("O"))
            .AppendLine("created: " + DateTimeOffset.FromUnixTimeSeconds(chat.Created).ToString("O"))
            .AppendLine("thread: " + chat.Id)
            .AppendLine("device: " + JsonSerializer.Serialize(device))
            .AppendLine("archived: " + (chat.Archived ? "true" : "false"))
            .AppendLine("tags: [codex]").AppendLine("---").AppendLine()
            .AppendLine("# " + Label(title)).AppendLine()
            .AppendLine($"[[Codex Library]] · {Label(chat.Project)} · {Date(chat.Created)} UTC").AppendLine();
        foreach (var msg in transcript.Messages)
        {
            var time = msg.At.HasValue ? " · " + Date(msg.At.Value) + " UTC" : "";
            output.AppendLine($"## {msg.Role}{time}").AppendLine();
            int longest = 2, run = 0;
            foreach (char c in msg.Body) { run = c == '~' ? run+1 : 0; longest = Math.Max(longest, run); }
            string fence = new('~', longest+1);
            output.AppendLine(fence + "text").AppendLine(msg.Body).AppendLine(fence).AppendLine();
        }
        if (transcript.Messages.Count == 0) output.AppendLine("_No visible messages are stored in this thread._");
        return output.ToString();
    }

    public async Task<Report> Run(IHistory history, Action<Progress>? report, CancellationToken ct)
    {
        Directory.CreateDirectory(settings.Mine);
        var state = File.Exists(stateFile)
            ? JsonSerializer.Deserialize<Dictionary<string, Stamp>>(File.ReadAllText(stateFile))! : new();
        List<Chat> chats = [];
        await foreach (var chat in history.List(ct)) chats.Add(chat);
        int done = 0, written = 0;
        List<string> errors = [];
        int dirty = 0;
        void Save()
        {
            if (dirty == 0) return;
            Local.Write(stateFile, JsonSerializer.Serialize(state));
            dirty = 0;
        }
        report?.Invoke(new(0, chats.Count, 0, 0));
        try
        {
            foreach (var chat in chats)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    state.TryGetValue(chat.Id, out var old);
                    var project = "Project - " + Safe(OneLine(chat.Project, 34));
                    var relative = old?.Relative ?? Path.Combine(project.TrimEnd(' ','.'), $"{Date(chat.Created)[..10]} {chat.Id}.md");
                    var path = Path.GetFullPath(relative, settings.Mine);
                    if (!path.StartsWith(settings.Mine + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Unsafe note path.");
                    var titleHash = Hash(chat.Title + "\n" + chat.Project);
                    var exists = File.Exists(path);
                    // Re-read active and recently updated threads across second-resolution timestamp boundaries.
                    bool fresh = chat.Updated > DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds();
                    if (exists && !fresh && old is {Active: false} && old.Updated == chat.Updated
                        && old.Archived == chat.Archived && old.TitleHash == titleHash) continue;
                    var transcript = await history.Read(chat.Id, ct);
                    var content = Render(chat, transcript, settings.Device);
                    string digest = Hash(content);
                    var prior = exists ? Hash(File.ReadAllText(path)) : null;
                    if (prior != digest)
                    {
                        if (exists && prior != old?.Digest)
                        {
                            errors.Add(chat.Id + " · Note edited. Move it outside Conversations to let the exporter recreate it.");
                            continue;
                        }
                        Local.Write(path, content);
                        written++;
                    }
                    var stamp = new Stamp(chat.Updated, chat.Archived, titleHash, relative, digest, transcript.Active);
                    if (old != stamp)
                    {
                        state[chat.Id] = stamp;
                        dirty++;
                    }
                }
                catch (Exception ex) when (ex is RpcError or IOException or UnauthorizedAccessException or JsonException)
                {
                    errors.Add(chat.Id + " · " + (ex is RpcError ? ex.Message : ex.GetType().Name));
                }
                finally
                {
                    ++done;
                    if (dirty >= 25) Save();
                    report?.Invoke(new(done, chats.Count, written, errors.Count));
                }
            }
        }
        finally { Save(); }
        int count = Library.Rebuild(settings);
        return new(DateTimeOffset.Now, chats.Count, written, count, errors);
    }
}

internal static class Library
{
    internal record Entry(string Link, string Title, string Project, DateTimeOffset Updated);
    internal static Dictionary<string,Entry> Catalog(Settings settings)
    {
        var catalog = new Dictionary<string,Entry>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
        foreach (var path in Directory.EnumerateFiles(settings.Shared, "*.md", options))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.Length != 47 || !Guid.TryParseExact(name[11..],"D",out _)) continue;
            var link = Path.GetRelativePath(settings.Vault, path).Replace('\\','/')[..^3];
            if (link.IndexOfAny(['[',']','|','#','!','<','>']) >= 0) continue;
            try
            {
                using var file = new StreamReader(path);
                if (file.ReadLine() != "---" || file.ReadLine() != "codex-vault: 1") continue;
                string? Field(string key)
                {
                    var line = file.ReadLine();
                    return line?.StartsWith(key + ": ",StringComparison.Ordinal) == true ? line[(key.Length+2)..] : null;
                }
                var title = JsonSerializer.Deserialize<string>(Field("title") ?? "null");
                var project = JsonSerializer.Deserialize<string>(Field("project") ?? "null");
                if (title == null || project == null || !DateTimeOffset.TryParse(Field("updated"),out var updated)) continue;
                var id = name[11..];
                if (!catalog.TryGetValue(id, out var prev) || updated > prev.Updated)
                    catalog[id] = new(link, Archive.Label(title), Archive.Label(project), updated);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return catalog;
    }

    internal static int Rebuild(Settings settings)
    {
        var list = Catalog(settings).Values.OrderByDescending(x => x.Updated).ThenBy(x => x.Link).ToList();
        var text = new StringBuilder("# Codex Library\n\n")
            .AppendLine($"**{list.Count} conversations** · Generated locally by Codex Vault Sync")
            .AppendLine("\nKeep your own notes outside Conversations. This index refreshes automatically.\n")
            .AppendLine("## Recent\n");
        void Add(Entry e) => text.AppendLine($"- {e.Updated:yyyy-MM-dd} · [[{e.Link}|{e.Title}]]");
        foreach (var e in list.Take(12)) Add(e);
        foreach (var group in list.GroupBy(e=>e.Project).OrderBy(g=>g.Key))
        {
            text.AppendLine($"\n## {group.Key} ({group.Count()})\n");
            foreach (var e in group) Add(e);
        }
        var content = text.ToString();
        if (!File.Exists(settings.Index) || File.ReadAllText(settings.Index) != content) Local.Write(settings.Index,content);
        return list.Count;
    }
}
