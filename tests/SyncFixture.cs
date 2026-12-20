using System.Net;
using System.Net.Sockets;
using VaultSync;

internal static class SyncFixture
{
    static int Port()
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
    internal static async Task Run(string root)
    {
        var a = new Settings(Path.Combine(root,"a"),"One");
        var b = new Settings(Path.Combine(root,"b"),"Two");
        int portA=Port(), portB=Port();
        var homeA=Path.Combine(root,"node1");
        var homeB=Path.Combine(root,"node2");
        string id;
        await using (var first=new Sync(a,homeA,portA))
        await using (var second=new Sync(b,homeB,portB))
        {
            await first.Initialize();
            id=first.MyId;
            Directory.CreateDirectory(Path.Combine(a.Mine,"Project - Sample"));
            Directory.CreateDirectory(Path.Combine(b.Mine,"Project - Sample"));
            File.WriteAllText(Path.Combine(a.Mine,"Project - Sample","a.md"),"Only fixture A");
            File.WriteAllText(Path.Combine(a.Mine,"Project - Sample","a.tmp"),"Incomplete");
            File.WriteAllText(Path.Combine(b.Mine,"Project - Sample","b.md"),"Only fixture B");
            try { await first.ChangePeer("invalid",true); throw new Exception("Accepted invalid ID"); }
            catch (ArgumentException) { Console.WriteLine("PASS invalid peer refused"); }
            await second.Initialize();
            await first.ChangePeer(second.MyId,true,portB);
            await second.ChangePeer(first.MyId,true,portA);
            var incoming = Path.Combine(a.Shared,"Two","Project - Sample","b.md");
            var outgoing = Path.Combine(b.Shared,"One","Project - Sample","a.md");
            for (int i=0; i<60 && (!File.Exists(incoming) || !File.Exists(outgoing));i++) await Task.Delay(500);
            await first.Refresh();
            Console.WriteLine("Peer connected: " + first.Peers.Single().Connected);
            if (!File.Exists(incoming) || !File.Exists(outgoing) || File.ReadAllText(incoming)!="Only fixture B"
                || File.ReadAllText(outgoing)!="Only fixture A" || File.Exists(Path.Combine(b.Shared,"One","Project - Sample","a.tmp")))
                throw new Exception("Syncthing transfer or ignore test failed.");
            Console.WriteLine("PASS actual bidirectional loopback transfer and ignore rules");
        }
        await using var again=new Sync(a,homeA,portA);
        await again.Initialize();
        if (again.MyId!=id || again.Peers.Count!=1) throw new Exception("Peer state changed on restart");
        await again.ChangePeer(again.Peers.Single().Id,false);
        if (again.Peers.Count != 0) throw new Exception("Peer removal failed");
        Console.WriteLine("PASS Syncthing restart and removal");
    }
}
