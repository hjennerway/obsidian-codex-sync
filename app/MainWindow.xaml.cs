using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace VaultSync;
internal partial class MainWindow : Window
{
    readonly DispatcherTimer exportTimer = new() { Interval = TimeSpan.FromMinutes(2) };
    readonly DispatcherTimer peerTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    readonly EventWaitHandle activate = new(false, EventResetMode.AutoReset, @"Local\CodexVaultShow-" + Environment.UserName);
    readonly RegisteredWaitHandle activation;
    readonly Forms.NotifyIcon tray;
    readonly bool silent;
    Settings? settings;
    Sync? sync;
    CancellationTokenSource? cancel;
    Task exportTask = Task.CompletedTask;
    bool paused, closing, syncing;
    public MainWindow(Settings? initial, bool startHidden)
    {
        InitializeComponent();
        Machine.Text = Environment.MachineName;
        settings = initial;
        silent = startHidden && initial != null;
        Destination.Text = Local.DefaultVault;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Codex Vault Sync",null,(_,_)=>Restore());
        menu.Items.Add("Export now",null,(_,_)=>StartExport());
        menu.Items.Add("Open vault folder",null,(_,_)=>FolderClick(this,new()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit",null,(_,_)=>QuitClick(this,new()));
        tray = new Forms.NotifyIcon {
            Text="Codex Vault Sync", ContextMenuStrip=menu,
            Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Visible=true
        };
        tray.DoubleClick += (_,_)=>Restore();
        activation=ThreadPool.RegisterWaitForSingleObject(activate,(_,_)=>Dispatcher.BeginInvoke(Restore),null,-1,false);
        exportTimer.Tick += (_,_)=>StartExport();
        peerTimer.Tick += async (_,_)=> await PeerAction();
        Closing += OnClosing;
    }

    public void Begin()
    {
        if (!silent) Show();
        if (settings == null)
        {
            Setup.Visibility = Visibility.Visible;
            HideButton.Visibility=Visibility.Hidden;
            StartWindows.IsChecked=UseSkill.IsChecked=AutoSearch.IsChecked=true;
            return;
        }
        StartWindows.IsChecked = Program.Startup;
        UseSkill.IsChecked = File.Exists(Local.SkillPath);
        ShowSearchSetting();
        Setup.Visibility=Visibility.Collapsed;
        HideButton.Visibility=Visibility.Visible;
        Dashboard.Visibility=Visibility.Visible;
        VaultPath.Text=settings.Vault;
        VaultPath.ToolTip=settings.Vault;
        if (Local.Read<Report>("status.json") is {} last) Display(last);
        StartExport();
        _ = PeerAction();
    }

    void Restore()
    {
        Show();
        WindowState=WindowState.Normal;
        Activate();
    }

    void BrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose an Obsidian vault folder" };
        if (dialog.ShowDialog(this)==true) Destination.Text=dialog.FolderName;
    }

    void StartClick(object sender, RoutedEventArgs e)
    {
        try { settings=Settings.Create(Destination.Text.Trim()); }
        catch (Exception ex) { Alert(ex.Message); return; }
        StartupClick(this,e);
        SkillClick(this,e);
        Begin();
    }

    void Alert(string message) => MessageBox.Show(this,message,"Codex Vault Sync",MessageBoxButton.OK,MessageBoxImage.Information);

    void StartupClick(object sender, RoutedEventArgs e)
    {
        if (settings == null) return;
        try { Program.Startup=StartWindows.IsChecked==true; }
        catch (Exception ex) { StartWindows.IsChecked=Program.Startup; Alert(ex.Message); }
    }

    void SkillClick(object sender, RoutedEventArgs e)
    {
        if (UseSkill.IsChecked!=true) AutoSearch.IsChecked=false;
        if (settings == null) return;
        try { Program.Skill(UseSkill.IsChecked==true,AutoSearch.IsChecked==true); }
        catch (Exception ex)
        {
            UseSkill.IsChecked=File.Exists(Local.SkillPath);
            ShowSearchSetting();
            Alert(ex.Message);
        }
    }

    void ShowSearchSetting()
    {
        try { AutoSearch.IsChecked=UseSkill.IsChecked==true && Guidance.Enabled(Local.CodexHome); }
        catch (Exception ex) { AutoSearch.IsChecked=false; AutoSearch.ToolTip=ex.Message; }
    }

    void Display(Report result)
    {
        Count.Text=$"{result.Library:N0} conversations";
        string update=result.Written==1 ? "1 note updated" : $"{result.Written:N0} notes updated";
        Activity.Text=$"{result.Finished:ddd, MMM d · HH:mm}   /   {result.Total:N0} local chats   /   {update}";
        Bar.IsIndeterminate=false;
        Bar.Maximum=1;
        Bar.Value=1;
        Error(ExportError, result.Errors.Count==0 ? "" : $"{result.Errors.Count} failed. {result.Errors.First()}");
        tray.Text=result.Errors.Count==0 ? $"Codex Vault Sync · {result.Library:N0} notes" : "Codex Vault Sync · export needs attention";
    }

    static void Error(TextBlock box, string message)
    {
        box.Text=message;
        box.Visibility=message.Length==0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void StartExport()
    {
        if (!exportTask.IsCompleted || closing || paused || settings == null) return;
        exportTask=Export(settings);
    }

    async Task Export(Settings cfg)
    {
        exportTimer.Stop();
        RunNow.IsEnabled=false;
        Bar.IsIndeterminate=true;
        Activity.Text="Checking active and archived Codex chats…";
        cancel=new();
        var token=cancel.Token;
        try
        {
            var result=await Task.Run(()=> Program.Export(cfg,p=>{
                if (p.Done%10!=0 && p.Done!=p.Total) return;
                Dispatcher.InvokeAsync(()=>{
                    Bar.IsIndeterminate=false;
                    Bar.Maximum=Math.Max(1,p.Total);
                    Bar.Value=p.Done;
                    Activity.Text=$"Checked {p.Done:N0} of {p.Total:N0} chats   /   {p.Written:N0} updated";
                });
            },token));
            Display(result);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Activity.Text="Export interrupted. Retrying in 2 minutes.";
            Error(ExportError,ex.Message);
            tray.Text="Codex Vault Sync · export needs attention";
        }
        finally
        {
            cancel.Dispose();
            cancel=null;
            Bar.IsIndeterminate=false;
            RunNow.IsEnabled=!paused;
            if (paused) Activity.Text="Exports paused. Syncthing is unaffected.";
            if (!closing && !paused) exportTimer.Start();
        }
    }

    void PauseClick(object sender, RoutedEventArgs e)
    {
        if (paused && !exportTask.IsCompleted) return;
        paused=!paused;
        Pause.Content=paused ? "Resume exports" : "Pause exports";
        if (paused)
        {
            exportTimer.Stop();
            cancel?.Cancel();
            RunNow.IsEnabled=false;
            Activity.Text="Exports paused. Syncthing is unaffected.";
        }
        else StartExport();
    }

    void RunClick(object sender, RoutedEventArgs e) => StartExport();

    async Task PeerAction(string? id = null, bool add = false)
    {
        if (syncing || closing || settings==null) return;
        syncing=true;
        peerTimer.Stop();
        Copy.IsEnabled=Pair.IsEnabled=Unpair.IsEnabled=false;
        try
        {
            if (sync==null)
            {
                var service=new Sync(settings, Path.Combine(Local.Data,"Syncthing"));
                try { await service.Initialize(); sync=service; }
                catch { await service.DisposeAsync(); throw; }
            }
            if (id!=null)
            {
                await sync.ChangePeer(id,add);
                if (add) PeerID.Clear();
            }
            else await sync.Refresh();
            DeviceID.Text=sync.MyId;
            Copy.Content="Copy ID";
            var selected = (PeerList.SelectedItem as Peer)?.Id;
            PeerList.ItemsSource=sync.Peers;
            PeerList.SelectedItem=sync.Peers.FirstOrDefault(x=>x.Id==selected) ?? sync.Peers.FirstOrDefault();
            Peers.Visibility=sync.Peers.Count==0 ? Visibility.Collapsed : Visibility.Visible;
            SyncState.Text=sync.Peers.Count==0 ? "Local only" : $"{sync.Peers.Count(p=>p.Connected)} of {sync.Peers.Count} connected";
            Error(SyncError,"");
        }
        catch (Exception ex)
        {
            SyncState.Text="Needs attention";
            Error(SyncError,ex.Message);
        }
        finally
        {
            Copy.IsEnabled=Pair.IsEnabled=Unpair.IsEnabled=sync!=null;
            syncing=false;
            if (!closing) peerTimer.Start();
        }
    }

    void CopyClick(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(DeviceID.Text); Copy.Content="Copied"; }
        catch (Exception ex) { Alert(ex.Message); }
    }

    async void PairClick(object sender, RoutedEventArgs e)
    {
        var input=PeerID.Text.Trim();
        if (input.Length<52) { Alert("Enter the complete Syncthing device ID shown on your other PC."); return; }
        if (MessageBox.Show(this, $"Share all current and future conversation notes with this device?\n\n{input}\n\nVerify the ID on your other PC first. Both devices can change or delete shared files.",
            "Trust this computer?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)==MessageBoxResult.Yes)
            await PeerAction(input,true);
    }

    async void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (PeerList.SelectedItem is Peer p && MessageBox.Show(this,
            $"Stop sharing with {p.Id}?\n\nCopies already received remain on that PC.","Remove computer",
            MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes) await PeerAction(p.Id,false);
    }

    void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute=true }); }
        catch (Exception ex) { Alert(ex.Message); }
    }
    void FolderClick(object sender, RoutedEventArgs e) { if (settings!=null) Open(settings.Vault); }
    void ObsidianClick(object sender, RoutedEventArgs e)
    {
        if (settings==null) return;
        if (!Directory.Exists(Path.Combine(settings.Vault,".obsidian")))
        {
            Alert("In Obsidian, choose Open folder as vault and select this folder:\n\n" + settings.Vault);
            var app=Path.Combine(Local.Profile,@"AppData\Local\Programs\Obsidian\Obsidian.exe");
            var registry=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obsidian", "obsidian.json");
            Open(!File.Exists(registry) && File.Exists(app) ? app : "obsidian://choose-vault");
        }
        else Open("obsidian://open?path="+Uri.EscapeDataString(settings.Index));
    }

    void HideClick(object sender, RoutedEventArgs e) => Hide();
    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing) return;
        e.Cancel=true;
        if (settings==null) QuitClick(this,new());
        else Hide();
    }

    async void QuitClick(object sender, RoutedEventArgs e)
    {
        if (closing) return;
        closing=true;
        exportTimer.Stop();
        peerTimer.Stop();
        cancel?.Cancel();
        Hide();
        tray.Visible=false;
        try
        {
            await exportTask;
            while (syncing) await Task.Delay(100);
            if (sync!=null) await sync.DisposeAsync();
        }
        finally
        {
            activation.Unregister(null);
            activate.Dispose();
            tray.Dispose();
            Application.Current.Shutdown();
        }
    }
}
