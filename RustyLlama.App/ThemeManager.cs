using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
namespace RustyLlama;

internal static class ThemeManager
{
    public static event Action? Applied;
    public static ThemePalette Palette { get; private set; } = ThemeCatalog.Surfaces("Midnight Purple", true);
    public static string Accent { get; private set; } = "#D58AFF";
    public static bool Dark { get; private set; } = true;
    /// <summary>The app's fonts ship once, as loose files in Chat\fonts, which the chat page uses too. Only Barlow is also
    /// embedded (in the app and in setup, which has no Chat folder), so a missing folder still gets the default font.</summary>
    private static FontFamily BundledFont(string name)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Chat", "fonts");
        return Directory.Exists(folder)
            ? new FontFamily(new Uri(folder + Path.DirectorySeparatorChar), "./#" + name)
            : new FontFamily(new Uri("pack://application:,,,/"), "./Fonts/#" + name);
    }
    public static void Apply(Preferences settings)
    {
        bool systemDark = false;
        try { using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"); systemDark = key?.GetValue("AppsUseLightTheme") is int n && n == 0; } catch { }
        Dark = settings.ThemeMode == "Dark" || settings.ThemeMode == "System" && systemDark;
        Palette = ThemeCatalog.Surfaces(settings.AccentName, Dark);
        Accent = ThemeCatalog.Accent(settings.AccentName, settings.CustomAccent);
        void Set(string key, string hex) { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); Application.Current.Resources[key] = brush; }
        Set("WindowBrush", Palette.Window); Set("SurfaceBrush", Palette.Surface); Set("RaisedBrush", Palette.Raised);
        Set("TextBrush", Palette.Text);
        bool hasArtwork = ThemeCatalog.Find(settings.AccentName)?.Background is not null;
        Set("MutedBrush", hasArtwork ? ThemeCatalog.ReadableAccent(Palette.Muted, WorstPhotoCanvas(Palette.Window, Dark)) : Palette.Muted);
        Set("BorderBrush", Palette.Border);
        Set("SubtleBorderBrush", Palette.SubtleBorder); Set("HoverBrush", Palette.Hover); Set("SelectionBrush", Palette.Selection);
        Set("SelectedTextBrush", Palette.Text); Set("SwitchOffBrush", Palette.SwitchOff); Set("SwitchThumbBrush", "#FFFFFF");
        Set("AccentBrush", Accent); Set("AccentTextBrush", ThemeCatalog.ReadableAccent(Accent, Palette.Surface)); Set("OnAccentBrush", ThemeCatalog.OnAccent(Accent));
        // Status colours: one meaning each, readable on both surfaces.
        Set("SuccessBrush", Dark ? "#5BC48A" : "#1E7F4B"); Set("WarningBrush", Dark ? "#E0B44C" : "#8A5A00"); Set("ErrorBrush", Dark ? "#F08A9B" : "#B3261E");
        var fontName = FontCatalog.Normalize(settings.UiFont);
        var font = FontCatalog.IsWindowsFont(fontName)
            ? new FontFamily(fontName == "Windows system" ? "Segoe UI Variable Text, Segoe UI" : fontName + ", Segoe UI")
            : BundledFont(fontName);
        Application.Current.Resources["UiFontFamily"] = font; Application.Current.Resources["HeadingFontFamily"] = font;
        if (SystemParameters.HighContrast)
        {
            foreach (var name in new[] { "WindowBrush", "SurfaceBrush", "RaisedBrush" }) Application.Current.Resources[name] = SystemColors.WindowBrush;
            foreach (var name in new[] { "TextBrush", "MutedBrush", "AccentTextBrush", "BorderBrush", "SubtleBorderBrush", "SuccessBrush", "WarningBrush", "ErrorBrush" }) Application.Current.Resources[name] = SystemColors.WindowTextBrush;
            foreach (var name in new[] { "AccentBrush", "SelectionBrush", "HoverBrush" }) Application.Current.Resources[name] = SystemColors.HighlightBrush;
            foreach (var name in new[] { "OnAccentBrush", "SelectedTextBrush" }) Application.Current.Resources[name] = SystemColors.HighlightTextBrush;
        }
        Application.Current.Resources["ShellBackgroundBrush"] = Background(settings.AccentName, Dark, SystemParameters.HighContrast,
            (Brush)Application.Current.Resources["WindowBrush"]);
        foreach (Window window in Application.Current.Windows) TitleBar(window);
        Applied?.Invoke();
    }
    private static readonly Dictionary<string, BitmapSource> BackgroundImages = new(StringComparer.Ordinal);

    private static double PhotoOpacity(bool dark) => dark ? 0.22 : 0.13;

    internal static string WorstPhotoCanvas(string canvas, bool dark)
    {
        var (r, g, b) = ThemeCatalog.Components(canvas);
        var opacity = PhotoOpacity(dark);
        int Mix(int value) => (int)Math.Round(value * (1 - opacity) + (dark ? 255 : 0) * opacity);
        return ThemeCatalog.Rgb(Mix(r), Mix(g), Mix(b));
    }

    internal static Brush Background(string theme, bool dark, bool highContrast, Brush surface)
    {
        if (highContrast) return surface;
        var file = ThemeCatalog.Find(theme)?.Background;
        if (file is null) return surface;
        if (!BackgroundImages.TryGetValue(file, out var image))
        {
            using var stream = typeof(ThemeManager).Assembly.GetManifestResourceStream("ThemeBackgrounds/" + file);
            // The shared theme code also compiles into Setup, which does not include the app's decorative art.
            if (stream is null) return surface;
            var bitmap = new BitmapImage();
            bitmap.BeginInit(); bitmap.StreamSource = stream; bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 1600; bitmap.EndInit(); bitmap.Freeze();
            image = BackgroundImages[file] = bitmap;
        }
        var rect = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
        var artwork = new DrawingGroup { Opacity = PhotoOpacity(dark) };
        artwork.Children.Add(new ImageDrawing(image, rect));
        var layers = new DrawingGroup();
        layers.Children.Add(new GeometryDrawing(surface, null, new RectangleGeometry(rect)));
        layers.Children.Add(artwork);
        var result = new DrawingBrush(layers) { Stretch = Stretch.UniformToFill };
        result.Freeze();
        return result;
    }

    public static void TitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
