using System.Drawing;
using System.Runtime.InteropServices;
using DrawingColor = System.Drawing.Color;
namespace RustyLlama;

internal enum TrayLook { Stopped, Idle, Busy, Failed }

internal static class TrayIconFactory
{
    /// <summary>Busy covers model loading/unloading, prompt processing, generation and image work; Idle is a loaded model with nothing running.</summary>
    public static TrayLook LookFor(string state, bool imageBusy, string phase) =>
        state == "Failed" ? TrayLook.Failed :
        imageBusy || state is "Starting" or "Stopping" || state == "Ready" && phase is "Processing prompt" or "Generating" ? TrayLook.Busy :
        state == "Ready" ? TrayLook.Idle : TrayLook.Stopped;

    public static Icon Create(TrayLook look)
    {
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/RustyLlama;component/Assets/RustyLlama.ico"))!.Stream;
        using var source = new Icon(stream, new System.Drawing.Size(32, 32));
        using var bitmap = source.ToBitmap();
        using var result = new Bitmap(32, 32);
        var failed = ColorTranslator.FromHtml("#E46D82");
        var pink = ColorTranslator.FromHtml("#F07DBB");
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            var pixel = bitmap.GetPixel(x, y);
            if (pixel.A == 0) continue;
            bool fill = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) > 75; // light body/accents vs. the dark outline
            result.SetPixel(x, y, look switch
            {
                // Idle (and stopped): the original full-colour llama.
                TrayLook.Idle or TrayLook.Stopped => pixel,
                // Busy: pink shading that keeps the artwork's light and dark areas; the outline stays dark.
                TrayLook.Busy => fill ? Shade(pixel, pink) : pixel,
                _ => fill ? DrawingColor.FromArgb(pixel.A, failed) : pixel,
            });
        }
        var handle = result.GetHicon();
        try { using var temporary = Icon.FromHandle(handle); return (Icon)temporary.Clone(); }
        finally { DestroyIcon(handle); }
    }
    /// <summary>Recolours a pixel to <paramref name="tint"/>, keeping its brightness: white areas become light pink, purple accents a deeper pink.</summary>
    internal static DrawingColor Shade(DrawingColor pixel, DrawingColor tint)
    {
        double light = (0.299 * pixel.R + 0.587 * pixel.G + 0.114 * pixel.B) / 255d;
        int Channel(byte c) { double dark = c * 0.55, bright = c + (255 - c) * 0.55; return (int)Math.Round(dark + (bright - dark) * light); }
        return DrawingColor.FromArgb(pixel.A, Channel(tint.R), Channel(tint.G), Channel(tint.B));
    }
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
}
