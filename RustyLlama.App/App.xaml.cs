using System.Diagnostics;
using System.Security.Principal;
using Forms = System.Windows.Forms;
namespace RustyLlama;

public partial class App : Application
{
    private Mutex? singleton;
    private Forms.NotifyIcon? tray;
    private ContextMenu? trayMenu;
    internal MainWindow Window { get; private set; } = null!;
    internal ProfileStore Store { get; private set; } = null!;
    internal Preferences Settings { get; private set; } = null!;
    internal ModelServer Server { get; private set; } = null!;
    private bool exiting;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        singleton = new Mutex(true, @"Local\RustyLlama-" + WindowsIdentity.GetCurrent().User!.Value, out var created);
        if (!created) { MessageBox.Show("RustyLlama is already running. Open it from the system tray.", "RustyLlama"); Shutdown(); return; }
        try
        {
            var dataIndex = Array.IndexOf(e.Args, "--data-dir");
            Store = new ProfileStore(dataIndex >= 0 && dataIndex + 1 < e.Args.Length ? Path.GetFullPath(e.Args[dataIndex + 1]) : null);
            Settings = Store.Load();
            Server = new ModelServer(Store);
            ThemeManager.Apply(Settings);
            Window = new MainWindow(this);
            MainWindow = Window;
            trayMenu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            MenuItem Item(string title, Action action) { var item = new MenuItem { Header = title }; item.Click += (_, _) => action(); trayMenu.Items.Add(item); return item; }
            Item("Open chat", () => Window.Reveal());
            var start = Item("Start selected model", async () => await Window.StartSelectedAsync());
            var restart = Item("Restart model", async () => await Window.StartSelectedAsync());
            var stop = Item("Stop model", async () => await Window.StopModelAsync());
            trayMenu.Items.Add(new Separator());
            Item("Exit and stop model", async () => await ExitAsync());
            tray = new Forms.NotifyIcon { Text = "RustyLlama · Stopped", Icon = System.Drawing.SystemIcons.Application, Visible = true };
            tray.MouseUp += (_, args) => {
                if (args.Button == Forms.MouseButtons.Right) Dispatcher.Invoke(() => {
                    start.IsEnabled = !Server.IsBusy && !Server.IsReady && Settings.Profiles.Count > 0;
                    restart.IsEnabled = !Server.IsBusy && Server.IsReady;
                    stop.IsEnabled = Server.State is "Ready" or "Starting";
                    trayMenu.IsOpen = true;
                });
            };
            tray.DoubleClick += (_, _) => Dispatcher.Invoke(() => Window.Reveal());
            Server.Changed += () => Dispatcher.BeginInvoke(() => { if (tray is not null) tray.Text = "RustyLlama · " + Server.State; });
            SessionEnding += async (_, _) => await ExitAsync();
            if (!e.Args.Contains("--tray")) Window.Reveal();
            if (e.Args.Contains("--smoke-test"))
                Dispatcher.BeginInvoke(async () => {
                    try { await Window.RunSmokeTestAsync(); File.WriteAllText(Path.Combine(Store.Folder, "smoke-result.txt"), "PASS: Embedded chat, authenticated generation, theme/font update, hide/reopen, and model stop."); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(Store.Folder, "smoke-result.txt"), "FAIL: " + ex); }
                    finally { await ExitAsync(); }
                });
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(Store?.Folder ?? Path.GetTempPath(), "rustyllama-startup-error.log"), ex.ToString()); } catch { }
            if (!e.Args.Contains("--smoke-test")) MessageBox.Show(ex.Message, "RustyLlama startup failed");
            Shutdown(1);
        }
    }
    internal void Save() => Store.Save(Settings);
    internal async Task ExitAsync()
    {
        if (exiting) return;
        exiting = true;
        try { if (trayMenu is not null) trayMenu.IsOpen = false; Window.ReleaseChat(); await Server.DisposeAsync(); }
        finally { tray?.Dispose(); Window.AllowClose = true; Window.Close(); Shutdown(); }
    }
    protected override void OnExit(ExitEventArgs e) { tray?.Dispose(); singleton?.Dispose(); base.OnExit(e); }
}
