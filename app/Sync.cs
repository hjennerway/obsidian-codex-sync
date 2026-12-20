using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace VaultSync;

internal record Peer(string Id, bool Connected)
{
    public override string ToString() => $"{(Connected ? "Connected" : "Offline")}   ·   {Id[..14]}…{Id[^7..]}";
}

// A private Syncthing home keeps this share and device identity separate from other installations.
internal sealed class Sync(Settings settings, string home, int? loopbackPort = null) : IAsyncDisposable
{
    const string Folder = "codex-vault-sync-v1";
    string Config => Path.Combine(home, "config.xml");
    public string MyId { get; private set; } = "";
    public List<Peer> Peers { get; private set; } = [];
    Process? child;
    HttpClient? http;
    string Binary => Local.Find("syncthing.exe") ?? throw new FileNotFoundException(
        "Syncthing missing. Install Syncthing.Syncthing with WinGet and try again.");

    async Task Generate()
    {
        Directory.CreateDirectory(home);
        using var p = Process.Start(Local.Command(Binary, "generate", "--home=" + home, "--gui-user=vault", "--gui-password=-"))!;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        await p.StandardInput.WriteLineAsync(Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
        p.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { p.Kill(true); throw new TimeoutException("Syncthing setup timed out."); }
        if (p.ExitCode != 0) throw new IOException("Syncthing could not generate a private device identity.");
    }

    public async Task Initialize()
    {
        if (!File.Exists(Config)) await Generate();
        var xml = XDocument.Load(Config);
        var root = xml.Root!;
        var gui = root.Element("gui")!;
        var address = gui.Element("address")!.Value;
        if (!address.StartsWith("127.0.0.1:",StringComparison.Ordinal) || !ushort.TryParse(address[10..],out _)
            || string.IsNullOrWhiteSpace(gui.Element("password")?.Value))
            throw new IOException("Expected a password-protected Syncthing service on loopback.");
        var folder = root.Elements("folder").SingleOrDefault();
        if (folder == null)
        {
            folder = new XElement(root.Element("defaults")!.Element("folder")!);
            folder.SetAttributeValue("id",Folder);
            folder.SetAttributeValue("path",settings.Shared);
            folder.SetAttributeValue("label","Codex conversations");
            folder.SetAttributeValue("rescanIntervalS",300);
            folder.SetAttributeValue("fsWatcherDelayS",3);
            root.AddFirst(folder);
            var options = root.Element("options")!;
            options.SetElementValue("startBrowser", "false");
            options.SetElementValue("urAccepted", "-1");
            options.SetElementValue("crashReportingEnabled","false");
            if (loopbackPort.HasValue)
            {
                foreach (var name in new[]{"globalAnnounceEnabled","localAnnounceEnabled","relaysEnabled","natEnabled"})
                    options.SetElementValue(name, "false");
                options.Elements("listenAddress").Remove();
                options.Add(new XElement("listenAddress","tcp://127.0.0.1:" + loopbackPort.Value));
                options.SetElementValue("reconnectionIntervalS", "2");
            }
            // Reserve a separate private GUI port even if another profile is currently stopped.
            using var port = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            port.Start();
            address = port.LocalEndpoint.ToString()!;
            gui.SetElementValue("address", address);
            Local.Write(Config,xml.ToString());
        }
        if ((string?)folder.Attribute("id") != Folder || (string?)folder.Attribute("path") != settings.Shared)
            throw new IOException("Unexpected folder in the app's Syncthing profile. Check the vault location.");
        MyId = (string)root.Elements("device").First(d=>d.Attribute("id")!=null).Attribute("id")!;
        // Syncthing sorts device entries, so get the actual local ID from its folder template.
        MyId = (string?)root.Element("defaults")?.Element("folder")?.Element("device")?.Attribute("id") ?? MyId;
        Peers = folder.Elements("device").Select(d=>new Peer(d.Attribute("id")!.Value,false)).Where(d=>d.Id!=MyId).ToList();
        Directory.CreateDirectory(settings.Shared);
        var ignore = Path.Combine(settings.Shared, ".stignore");
        if (!File.Exists(ignore)) Local.Write(ignore,"*.tmp\n**/.obsidian\n**/.git\n**/.codex\n!**/*.md\n**\n");
        http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("http://" + address + "/rest/"), Timeout = TimeSpan.FromSeconds(6)
        };
        http.DefaultRequestHeaders.Add("X-API-Key",gui.Element("apikey")!.Value);
        if (Peers.Count>0) await Refresh();
    }

    async Task<JsonNode> Get(string resource)
        => JsonNode.Parse(await http!.GetStringAsync(resource)) ?? throw new IOException("Empty Syncthing reply.");

    async Task EnsureRunning()
    {
        if (child is {HasExited:false}) return;
        if (http == null) throw new InvalidOperationException("Syncthing is not configured.");
        child?.Dispose();
        child = Process.Start(Local.Command(Binary,"serve","--home=" + home,"--no-browser","--no-restart","--no-upgrade","--log-file=-"))!;
        child.BeginErrorReadLine();
        child.BeginOutputReadLine();
        for (int i=0;i<50;i++)
        {
            if (child.HasExited) break;
            await Task.Delay(200);
            try
            {
                var status = await Get("system/status");
                if (status["myID"]?.GetValue<string>() != MyId) throw new IOException("Wrong Syncthing device.");
                return;
            }
            catch (HttpRequestException) { }
        }
        throw new IOException("Could not start the private Syncthing service. Check for port conflicts.");
    }

    public async Task Refresh()
    {
        if (Peers.Count==0) return;
        await EnsureRunning();
        var connections = (await Get("system/connections"))["connections"]!;
        Peers = Peers.Select(p=>p with { Connected = connections[p.Id]?["connected"]?.GetValue<bool>() == true }).ToList();
    }

    public async Task ChangePeer(string input, bool add, int? testPeerPort = null)
    {
        await EnsureRunning();
        try
        {
            var result = await Get("svc/deviceid?id=" + Uri.EscapeDataString(input.Trim()));
            var id = result["id"]?.GetValue<string>() ?? throw new ArgumentException("Check the other PC’s Syncthing ID.");
            if (id == MyId) throw new ArgumentException("Paste the ID from the other PC.");
            var config = await Get("config");
            var devices = config["devices"]!.AsArray();
            var share = config["folders"]!.AsArray().Single(f=>f!["id"]!.GetValue<string>()==Folder)!;
            if (share["path"]!.GetValue<string>() != settings.Shared) throw new IOException("Unexpected Syncthing path.");
            var access = share["devices"]!.AsArray();
            if (add)
            {
                if (devices.Any(x=>x!["deviceID"]!.GetValue<string>()==id)) throw new ArgumentException("This device is already paired.");
                var peer = await Get("config/defaults/device");
                peer["deviceID"]=id;
                if (testPeerPort.HasValue && loopbackPort.HasValue)
                    peer["addresses"] = new JsonArray("tcp://127.0.0.1:" + testPeerPort.Value);
                devices.Add(peer);
                access.Add(new JsonObject {["deviceID"]=id});
            }
            else
            {
                devices.Remove(devices.Single(x=>x!["deviceID"]!.GetValue<string>()==id));
                access.Remove(access.Single(x=>x!["deviceID"]!.GetValue<string>()==id));
            }
            using var body = new StringContent(config.ToJsonString(),Encoding.UTF8,"application/json");
            using var response = await http!.PutAsync("config",body);
            response.EnsureSuccessStatusCode();
            Peers = access.Select(x=>new Peer(x!["deviceID"]!.GetValue<string>(),false)).Where(p=>p.Id!=MyId).ToList();
            await Refresh();
        }
        finally { if (Peers.Count==0) await Stop(); }
    }

    async Task Stop()
    {
        if (child == null) return;
        if (!child.HasExited)
        {
            try
            {
                using var reply = await http!.PostAsync("system/shutdown", null);
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException) { }
            if (!child.HasExited) { child.Kill(true); await child.WaitForExitAsync(); }
        }
        child.Dispose();
        child=null;
    }

    public async ValueTask DisposeAsync()
    {
        await Stop();
        http?.Dispose();
        http=null;
    }
}
