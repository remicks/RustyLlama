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
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            var pixel = bitmap.GetPixel(x, y);
            if (pixel.A == 0) continue;
            bool fill = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) > 75; // light body/accents vs. the dark outline
            result.SetPixel(x, y, look switch
            {
                TrayLook.Busy => pixel,
                // White llama: accents become white, the dark outline stays so it reads on light taskbars too.
                TrayLook.Idle => fill ? DrawingColor.FromArgb(pixel.A, 255, 255, 255) : pixel,
                TrayLook.Stopped => fill ? DrawingColor.FromArgb(pixel.A * 3 / 5, 255, 255, 255) : DrawingColor.FromArgb(pixel.A * 3 / 5, pixel),
                _ => fill ? DrawingColor.FromArgb(pixel.A, failed) : pixel,
            });
        }
        var handle = result.GetHicon();
        try { using var temporary = Icon.FromHandle(handle); return (Icon)temporary.Clone(); }
        finally { DestroyIcon(handle); }
    }
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
}
