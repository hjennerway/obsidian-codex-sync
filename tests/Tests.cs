using VaultSync;

internal class Fixture : IHistory
{
    public List<Chat> Chats = [new(Guid.NewGuid().ToString(),@"../repo\*:", "Example [a] #1", 1700000000, 1700000001, false)];
    public Transcript Data = new([new("You", "Hello", null),new("Codex", "response", null)],false);
    public int Requests;
    public bool Fail;
    public async IAsyncEnumerable<Chat> List([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    { await Task.Yield(); foreach (var chat in Chats) yield return chat; }
    public Task<Transcript> Read(string id, CancellationToken token)
    { Requests++; if (Fail) throw new RpcError("test",-1); return Task.FromResult(Data); }
}

internal static class Tests
{
    static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    public static async Task Main(string[] args)
    {
        var root = Directory.CreateTempSubdirectory("VaultFixture-");
        try
        {
            using var turn = JsonDocument.Parse("""
            {"startedAt":1700000000,"items":[
              {"type":"userMessage","content":[{"type":"text","text":"hello 🌳"},{"type":"image","url":"PRIVATE"}]},
              {"type":"reasoning","text":"PRIVATE"},{"type":"commandExecution","output":"PRIVATE"},
              {"type":"agentMessage","text":"~~~\n![](https://example.invalid)\n你好"}
            ]}
            """);
            var f = new Fixture();
            f.Data = new(Codex.Extract(turn.RootElement).ToList(),false);
            var s = new Settings(Path.Combine(root.FullName,"Vault"),"PC1");
            var archive = new Archive(s, Path.Combine(root.FullName,"state.json"));
            Task<Report> Run() => archive.Run(f,null,CancellationToken.None);
            var result = await Run();
            Check(result.Written == 1 && result.Library == 1, "initial import + index");
            var path = Directory.GetFiles(s.Mine,"*.md",SearchOption.AllDirectories).Single();
            var text = File.ReadAllText(path);
            Check(text.Contains("你好") && text.Contains("🌳") && !text.Contains("PRIVATE") && text.Contains("~~~~text"),"visible text only, UTF-8 and embed isolation");
            Check((await Run()).Written == 0 && f.Requests == 1,"skip unchanged");
            f.Chats[0] = f.Chats[0] with {Archived=true};
            f.Data = f.Data with {Active=true};
            Check((await Run()).Written == 1 && File.ReadAllText(path).Contains("archived: true"),"archive switch updates in place");
            f.Data.Messages.Add(new("Codex","completed",null));
            f.Data = f.Data with { Active = false };
            Check((await Run()).Written == 1 && File.ReadAllText(path).Contains("completed"),"active thread refresh");
            var pc2 = new Settings(s.Vault,"PC2");
            await new Archive(pc2, Path.Combine(root.FullName,"state2.json")).Run(f,null,CancellationToken.None);
            Check(Library.Rebuild(s)==1 && Directory.GetFiles(s.Shared,"*.md",SearchOption.AllDirectories).Length==2,"deduplicate device copies in index");
            File.AppendAllText(path, "User notes");
            f.Chats[0] = f.Chats[0] with {Updated=1700000010};
            Check((await Run()).Errors.Count==1 && File.ReadAllText(path).EndsWith("User notes"),"protect edited note");
            File.Delete(path);
            Check((await Run()).Written==1,"regenerate missing note");
            f.Chats.Add(f.Chats[0] with { Id=Guid.NewGuid().ToString() });
            f.Fail=true;
            Check((await Run()).Errors.Count==1,"individual read failure reported");
            f.Fail=false;
            Check((await Run()).Library==2,"new conversation retried");
            var cwd = Path.Combine(root.FullName,"garden");
            Directory.CreateDirectory(Path.Combine(cwd,".git"));
            var home = Path.Combine(root.FullName,"user");
            Directory.CreateDirectory(home);
            var personal = Path.Combine(home,"AGENTS.md");
            var instructions = "# Preferences\nExisting guidance 🌲\n";
            File.WriteAllText(personal,instructions);
            Guidance.Set(home,true);
            var enabled=File.ReadAllText(personal);
            Guidance.Set(home,true);
            Check(Guidance.Enabled(home) && enabled.StartsWith(instructions) && enabled==File.ReadAllText(personal),
                "automatic guidance preserves existing text and installs once");
            Guidance.Set(home,false);
            Check(!Guidance.Enabled(home) && File.ReadAllText(personal)==instructions,"disable preserves guidance");
            var alternate=Path.Combine(home,"AGENTS.override.md");
            File.WriteAllText(alternate,"Prefer overrides\n");
            Guidance.Set(home,true);
            Check(Guidance.Enabled(home) && File.ReadAllText(personal)==instructions && File.ReadAllText(alternate).Contains("codex-vault"),
                "respect active personal override");
            Guidance.Set(home,false);
            var request = new Fixture();
            var earlier = new Chat(Guid.NewGuid().ToString(),"garden","Sensor migration",1700000010,1700000030,false);
            var current = earlier with {Id=Guid.NewGuid().ToString(),Updated=1700000060};
            var different = earlier with {Id=Guid.NewGuid().ToString(),Project="irrelevant",Updated=1700000040};
            request.Chats = [earlier,current,different];
            request.Data = new([new("You","MQTT telemetry",null),new("Codex","We chose MQTT for telemetry.",null)],false);
            await archive.Run(request,null,default);
            var nested=Path.Combine(cwd,"src");
            var hits=Lookup.Search(s,nested,"mqtt telemetry",false,current.Id);
            Check(hits.Count==2 && hits[0].File.Contains(earlier.Id) && hits.All(h=>!h.File.Contains(current.Id)),
                "project ranking, full text and current thread exclusion");
            Check(hits[0].Line is int n && File.ReadLines(hits[0].File).ElementAt(n-1)=="We chose MQTT for telemetry.",
                "excerpt line accuracy");
            Check(Lookup.Search(s,nested,"",true,current.Id).Single().File.Contains(earlier.Id),
                "continuation uses only this project");
            Check(Lookup.Search(s,nested,"unrelated gibberish",false,null).Count==0 &&
                  Lookup.Search(s,nested,"how can you help",false,null).Count==0, "no irrelevant generic results");
            Check(!JsonSerializer.Serialize(hits).Contains("We chose"),"no transcript in lookup results");
            if (args.Contains("--sync")) await SyncFixture.Run(root.FullName);
        }
        finally { root.Delete(true); }
    }
}
