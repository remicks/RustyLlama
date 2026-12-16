namespace RustyLlama;

public partial class SetupApp : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (QuietUpdate.IsRequested(e.Args))
        {
            Shutdown(QuietUpdate.Run(e.Args));
            return;
        }
        // Click handlers are async void: an error none of them expected shows a message instead of a raw .NET crash dialog,
        // which could otherwise appear after the files were copied but before setup finished.
        DispatcherUnhandledException += (_, args) => { args.Handled = true; ShowUnexpected(MainWindow, args.Exception); };
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();
        // The installer follows the Windows light/dark setting; the user's own choice lives in the app and is not read here.
        ThemeManager.Apply(new Preferences { ThemeMode = "System" });
#if UI_TESTS
        string? Arg(string name) { var i = Array.IndexOf(e.Args, name); return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null; }
        var window = new SetupWindow(payloadOverride: Arg("--payload"), uiTestFolder: Arg("--ui-test"));
#else
        // --payload and --ui-test exist only in test builds, so a shipped installer installs only the app it carries.
        var window = new SetupWindow(payloadOverride: null, uiTestFolder: null);
#endif
        MainWindow = window;
        window.Show();
    }
    private static int showing;
    /// <summary>Tells the user about an unexpected error once at a time and keeps setup open, so they can retry or cancel.</summary>
    internal static void ShowUnexpected(Window? owner, Exception ex)
    {
        if (Interlocked.Exchange(ref showing, 1) != 0) return;
        try
        {
            var text = "Setup ran into a problem it didn't expect:\n" + ex.Message + "\n\nYou can try again, or cancel and run setup again later.";
            if (owner is { IsLoaded: true }) MessageBox.Show(owner, text, "RustyLlama setup", MessageBoxButton.OK, MessageBoxImage.Warning);
            else MessageBox.Show(text, "RustyLlama setup", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Interlocked.Exchange(ref showing, 0); }
    }
}
