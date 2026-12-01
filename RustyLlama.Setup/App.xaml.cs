namespace RustyLlama;

public partial class SetupApp : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Default theme of the app; the user's own choice lives in the app and is not read here.
        ThemeManager.Apply(new Preferences());
        string? Arg(string name) { var i = Array.IndexOf(e.Args, name); return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null; }
        var window = new SetupWindow(payloadOverride: Arg("--payload"), uiTestFolder: Arg("--ui-test"));
        MainWindow = window;
        window.Show();
    }
}
