#if UI_TESTS
using System.Windows.Media.Imaging;
using SuiteAppearance;

namespace RustyLlama;

// Detached WPF elements only: no window/handle, user profile, connections, or model.
internal static class AppearanceFixture
{
    internal static int Run(string report)
    {
        try
        {
            void Check(bool ok, string detail) { if (!ok) throw new InvalidOperationException(detail); }
            Check(ThemeCatalog.Presets.Count == 53 && FontCatalog.Names.Count == 26 && ThemeCatalog.Presets.Select(x => x.Name).Distinct().Count() == 53 &&
                FontCatalog.Names.Distinct().Count() == 26, "Shared catalogue totals/distinct names");
            Check(new Preferences().AccentName == "Midnight Purple" && new Preferences().UiFont == "Barlow", "Existing defaults");
            var app = Application.Current;
            var look = new Preferences { ThemeMode = "Dark", AccentName = "Grandaddy Purple", UiFont = "Inter" };
            ThemeManager.Apply(look);
            var preview = new AppearancePreviewCard();
            foreach (var font in FontCatalog.Names)
            {
                look.UiFont = font;
                ThemeManager.Apply(look);
                Check(app.Resources["UiFontFamily"] is FontFamily actual &&
                    actual.Source.Contains(font == "Windows system" ? "Segoe UI" : font, StringComparison.Ordinal), "WPF font: " + font);
            }
            var colors = 0;
            foreach (var theme in SuiteAppearanceCatalog.Themes)
            foreach (var dark in new[] { false, true })
            {
                look.ThemeMode = dark ? "Dark" : "Light";
                look.AccentName = theme.Name;
                ThemeManager.Apply(look);
                var palette = ThemeManager.Palette;
                Check(ThemeManager.Accent == theme.Accent && ThemeCatalog.Contrast(palette.Text, palette.Window) >= 4.5, theme.Name + " ink");
                if (theme.Background is null) continue;
                var surface = (Brush)app.Resources["WindowBrush"];
                Check(ReferenceEquals(ThemeManager.Background(theme.Name, dark, true, surface), surface), theme.Name + " high contrast");
                Check(ThemeManager.Background(theme.Name, dark, false, surface) is DrawingBrush { IsFrozen: true }, theme.Name + " bundled art");
                // Max contrast loss on the scrim: pure white pixels for dark themes, pure black for light themes.
                var worst = ThemeManager.WorstPhotoCanvas(palette.Window, dark);
                // High Contrast may override these brushes for the current Windows session.
                var muted = ThemeCatalog.ReadableAccent(palette.Muted, worst);
                Check(ThemeCatalog.Contrast(palette.Text, worst) >= 4.5 && ThemeCatalog.Contrast(muted, worst) >= 4.5,
                    theme.Name + " worst-case scrim contrast: " + look.ThemeMode);
                preview.Measure(new Size(360, 185)); preview.Arrange(new Rect(0, 0, 360, 185)); preview.UpdateLayout();
                var render = new RenderTargetBitmap(360, 185, 96, 96, PixelFormats.Pbgra32);
                render.Render(preview);
                colors++;
            }
            foreach (var (theme, mode) in new[] { ("Grandaddy Purple", "Dark"), ("Arctic Day", "Light") })
            {
                Check(ThemeCatalog.Presets.Any(p => p.Name == theme), theme + " capture preset");
                ThemeManager.Apply(new Preferences { ThemeMode = mode, AccentName = theme, UiFont = "Inter" });
                var shell = new Border { Background = (Brush)app.Resources["ShellBackgroundBrush"], Padding = new Thickness(16) };
                var body = new StackPanel();
                var title = new TextBlock { Text = $"{theme} / {mode} / Inter", Margin = new Thickness(0, 0, 0, 10) };
                title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                title.SetResourceReference(TextBlock.FontFamilyProperty, "UiFontFamily");
                body.Children.Add(title);
                body.Children.Add(new AppearancePreviewCard());
                shell.Child = body;
                shell.Measure(new Size(460, 230)); shell.Arrange(new Rect(0, 0, 460, 230)); shell.UpdateLayout();
                var render = new RenderTargetBitmap(460, 230, 96, 96, PixelFormats.Pbgra32);
                render.Render(shell);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(render));
                using var output = File.Create(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!, $"RustyLlama-{theme.Replace(' ', '-')}-{mode}-Inter.png"));
                encoder.Save(output);
            }
            ThemeManager.Apply(new Preferences());
            Check(app.Resources["ShellBackgroundBrush"] is SolidColorBrush, "Discard returns to saved non-botanical canvas");
            File.WriteAllText(report, $"Rendered {colors} botanical palette previews with high-contrast suppression, checked 53 themes and 26 fonts.");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(report, ex.ToString()); return 1; }
    }
}
#endif
