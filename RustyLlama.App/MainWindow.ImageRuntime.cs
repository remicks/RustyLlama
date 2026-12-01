using System.Net.Http;
namespace RustyLlama;

public partial class MainWindow
{
    private CancellationTokenSource? imageRuntimeInstall;
    private bool HasImageRuntime => File.Exists(ImageRuntimeBox.Text.Trim());
    private RuntimeOffer ImageRuntimeOffer => RuntimeCatalog.Get(ImageBackendPicker.SelectedItem as string == "CPU" ? "sd-cpu" : "sd-vulkan");
    /// <summary>Shows the install banner whenever no image runtime is set, with the size of the build for the chosen compute.</summary>
    private void RefreshImageRuntimeBanner()
    {
        if (imageRuntimeInstall is not null) return;
        ImageRuntimeBanner.Visibility = HasImageRuntime ? Visibility.Collapsed : Visibility.Visible;
        var offer = ImageRuntimeOffer;
        InstallImageRuntimeButton.Content = $"Install image runtime ({offer.Backend}, {AppCopy.Size(offer.Bytes)})";
    }
    private void ImageRuntimeChanged(object sender, TextChangedEventArgs e) => RefreshImageRuntimeBanner();
    private void ImageBackendChanged(object sender, SelectionChangedEventArgs e) { if (!initializing) RefreshImageRuntimeBanner(); }
    private async void InstallImageRuntimeClick(object sender, RoutedEventArgs e) => await InstallImageRuntimeAsync();
    /// <summary>Downloads and verifies the official stable-diffusion.cpp build, then saves it as the image runtime. Clicking again cancels.</summary>
    internal async Task<bool> InstallImageRuntimeAsync()
    {
        if (imageRuntimeInstall is not null) { imageRuntimeInstall.Cancel(); return false; }
        var offer = ImageRuntimeOffer;
        imageRuntimeInstall = new CancellationTokenSource();
        ImageRuntimeBanner.Visibility = Visibility.Visible; ImageRuntimeProgress.Visibility = Visibility.Visible; ImageRuntimeProgress.Value = 0;
        InstallImageRuntimeButton.Content = "Cancel"; ReinstallImageRuntimeButton.IsEnabled = false; GenerateImageButton.IsEnabled = false;
        try
        {
            using var installer = new RuntimeInstaller();
            var progress = new Progress<DownloadProgress>(p =>
            {
                ImageRuntimeProgress.Value = p.Percent;
                ImageStatus.Text = ImageRuntimeBannerText.Text = $"{p.Stage} · {p.Percent:0}% · {AppCopy.Size(p.Received)} of {AppCopy.Size(p.Total)}";
            });
            var installed = await installer.InstallAsync(offer, RuntimeRoot, progress, imageRuntimeInstall.Token);
            ImageRuntimeBox.Text = installed.Executable; SaveImageSetup();
            ImageStatus.Text = offer.Title + " is installed and verified. Press Generate image.";
            return true;
        }
        catch (OperationCanceledException) { ImageStatus.Text = "Image runtime install cancelled. Nothing partial was kept."; return false; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or ArgumentException or UnauthorizedAccessException)
        { ImageStatus.Text = "The image runtime could not be installed: " + ex.Message; return false; }
        finally
        {
            imageRuntimeInstall.Dispose(); imageRuntimeInstall = null;
            ImageRuntimeProgress.Visibility = Visibility.Collapsed; ReinstallImageRuntimeButton.IsEnabled = true;
            GenerateImageButton.IsEnabled = !app.Server.GamingMode && !app.Server.IsBusy;
            ImageRuntimeBannerText.Text = "Install the official stable-diffusion.cpp build for your graphics card. It is checked against a pinned SHA-256 hash before use.";
            RefreshImageRuntimeBanner();
        }
    }
    /// <summary>Generating without a runtime offers to install one first; returns false if the user declines or it fails.</summary>
    private async Task<bool> EnsureImageRuntimeAsync()
    {
        if (HasImageRuntime) return true;
        var offer = ImageRuntimeOffer;
        if (MessageBox.Show(this, $"No image runtime is installed yet.\n\nDownload and install the official stable-diffusion.cpp {offer.Backend} build ({AppCopy.Size(offer.Bytes)}) now? It is checked against a pinned SHA-256 hash before use.",
                "Install image runtime", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
        return await InstallImageRuntimeAsync();
    }
}
