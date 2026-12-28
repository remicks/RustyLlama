using System.Diagnostics;
using System.Security.Principal;
using Forms = System.Windows.Forms;
namespace RustyLlama;

public partial class App : Application
{
    private Mutex? singleton;
    private Forms.NotifyIcon? tray;
    private ContextMenu? trayMenu;
    internal ContextMenu? TrayMenu => trayMenu;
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
#if UI_TESTS
        if (e.Args is ["--appearance-fixture", var report])
        {
            Shutdown(AppearanceFixture.Run(report));
            return;
        }
#endif
        // Button, menu and tray handlers are async void: an error none of them expected must not close the app and drop the chat.
        DispatcherUnhandledException += (_, args) => { args.Handled = true; ReportUnexpected(args.Exception, true); };
        TaskScheduler.UnobservedTaskException += (_, args) => { args.SetObserved(); ReportUnexpected(args.Exception, false); };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => { if (args.ExceptionObject is Exception ex) ReportUnexpected(ex, false); };
#if UI_TESTS
        bool uiTest = e.Args.Contains("--ui-test"), smokeTest = e.Args.Contains("--smoke-test");
        bool offscreen = uiTest && e.Args.Contains("--offscreen-broker-ui");
#else
        // Release builds carry no test harness (see Directory.Build.targets), so --ui-test and --smoke-test are ignored.
        bool uiTest = false, smokeTest = false, offscreen = false;
#endif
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
        if (e.Args.Contains("--uninstall"))
        {
            if (!created) MessageBox.Show("RustyLlama is running. Choose Exit and stop model from its tray menu, then uninstall again.", "Uninstall RustyLlama", MessageBoxButton.OK, MessageBoxImage.Information);
            else Uninstall(e.Args.Contains("--quiet"));
            Shutdown(); return;
        }
        if (!created)
        {
            // A sign-in or explicit hidden launch should not interrupt an existing instance.
            if (!uiTest && !e.Args.Contains("--tray") && !e.Args.Contains("--launch-to-tray"))
                MessageBox.Show("RustyLlama is already running. Open it from the system tray.", "RustyLlama");
            Shutdown(); return;
        }
        try
        {
            var dataIndex = Array.IndexOf(e.Args, "--data-dir");
            if (uiTest && (dataIndex < 0 || dataIndex + 1 >= e.Args.Length) && !PortableLayout.IsPortable(AppContext.BaseDirectory)) throw new ArgumentException("UI-only tests require an isolated --data-dir or a portable copy.");
            // A RustyLlama.portable marker next to the EXE keeps settings, models and runtimes in the app folder (USB sticks).
            var portableRoot = dataIndex < 0 && PortableLayout.IsPortable(AppContext.BaseDirectory) ? AppContext.BaseDirectory : null;
            // UI tests of a portable copy keep "this PC" files in a throwaway folder so the real connection file is never touched.
            var testLocal = uiTest && portableRoot is not null ? Path.Combine(portableRoot, "Data", "this-pc-test") : null;
            Store = new ProfileStore(dataIndex >= 0 && dataIndex + 1 < e.Args.Length ? Path.GetFullPath(e.Args[dataIndex + 1]) : null, portableRoot, testLocal);
            Settings = Store.Load();
            // Runtimes installed by the setup EXE are picked up once, only where nothing working is configured yet.
            if (!uiTest && SetupHandoff.Take(Store.Folder) is { } handoff && handoff.ApplyTo(Settings)) Store.Save(Settings);
            Server = new ModelServer(Store, Settings.GamingMode, Settings.ManagedJobs);
            ThemeManager.Apply(Settings);
            Window = new MainWindow(this);
            MainWindow = Window;
            trayMenu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            MenuItem Item(string title, Action action) { var item = new MenuItem { Header = title }; item.Click += (_, _) => action(); trayMenu.Items.Add(item); return item; }
            var toggleWindow = Item(Window.TrayWindowAction, Window.ToggleFromTray);
            var traySettings = Item("Settings", async () => await Window.OpenSettingsFromTrayAsync());
            trayMenu.Items.Add(new Separator());
            var start = Item("Start selected model", async () => await Window.StartSelectedAsync());
            var restart = Item("Restart model", async () => await Window.StartSelectedAsync());
            var stop = Item("Stop model", async () => await Window.StopModelAsync());
            var gaming = Item("Gaming mode", async () => await Window.ToggleGamingModeAsync());
            var sidebar = Item("Sidebar mode", () => { if (!Window.TrayCommandsBlocked) Window.ToggleSidebar(); });
            var overlayItem = Item("Usage overlay", ToggleOverlay);
            Item("Quick chat bar", OpenChatBar);
            trayMenu.Items.Add(new Separator());
            var checkUpdates = Item("Check for updates", async () => { if (!Window.TrayCommandsBlocked) await Window.CheckForUpdatesFromTrayAsync(); });
            Item("Exit and stop model", async () => await ExitAsync());
            tray = new Forms.NotifyIcon { Text = "RustyLlama · Stopped", Icon = System.Drawing.SystemIcons.Application, Visible = !offscreen };
            // NotifyIcon raises MouseUp twice for a double-click; MouseClick excludes the second release.
            tray.MouseClick += (_, args) => {
                if (args.Button == Forms.MouseButtons.Left) Dispatcher.Invoke(() => { trayMenu.IsOpen = false; Window.ToggleFromTray(); });
                if (args.Button == Forms.MouseButtons.Right) Dispatcher.Invoke(() => {
                    toggleWindow.Header = Window.TrayWindowAction;
                    toggleWindow.IsEnabled = traySettings.IsEnabled = sidebar.IsEnabled = checkUpdates.IsEnabled = !Window.TrayCommandsBlocked;
                    start.IsEnabled = !Server.ManagedRestartRequired && !Server.Jobs.Snapshot.Paused && Server.Jobs.Snapshot.Active is null && !Server.GamingMode && !Server.IsBusy && !Server.IsReady && Settings.Profiles.Count > 0;
                    restart.IsEnabled = !Server.ManagedRestartRequired && !Server.Jobs.Snapshot.Paused && Server.Jobs.Snapshot.Active is null && !Server.GamingMode && !Server.IsBusy && Server.IsReady;
                    gaming.IsCheckable = true; gaming.IsChecked = Server.GamingMode;
                    sidebar.IsCheckable = true; sidebar.IsChecked = Window.SidebarActive;
                    overlayItem.IsCheckable = true; overlayItem.IsChecked = Overlay?.IsVisible == true;
                    stop.IsEnabled = Server.ImageBusy || Server.State is "Ready" or "Starting";
                    trayMenu.IsOpen = true;
                });
            };
            ThemeManager.Applied += RefreshTrayIcon;
            Server.Changed += TrayStateChanged;
            Server.TelemetryChanged += TrayTokensChanged;
            RefreshTrayIcon();
            TrayTokensChanged();
            SessionEnding += async (_, _) => await ExitAsync(true);
            if (offscreen)
            {
                Window.WindowStartupLocation = WindowStartupLocation.Manual; Window.ShowActivated = false; Window.ShowInTaskbar = false; Window.Opacity = 0; Window.Topmost = false;
                Window.Left = SystemParameters.VirtualScreenLeft - 20000;
                Window.Top = SystemParameters.VirtualScreenTop - 20000;
                Window.Show();
            }
            else if (uiTest || StartupPresentation.ShouldReveal(e.Args, Settings.StartInTray)) Window.Reveal();
            if (Settings.AutoStartModel && !Settings.GamingMode && !uiTest && !smokeTest) _ = Window.StartSelectedAsync();
            if (!uiTest && !smokeTest)
            {
                UpdateInstaller.CleanTrash(AppContext.BaseDirectory);
                var previousIndex = Array.IndexOf(e.Args, "--previous-version");
                if (afterUpdate >= 0) Window.ShowUpdateResult(previousIndex >= 0 && previousIndex + 1 < e.Args.Length ? e.Args[previousIndex + 1] : null);
                _ = Window.CheckForUpdatesInBackgroundAsync();
                Window.ShowHotkeyProblems(ApplyHotkeys());
                if (Settings.OverlayOnStart) ToggleOverlay();
                if (Settings.SetupWizard is "Pending" or "Later")
                {
                    // A tray launch stays in the tray; postpone the wizard until the user opens the app.
                    Window.IsVisibleChanged += ShowSetupOnReveal;
                    QueueSetupWizard();
                }
            }
#if UI_TESTS
            if (uiTest)
                Dispatcher.BeginInvoke(async () => {
                    try { if (e.Args.Contains("--managed-broker-test")) await Window.RunManagedBrokerUiTestAsync(); else await Window.RunUiTestAsync(); File.WriteAllText(Path.Combine(Store.Folder, "ui-result.txt"), e.Args.Contains("--managed-broker-test") ? "PASS: managed mode Settings, live queue status, native chat queued behind managed text, synthetic text response, Gaming mode stop/no replay. Simulated backend only." : "PASS: themes, tray/window behavior, rejected drafts, streaming while hidden, safe code blocks, performance history and Gaming mode. Simulated backend only; no model loaded."); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(Store.Folder, "ui-result.txt"), "FAIL: " + ex); testExitCode = 1; }
                    finally { await ExitAsync(true); }
                });
            if (smokeTest)
                Dispatcher.BeginInvoke(async () => {
                    try { await Window.RunSmokeTestAsync(); File.WriteAllText(Path.Combine(Store.Folder, "smoke-result.txt"), "PASS: Embedded chat, authenticated generation, theme/font update, hide/reopen, and model stop."); }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(Store.Folder, "smoke-result.txt"), "FAIL: " + ex); testExitCode = 1; }
                    finally { await ExitAsync(true); }
                });
#endif
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(Store?.Folder ?? Path.GetTempPath(), "rustyllama-startup-error.log"), ex.ToString()); } catch { }
            if (!smokeTest && !uiTest) MessageBox.Show(ex.Message, "RustyLlama startup failed");
            Shutdown(1);
        }
    }
    private bool setupWizardQueued;
    private void ShowSetupOnReveal(object sender, DependencyPropertyChangedEventArgs e) => QueueSetupWizard();
    private void QueueSetupWizard()
    {
        if (!Window.IsVisible || setupWizardQueued) return;
        setupWizardQueued = true;
        Dispatcher.BeginInvoke(async () =>
        {
            setupWizardQueued = false;
            if (!Window.IsVisible || exiting) return;
            Window.IsVisibleChanged -= ShowSetupOnReveal;
            if (Settings.SetupWizard is "Pending" or "Later") await Window.RunSetupWizardAsync();
        });
    }
    private int reportingUnexpected;
    private readonly object errorLog = new();
    /// <summary>Logs an unexpected error (never chat text or keys: only the exception) and, on the UI thread, tells the user once.</summary>
    private void ReportUnexpected(Exception ex, bool notify)
    {
        try
        {
            var folder = Store?.Folder ?? Path.GetTempPath();
            var path = Path.Combine(folder, "rustyllama-errors.log");
            // UI and background threads can fail at once: one writer at a time keeps entries whole and the size check honest.
            lock (errorLog) { if (!File.Exists(path) || new FileInfo(path).Length < 1_000_000) File.AppendAllText(path, DateTimeOffset.Now.ToString("o") + " " + ex + Environment.NewLine); }
            Server?.Log("Unexpected error: " + ex.GetType().Name + ": " + ex.Message);
        }
        catch (Exception logFailure) when (logFailure is IOException or UnauthorizedAccessException) { }
        if (!notify || IsUiTest || Interlocked.Exchange(ref reportingUnexpected, 1) != 0) return;
        try { MessageBox.Show("Something went wrong, but RustyLlama is still running:\n" + ex.Message + "\n\nDetails were saved to rustyllama-errors.log in the RustyLlama data folder.", "RustyLlama", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { Interlocked.Exchange(ref reportingUnexpected, 0); }
    }
    /// <summary>Runs from the Windows "Installed apps" entry: removes this install, and optionally the user's RustyLlama data.</summary>
    private static void Uninstall(bool quiet)
    {
        var folder = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RustyLlama");
        // Only the folder that setup registered can be uninstalled; portable copies are simply deleted by the user.
        if (!string.Equals(new Installation().ExistingFolder()?.TrimEnd('\\'), folder, StringComparison.OrdinalIgnoreCase))
        { if (!quiet) MessageBox.Show("This copy of RustyLlama wasn't installed with setup, so there is nothing to uninstall. Exit it and delete its folder to remove it:\n" + folder, "Uninstall RustyLlama"); return; }
        if (!quiet && MessageBox.Show("Remove RustyLlama from this PC?\n\nThis removes RustyLlama's program files from:\n" + folder + "\n\nOther files in that folder and your downloaded models (in Documents\\RustyLlama\\Models by default) are kept.",
                "Uninstall RustyLlama", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        bool removeData = !quiet && MessageBox.Show("Also delete your RustyLlama settings, model profiles, generated images and downloaded runtimes?\n\n" + data,
                "Uninstall RustyLlama", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        try
        {
            Environment.CurrentDirectory = Path.GetTempPath();
            new Installation().Uninstall(folder, Installation.TrashFolderFor(folder));
            if (removeData && Directory.Exists(data)) Directory.Delete(data, true);
            if (!quiet) MessageBox.Show("RustyLlama was removed." + (removeData ? "" : " Your settings were kept in case you reinstall."), "Uninstall RustyLlama");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { if (!quiet) MessageBox.Show("RustyLlama could not be fully removed: " + ex.Message, "Uninstall RustyLlama", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    internal bool Save() => TrySave(Settings, showError: true);

    internal bool CommitSettingsEdit(Preferences candidate)
    {
        if (!TrySave(candidate, showError: false)) return false;
        Settings = candidate;
        return true;
    }

    internal bool TrySave(Preferences candidate, bool showError)
    {
        try { Store.Save(candidate); Server?.NotifySavedConfiguration(candidate); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Server.Log("Settings could not be saved: " + ex.Message);
            if (showError) MessageBox.Show("Settings could not be saved. Check free space and folder access.\n" + ex.Message, "RustyLlama");
            return false;
        }
    }
    private TrayLook? trayLook;
    private void RefreshTrayIcon()
    {
        if (tray is null || exiting) return;
        var look = TrayIconFactory.LookFor(Window.ExternalSelected ? "Ready" : Server.State, Server.ImageBusy, Window.ExternalSelected ? Window.ExternalTokens.Phase : Server.Tokens.Phase);
        if (look == trayLook) return; // telemetry ticks often; only redraw when the look changes
        trayLook = look;
        var next = TrayIconFactory.Create(look);
        tray.Icon = next;
        var previous = trayImage; trayImage = next; previous?.Dispose();
    }
    /// <summary>One dispatch per server state change: icon, tooltip and the optional balloon.</summary>
    private void TrayStateChanged() => Dispatcher.BeginInvoke(() => {
        RefreshTrayIcon(); RefreshTrayText();
        if (Settings.TrayNotifications && !Window.IsVisible && Server.State is "Ready" or "Failed")
            tray?.ShowBalloonTip(3000, "RustyLlama · " + Server.State, Server.Detail, Forms.ToolTipIcon.Info);
    });
    internal UsageOverlay? Overlay { get; private set; }
    internal ChatBarWindow? ChatBar { get; private set; }
    private HotkeyManager? hotkeys;
    private const int OverlayHotkeyId = 1, ChatBarHotkeyId = 2;
    internal void ToggleOverlay()
    {
        if (exiting) return;
        Overlay ??= new UsageOverlay(this);
        if (Overlay.IsVisible) Overlay.Hide(); else Overlay.ShowOverlay();
    }
    internal void OpenChatBar() { if (exiting) return; ChatBar ??= new ChatBarWindow(this); ChatBar.Toggle(); }
    /// <summary>Registers the overlay and chat bar shortcuts from settings; returns problems to show the user.</summary>
    internal List<string> ApplyHotkeys()
    {
        var problems = new List<string>();
        if (IsUiTest) return problems; // isolated tests must not claim system-wide shortcuts
        try { hotkeys ??= new HotkeyManager(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { problems.Add("Shortcuts are unavailable: " + ex.Message); return problems; }
        if (hotkeys.Set(OverlayHotkeyId, Settings.OverlayHotkey, () => Dispatcher.BeginInvoke(ToggleOverlay)) is { } a) problems.Add("Overlay: " + a);
        if (hotkeys.Set(ChatBarHotkeyId, Settings.ChatBarEnabled ? Settings.ChatBarHotkey : "None", () => Dispatcher.BeginInvoke(OpenChatBar)) is { } b) problems.Add("Chat bar: " + b);
        return problems;
    }
    internal void NotifyUpdateAvailable(AvailableUpdate update)
    {
        if (tray is null || exiting) return;
        tray.ShowBalloonTip(5000, "RustyLlama " + update.Version + " is available", "Open RustyLlama > Updates to install it.", Forms.ToolTipIcon.Info);
    }
    internal void ExternalTokensChanged() => TrayTokensChanged();
    private void TrayTokensChanged() => Dispatcher.BeginInvoke(() => { RefreshTrayIcon(); RefreshTrayText(); });
    private void RefreshTrayText()
    {
        if (tray is not null && !exiting) tray.Text = Server.GamingMode ? "RustyLlama · Gaming mode · model starts paused" : Window.ExternalSelected ? Window.ExternalTokens.Tooltip : Server.IsReady ? Server.Tokens.Tooltip : "RustyLlama | " + Server.State;
    }
    /// <summary>Non-zero when a --ui-test or --smoke-test run failed, so scripts can't mistake a failure for a pass.</summary>
#if UI_TESTS
    private int testExitCode;
#else
    private const int testExitCode = 0;
#endif
    internal async Task ExitAsync(bool force = false)
    {
        if (exiting) return;
        if (!force && Settings.ConfirmExit && (Server.ImageBusy || Server.State is "Starting" or "Ready") &&
            MessageBox.Show("Exit RustyLlama and stop its running model?", "RustyLlama", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        exiting = true;
        try { if (trayMenu is not null) trayMenu.IsOpen = false; Window.SaveWindowSize(); await Window.PrepareExitAsync(); Window.ReleaseChat(); await Server.DisposeAsync(); }
        finally { hotkeys?.Dispose(); hotkeys = null; Overlay?.Close(); ChatBar?.Close(); ThemeManager.Applied -= RefreshTrayIcon; Server.Changed -= TrayStateChanged; Server.TelemetryChanged -= TrayTokensChanged; tray?.Dispose(); trayImage?.Dispose(); Window.AllowClose = true; Window.Close(); Shutdown(testExitCode); }
    }
    protected override void OnExit(ExitEventArgs e) { tray?.Dispose(); singleton?.Dispose(); base.OnExit(e); }
}
