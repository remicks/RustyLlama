using System.Drawing;
using System.Runtime.InteropServices;
using DrawingColor = System.Drawing.Color;
namespace RustyLlama;

internal static class TrayIconFactory
{
    public static Icon Create(string state)
    {
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/RustyLlama;component/Assets/RustyLlama.ico"))!.Stream;
        using var source = new Icon(stream, new System.Drawing.Size(32, 32));
        using var bitmap = source.ToBitmap();
        var background = ThemeManager.Dark ? "#222222" : "#F3F3F3";
        var tint = state switch { "Failed" => "#E46D82", "Starting" or "Stopping" => "#D5A44A", "Ready" => ThemeManager.Accent, _ => "#8793A6" };
        var color = ColorTranslator.FromHtml(ThemeCatalog.ReadableAccent(tint, background));
        using var result = new Bitmap(32, 32);
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            var pixel = bitmap.GetPixel(x, y);
            if (pixel.A > 0 && Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) > 75) result.SetPixel(x, y, DrawingColor.FromArgb(pixel.A, color));
        }
        var handle = result.GetHicon();
        try { using var temporary = Icon.FromHandle(handle); return (Icon)temporary.Clone(); }
        finally { DestroyIcon(handle); }
    }
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
}
