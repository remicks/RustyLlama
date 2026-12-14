using System.Runtime.InteropServices;

namespace RustyLlama;

public partial class MainWindow
{
    private async void HelpClick(object sender, RoutedEventArgs e) => await NavigateAsync("Help");

    private void RefreshHelp()
    {
        HelpVersion.Text = "Version " + UpdateService.Current + " · " +
            (app.Settings.IncludePreviewReleases ? "Stable and preview updates" : "Stable updates");
        HelpDestination.Text = "Selected chat destination: " + (ExternalSelected ? "Connected server" :
            CloudSelected ? "Cloud provider" : "Managed local");
    }

    private async void PreviewDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        if (currentPage != "Help") await NavigateAsync("Help");
        if (currentPage != "Help") return;
        DiagnosticsPreview.Text = BuildDiagnostics();
        DiagnosticsStatus.Text = "";
        DiagnosticsPreviewPanel.Visibility = Visibility.Visible;
        DiagnosticsPreview.Focus();
        DiagnosticsPreview.BringIntoView();
    }

    private void CopyIssueLinkClick(object sender, RoutedEventArgs e) => CopyLink("https://github.com/remicks/RustyLlama/issues");

    private void CloseDiagnosticsClick(object sender, RoutedEventArgs e) => ClearDiagnosticsPreview();

    private void ClearDiagnosticsPreview()
    {
        DiagnosticsPreviewPanel.Visibility = Visibility.Collapsed;
        DiagnosticsPreview.Text = "";
        DiagnosticsStatus.Text = "";
    }

    private void CopyDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        if (currentPage != "Help" || DiagnosticsPreviewPanel.Visibility != Visibility.Visible || app.IsUiTest) return;
        try
        {
            Clipboard.SetText(DiagnosticsPreview.Text);
            DiagnosticsStatus.Text = "Copied the preview to the clipboard. Nothing was uploaded.";
        }
        catch (COMException) { DiagnosticsStatus.Text = "Clipboard is busy. Try again."; }
    }
}
