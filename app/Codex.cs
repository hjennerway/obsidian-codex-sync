namespace VaultSync;

internal record Chat(string Id, string Project, string Title, long Created, long Updated, bool Archived);
internal record Message(string Role, string Body, long? At);
internal record Transcript(List<Message> Messages, bool Active);
internal interface IHistory
{
    IAsyncEnumerable<Chat> List(CancellationToken token);
    Task<Transcript> Read(string id, CancellationToken token);
}

internal class RpcError(string method, int code) : Exception($"Codex rejected {method} ({code}).");

internal sealed class Codex : IHistory, IDisposable
{
    readonly Process server;
    int seq;
    public Codex()
    {
        server = Process.Start(Local.Command(Local.CodexExe(), "app-server", "--listen", "stdio://"))!;
        server.BeginErrorReadLine(); // Drain diagnostics without retaining private output.
    }

    public async Task Initialize(CancellationToken ct)
    {
        using var response = await Call("initialize", new {
            clientInfo = new { name = "codex_vault_sync", title = "Codex Vault Sync", version = "1.0.0" }
        }, ct);
        await server.StandardInput.WriteLineAsync("{\"method\":\"initialized\",\"params\":{}}");
    }

    async Task<JsonDocument> Call(string method, object args, CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(TimeSpan.FromMinutes(2));
        int id = ++seq;
        await server.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id, method, @params = args }));
        while (true)
        {
            string? line;
            try { line = await server.StandardOutput.ReadLineAsync(timer.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { throw new TimeoutException($"Timed out reading {method}. Please retry."); }
            if (line == null) throw new IOException("Codex App Server stopped. Update Codex and retry.");
            var response = JsonDocument.Parse(line);
            var root = response.RootElement;
            if (!root.TryGetProperty("id", out var key) || key.ValueKind != JsonValueKind.Number
                || key.GetInt32() != id || root.TryGetProperty("method", out _))
            { response.Dispose(); continue; }
            if (!root.TryGetProperty("error", out var err)) return response;
            int code = err.GetProperty("code").GetInt32();
            response.Dispose();
            throw new RpcError(method, code);
        }
    }

    static string? Text(JsonElement e, string key) =>
        e.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String ? val.GetString() : null;

    static string? Next(JsonElement result, HashSet<string> visited)
    {
        var cursor = Text(result,"nextCursor");
        if (string.IsNullOrEmpty(cursor)) return null;
        if (!visited.Add(cursor)) throw new InvalidDataException("Repeated page from Codex.");
        return cursor;
    }

    public async IAsyncEnumerable<Chat> List([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        var seen = new HashSet<string>();
        foreach (bool archived in new[] { false, true })
        {
            string? cursor = null;
            var visited = new HashSet<string>();
            do
            {
                using var doc = await Call("thread/list", new {
                    cursor, archived, limit = 100, currentAccountOnly = true,
                    modelProviders = Array.Empty<string>(), sortKey = "created_at",
                    sourceKinds = new[] { "cli", "vscode", "appServer", "exec", "unknown" }
                }, token);
                var result = doc.RootElement.GetProperty("result");
                foreach (var e in result.GetProperty("data").EnumerateArray())
                {
                    string id = Text(e, "id")!;
                    if (!Guid.TryParseExact(id, "D", out _)) throw new InvalidDataException("Unexpected Codex ID.");
                    if (!seen.Add(id)) continue;
                    var path = (Text(e, "cwd") ?? "").TrimEnd('/', '\\');
                    var project = path.Split('/', '\\').Last();
                    var title = Text(e, "name");
                    yield return new Chat(id, project.Length > 0 ? project : "General",
                        string.IsNullOrWhiteSpace(title) ? Text(e, "preview") ?? "" : title,
                        e.GetProperty("createdAt").GetInt64(), e.GetProperty("updatedAt").GetInt64(), archived);
                }
                cursor = Next(result, visited);
            } while (cursor != null);
        }
    }

    public async Task<Transcript> Read(string id, CancellationToken token)
    {
        string? cursor = null;
        var visited = new HashSet<string>();
        List<Message> messages = [];
        bool active = false;
        do
        {
            using var doc = await Call("thread/turns/list", new {
                threadId = id, cursor, limit = 4, itemsView = "full", sortDirection = "asc"
            }, token);
            var result = doc.RootElement.GetProperty("result");
            foreach (var turn in result.GetProperty("data").EnumerateArray())
            {
                active |= Text(turn, "status") == "inProgress";
                messages.AddRange(Extract(turn));
            }
            cursor = Next(result, visited);
        } while (cursor != null);
        return new(messages, active);
    }

    internal static IEnumerable<Message> Extract(JsonElement turn)
    {
        long? at = turn.TryGetProperty("startedAt", out var stamp) && stamp.ValueKind == JsonValueKind.Number
            ? stamp.GetInt64() : null;
        foreach (var item in turn.GetProperty("items").EnumerateArray())
        {
            switch (Text(item,"type"))
            {
                case "userMessage":
                    var parts = item.GetProperty("content").EnumerateArray().Select(x => Text(x,"type") switch
                    {
                        "text" => Text(x,"text"),
                        "image" or "localImage" => "[Image omitted]",
                        "mention" or "skill" => Text(x,"name") ?? "[Reference]",
                        _ => "[Attachment omitted]"
                    });
                    yield return new("You", string.Join("\n", parts), at);
                    break;
                case "agentMessage":
                    if (Text(item,"text") is { Length: > 0 } body)
                        yield return new("Codex", body, at);
                    break;
            }
        }
    }

    public void Dispose()
    {
        try
        {
            server.StandardInput.Close();
            if (!server.WaitForExit(2500)) server.Kill(true);
        }
        catch (InvalidOperationException) { }
        catch (IOException) { if (!server.HasExited) server.Kill(true); }
        finally { server.Dispose(); }
    }
}
