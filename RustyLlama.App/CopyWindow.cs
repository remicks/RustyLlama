using System.Diagnostics;
using Microsoft.Win32;
namespace RustyLlama;

public enum CopyMode { CopyToFolder, SwitchToPortable, InstallOnThisPc }

/// <summary>Copies RustyLlama with chosen models and runtimes to a USB stick or folder, or switches between installed and portable.</summary>
internal sealed class CopyWindow : Window
{
    private readonly App app; private readonly CopyMode mode;
    private readonly string appFolder = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
    private readonly ComboBox drive = new();
    private readonly TextBox destination = new();
    private readonly StackPanel itemsPanel = new();
    private readonly List<(CheckBox Box, CopyItem Item)> items = [];
    private readonly TextBlock summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) };
    private readonly ProgressBar bar = new() { Height = 6, Maximum = 100, Margin = new(0, 10, 0, 6), Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly CheckBox removeInstalled = new() { Content = "Uninstall the installed copy afterwards (your models stay where they are)" };
    private readonly CheckBox openAfter = new() { Content = "Switch to the new copy when done (RustyLlama restarts)", IsChecked = true };
    private readonly CheckBox startMenu = new() { Content = "Start menu shortcut", IsChecked = true }, desktop = new() { Content = "Desktop shortcut", IsChecked = true };
    private readonly Button go = new() { MinWidth = 120 }, cancel = new() { Content = "Close" }, openFolder = new() { Content = "Open folder", Visibility = Visibility.Collapsed };
    private CancellationTokenSource? work;
    internal string Result { get; private set; } = "";

    internal CopyWindow(App app, CopyMode mode)
    {
        this.app = app; this.mode = mode;
        Title = mode switch { CopyMode.InstallOnThisPc => "Install RustyLlama on this PC", CopyMode.SwitchToPortable => "Switch to a portable copy", _ => "Copy RustyLlama to a USB stick or folder" };
        Width = 640; Height = 640; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        SourceInitialized += (_, _) => ThemeManager.TitleBar(this);
        var root = new DockPanel { Margin = new(26, 22, 26, 20) };
        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = Title, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 6) });
        top.Children.Add(Muted(mode switch
        {
            CopyMode.InstallOnThisPc => "Installs this copy for your Windows account in " + Installation.DefaultFolder + " with shortcuts and an Installed apps entry. Settings, chosen models and runtimes are copied to this PC. The portable copy is left as it is.",
            CopyMode.SwitchToPortable => "Makes a portable copy that keeps its settings, models and runtimes in its own folder, then switches to it. Good for a USB stick or a second drive.",
            _ => "Makes a portable copy that runs on any Windows PC: plug the stick in and run RustyLlama.exe. Settings, the models and runtimes you pick travel with it.",
        }));
        if (mode != CopyMode.InstallOnThisPc)
        {
            top.Children.Add(Label("Drive"));
            drive.ItemsSource = Drives(); drive.SelectionChanged += (_, _) => { if (drive.SelectedItem is DriveChoice d) destination.Text = Path.Combine(d.Root, "RustyLlama"); UpdateSummary(); };
            top.Children.Add(drive);
            top.Children.Add(Label("Folder"));
            var browse = new Button { Content = "Browse…", Margin = new(8, 0, 0, 0) };
            browse.Click += (_, _) => { var d = new OpenFolderDialog { Title = "Choose where to put RustyLlama" }; if (d.ShowDialog(this) == true) { destination.Text = Path.Combine(d.FolderName, "RustyLlama"); UpdateSummary(); } };
            var row = new DockPanel(); DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse); row.Children.Add(destination); top.Children.Add(row);
            destination.TextChanged += (_, _) => UpdateSummary();
        }
        top.Children.Add(Label("Include"));
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);

        var bottom = new StackPanel();
        bottom.Children.Add(summary);
        if (mode == CopyMode.SwitchToPortable)
        {
            bool installed = new Installation().ExistingFolder()?.TrimEnd('\\').Equals(appFolder, StringComparison.OrdinalIgnoreCase) == true;
            removeInstalled.IsEnabled = installed; removeInstalled.Style = openAfter.Style = (Style)Application.Current.Resources["SettingSwitch"];
            removeInstalled.Margin = openAfter.Margin = new(0, 10, 0, 0); bottom.Children.Add(openAfter); if (installed) bottom.Children.Add(removeInstalled);
        }
        if (mode == CopyMode.InstallOnThisPc)
        {
            foreach (var b in new[] { startMenu, desktop }) { b.Style = (Style)Application.Current.Resources["SettingSwitch"]; b.Margin = new(0, 10, 0, 0); bottom.Children.Add(b); }
            if (File.Exists(Path.Combine(ProfileStore.DefaultLocalFolder, "settings.json"))) bottom.Children.Add(Muted("RustyLlama settings already on this PC will be replaced by this copy's settings."));
        }
        bottom.Children.Add(bar); bottom.Children.Add(status);
        go.Content = mode switch { CopyMode.InstallOnThisPc => "Install", CopyMode.SwitchToPortable => "Make portable copy", _ => "Copy" };
        go.Style = (Style)Application.Current.Resources["PrimaryButton"];
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        buttons.Children.Add(openFolder); buttons.Children.Add(cancel); buttons.Children.Add(go);
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = itemsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        var runtimeRoot = app.Window.RuntimeRoot;
        foreach (var item in AppCopy.Candidates(app.Settings, runtimeRoot))
        {
            var box = new CheckBox { Content = item.ToString(), IsChecked = true, Margin = new(0, 0, 0, 8), Style = (Style)Application.Current.Resources["SettingSwitch"] };
            box.Click += (_, _) => UpdateSummary(); items.Add((box, item)); itemsPanel.Children.Add(box);
        }
        if (items.Count == 0) itemsPanel.Children.Add(Muted("No models or runtimes are set up yet; only the app and settings will be copied."));
        if (mode != CopyMode.InstallOnThisPc) drive.SelectedIndex = drive.Items.Count > 0 ? 0 : -1;
        go.Click += async (_, _) => await RunAsync();
        cancel.Click += (_, _) => { if (work is not null) work.Cancel(); else Close(); };
        openFolder.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Result } })?.Dispose();
        Closing += (_, e) => { if (work is not null) { e.Cancel = true; work.Cancel(); } };
        UpdateSummary();
    }
    private sealed record DriveChoice(string Root, string Label) { public override string ToString() => Label; }
    private static List<DriveChoice> Drives()
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        return DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Removable or DriveType.Fixed)
            .OrderBy(d => d.DriveType == DriveType.Removable ? 0 : d.Name == system ? 2 : 1)
            .Select(d => new DriveChoice(d.Name, $"{d.Name.TrimEnd('\\')}  {(string.IsNullOrEmpty(d.VolumeLabel) ? "" : d.VolumeLabel + " · ")}{(d.DriveType == DriveType.Removable ? "USB / removable" : "Drive")} · {AppCopy.Size(d.AvailableFreeSpace)} free")).ToList();
    }
    private static TextBlock Label(string text) => new() { Text = text, Margin = new(0, 12, 0, 6), FontWeight = FontWeights.SemiBold };
    private static TextBlock Muted(string text) { var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0, 4, 0, 0) }; t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); return t; }
    private CopyTarget Target() => mode == CopyMode.InstallOnThisPc ? CopyTarget.Installed() : CopyTarget.Portable(destination.Text.Trim());
    private void UpdateSummary()
    {
        long bytes = AppCopy.ProgramBytes(appFolder) + items.Where(i => i.Box.IsChecked == true).Sum(i => i.Item.Bytes);
        string free = "";
        try { var t = Target(); var root = Path.GetPathRoot(t.ProgramFolder); if (!string.IsNullOrEmpty(root)) free = " · " + AppCopy.Size(new DriveInfo(root).AvailableFreeSpace) + " free on " + root.TrimEnd('\\'); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { }
        summary.Text = "About " + AppCopy.Size(bytes) + " to copy" + free;
    }
    private async Task RunAsync()
    {
        CopyTarget target;
        try { target = Target(); AppCopy.Validate(appFolder, target); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or NotSupportedException) { status.Text = ex.Message; return; }
        if (mode != CopyMode.CopyToFolder && openAfter.IsChecked != false && (app.Server.IsReady || app.Server.ImageBusy) &&
            MessageBox.Show(this, "RustyLlama will restart from the new copy, which stops the running model. Continue?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        work = new CancellationTokenSource(); go.IsEnabled = false; cancel.Content = "Cancel"; bar.Visibility = Visibility.Visible; openFolder.Visibility = Visibility.Collapsed;
        try
        {
            var chosen = items.Where(i => i.Box.IsChecked == true).Select(i => i.Item).ToList();
            var progress = new Progress<DownloadProgress>(p => { bar.Value = p.Percent; status.Text = $"{p.Stage} · {p.Percent:0}% · {AppCopy.Size(p.Received)} of {AppCopy.Size(p.Total)}"; });
            await AppCopy.CopyAsync(appFolder, app.Settings, target, chosen, progress, work.Token);
            Result = target.ProgramFolder;
            if (mode == CopyMode.InstallOnThisPc)
            {
                var install = new Installation();
                install.Register(target.ProgramFolder, AppCopy.ProgramBytes(target.ProgramFolder));
                install.CreateShortcuts(target.ProgramFolder, startMenu.IsChecked == true, desktop.IsChecked == true);
            }
            status.Text = mode switch
            {
                CopyMode.CopyToFolder => "Done. On another PC, open " + target.ProgramFolder + " and run RustyLlama.exe. It keeps its settings, models and runtimes in that folder.",
                CopyMode.SwitchToPortable => "Portable copy ready in " + target.ProgramFolder + ".",
                _ => "Installed in " + target.ProgramFolder + ".",
            };
            openFolder.Visibility = Visibility.Visible;
            if (mode != CopyMode.CopyToFolder && openAfter.IsChecked != false) await SwitchToAsync(target.ProgramFolder);
        }
        catch (OperationCanceledException) { status.Text = "Cancelled. Nothing partial was left behind."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { status.Text = "Could not finish: " + ex.Message + " Files created by this copy were removed."; }
        finally { work?.Dispose(); work = null; go.IsEnabled = true; cancel.Content = "Close"; }
    }
    /// <summary>UI tests: copy only the app (no models or runtimes) into <paramref name="folder"/>.</summary>
    internal Task CopyAppOnlyForTestAsync(string folder) { destination.Text = folder; foreach (var (box, _) in items) box.IsChecked = false; return RunAsync(); }
    internal string StatusText => status.Text;
    /// <summary>Starts the new copy (it waits for this one to exit), optionally uninstalls this installed copy, then exits.</summary>
    private async Task SwitchToAsync(string folder)
    {
        var exe = Path.Combine(folder, "RustyLlama.exe");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = folder };
        info.ArgumentList.Add("--after-update"); info.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(info)?.Dispose();
        if (removeInstalled.IsChecked == true && removeInstalled.IsEnabled)
            try { Environment.CurrentDirectory = Path.GetTempPath(); new Installation().Uninstall(appFolder, Path.Combine(Path.GetTempPath(), "RustyLlama-uninstall-" + Guid.NewGuid().ToString("N"))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { MessageBox.Show(this, "The installed copy could not be removed: " + ex.Message + "\nUse Windows Settings > Apps to uninstall it.", Title); }
        work?.Dispose(); work = null; // the copy is finished; let the window close
        Close();
        await app.ExitAsync(true);
    }
}
