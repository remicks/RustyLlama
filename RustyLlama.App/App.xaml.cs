using System.Diagnostics;
using System.Security.Principal;
using Forms = System.Windows.Forms;
namespace RustyLlama;

public partial class App : Application
{
    private Mutex? singleton;
    private Forms.NotifyIcon? tray;
    private ContextMenu? trayMenu;
    private System.Drawing.Icon? trayImage;
    internal MainWindow Window { get; private set; } = null!;
    internal ProfileStore Store { get; private set; } = null!;
    internal Preferences Settings { get; private set; } = null!;
    internal ModelServer Server { get; private set; } = null!;
    private bool exiting;
    internal bool IsUiTest { get; private set; }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool uiTest = e.Args.Contains("--ui-test");
        IsUiTest = uiTest;
        var afterUpdate = Array.IndexOf(e.Args, "--after-update");
        if (afterUpdate >= 0 && afterUpdate + 1 < e.Args.Length && int.TryParse(e.Args[afterUpdate + 1], out var previousPid))
        {
            // The previous version is still exiting; wait for it to release the single-instance lock.
            try { using var previous = Process.GetProcessById(previousPid); if (previous.ProcessName.Equals("RustyLlama", StringComparison.OrdinalIgnoreCase)) previous.WaitForExit(30000); }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
        singleton = new Mutex(true, @"Local\RustyLlama-" + WindowsIdentity.GetCurrent().User!.Value + (uiTest ? "-ui-test" : ""), out var created);
        if (!created) { MessageBox.Show("RustyLlama is already running. Open it from the system tray.", "RustyLlama"); Shutdown(); return; }
        try
        {
            var dataIndex = Array.IndexOf(e.Args, "--data-dir");
            if (uiTest && (dataIndex < 0 || dataIndex + 1 >= e.Args.Length)) throw new ArgumentException("UI-only tests require an isolated --data-dir.");
            Store = new ProfileStore(dataIndex >= 0 && dataIndex + 1 < e.Args.Length ? Path.GetFullPath(e.Args[dataIndex + 1]) : null);
            Settings = Store.Load();
            Server = new ModelServer(Store, Settings.GamingMode);
            ThemeManager.Apply(Settings);
            Window = new MainWindow(this);
            MainWindow = Window;
            trayMenu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            MenuItem Item(string title, Action action) { var item = new MenuItem { Header = title }; item.Click += (_, _) => action(); trayMenu.Items.Add(item); return item; }
            Item("Open RustyLlama", () => Window.Reveal());
            var start = Item("Start selected model", async () => await Window.StartSelectedAsync());
            var restart = Item("Restart model", async () => await Window.StartSelectedAsync());
            var stop = Item("Stop model", async () => await Window.StopModelAsync());
            var gaming = Item("Gaming mode", async () => await Window.ToggleGamingModeAsync());
            var sidebar = Item("Sidebar mode", () => Window.ToggleSidebar());
            trayMenu.Items.Add(new Separator());
            Item("Exit and stop model", async () => await ExitAsync());
            tray = new Forms.NotifyIcon { Text = "RustyLlama · Stopped", Icon = System.Drawing.SystemIcons.Application, Visible = true };
            tray.MouseUp += (_, args) => {
                if (args.Button == Forms.MouseButtons.Left) Dispatcher.Invoke(() => { trayMenu.IsOpen = false; Window.ToggleFromTray(); });
                if (args.Button == Forms.MouseButtons.Right) Dispatcher.Invoke(() => {
                    start.IsEnabled = !Server.GamingMode && !Server.IsBusy && !Server.IsReady && Settings.Profiles.Count > 0;
                    restart.IsEnabled = !Server.GamingMode && !Server.IsBusy && Server.IsReady;
                    gaming.IsCheckable = true; gaming.IsChecked = Server.GamingMode;
                    sidebar.IsCheckable = true; sidebar.IsChecked = Window.SidebarActive;
                    stop.IsEnabled = Server.ImageBusy || Server.State is "Ready" or "Starting";
                    trayMenu.IsOpen = true;
                });
            };
            ThemeManager.Applied += RefreshTrayIcon;
            Server.Changed += TrayStateChanged;
            Server.TelemetryChanged += TrayTokensChanged;
            RefreshTrayIcon();
            TrayTokensChanged();
            Server.Changed += TrayTokensChanged;
            SessionEnding += async (_, _) => await ExitAsync(true);
            if (!e.Args.Contains("--tray") && !Settings.StartInTray || uiTest) Window.Reveal();
            if (Settings.AutoStartModel && !Settings.GamingMode && !uiTest && !e.Args.Contains("--smoke-test")) _ = Window.StartSelectedAsync();
            if (!uiTest && !e.Args.Contains("--smoke-test"))
            {
                UpdateInstaller.CleanTrash(AppContext.BaseDirectory);
                var previousIndex = Array.IndexOf(e.Args, "--previous-version");
                if (afterUpdate >= 0) Window.ShowUpdateResult(previousIndex >= 0 && previousIndex + 1 < e.Args.Length ? e.Args[previousIndex + 1] : null);
                _ = Window.CheckForUpdatesInBackgroundAsync();
            }
            if (uiTest)
                Dispatcher.BeginInvoke(async () => {
                    try { await Window.RunUiTestAsync(); File.WriteAllText(Path.Combine(Store.Folder, "ui-result.txt"), "PASS: themes, tray/window behavior, rejected drafts, streaming while hidden, safe code blocks, performance history and Gaming mode. Simulated backend only; no model loaded."); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(Store.Folder, "ui-result.txt"), "FAIL: " + ex); }
                    finally { await ExitAsync(true); }
                });
            if (e.Args.Contains("--smoke-test"))
                Dispatcher.BeginInvoke(async () => {
                    try { await Window.RunSmokeTestAsync(); File.WriteAllText(Path.Combine(Store.Folder, "smoke-result.txt"), "PASS: Embedded chat, authenticated generation, theme/font update, hide/reopen, and model stop."); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(Store.Folder, "smoke-result.txt"), "FAIL: " + ex); }
                    finally { await ExitAsync(true); }
                });
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(Store?.Folder ?? Path.GetTempPath(), "rustyllama-startup-error.log"), ex.ToString()); } catch { }
            if (!e.Args.Contains("--smoke-test") && !uiTest) MessageBox.Show(ex.Message, "RustyLlama startup failed");
            Shutdown(1);
        }
    }
    internal bool Save()
    {
        try { Store.Save(Settings); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Server.Log("Settings could not be saved: " + ex.Message);
            MessageBox.Show("Settings could not be saved. Check free space and folder access.\n" + ex.Message, "RustyLlama");
            return false;
        }
    }
    private TrayLook? trayLook;
    private void RefreshTrayIcon()
    {
        if (tray is null || exiting) return;
        var look = TrayIconFactory.LookFor(Server.State, Server.ImageBusy, Server.Tokens.Phase);
        if (look == trayLook) return; // telemetry ticks often; only redraw when the look changes
        trayLook = look;
        var next = TrayIconFactory.Create(look);
        tray.Icon = next;
        var previous = trayImage; trayImage = next; previous?.Dispose();
    }
    private void TrayStateChanged() => Dispatcher.BeginInvoke(() => {
        RefreshTrayIcon();
        if (Settings.TrayNotifications && !Window.IsVisible && Server.State is "Ready" or "Failed")
            tray?.ShowBalloonTip(3000, "RustyLlama - " + Server.State, Server.Detail, Forms.ToolTipIcon.Info);
    });
    internal void NotifyUpdateAvailable(AvailableUpdate update)
    {
        if (tray is null || exiting) return;
        tray.ShowBalloonTip(5000, "RustyLlama " + update.Version + " is available", "Open RustyLlama > Updates to install it.", Forms.ToolTipIcon.Info);
    }
    private void TrayTokensChanged() => Dispatcher.BeginInvoke(() => {
        RefreshTrayIcon();
        if (tray is not null && !exiting) tray.Text = Server.GamingMode ? "RustyLlama | Gaming mode - model starts paused" : Server.IsReady ? Server.Tokens.Tooltip : "RustyLlama | " + Server.State;
    });
    internal async Task ExitAsync(bool force = false)
    {
        if (exiting) return;
        if (!force && Settings.ConfirmExit && (Server.ImageBusy || Server.State is "Starting" or "Ready") &&
            MessageBox.Show("Exit RustyLlama and stop its running model?", "RustyLlama", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        exiting = true;
        try { if (trayMenu is not null) trayMenu.IsOpen = false; Window.SaveWindowSize(); await Window.PrepareExitAsync(); Window.ReleaseChat(); await Server.DisposeAsync(); }
        finally { ThemeManager.Applied -= RefreshTrayIcon; Server.Changed -= TrayStateChanged; Server.Changed -= TrayTokensChanged; Server.TelemetryChanged -= TrayTokensChanged; tray?.Dispose(); trayImage?.Dispose(); Window.AllowClose = true; Window.Close(); Shutdown(); }
    }
    protected override void OnExit(ExitEventArgs e) { tray?.Dispose(); singleton?.Dispose(); base.OnExit(e); }
}
