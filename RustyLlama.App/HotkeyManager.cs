using System.Runtime.InteropServices;
using System.Windows.Interop;
namespace RustyLlama;

/// <summary>System-wide shortcuts through RegisterHotKey on a message-only window. Nothing hooks other applications' input.</summary>
internal sealed class HotkeyManager : IDisposable
{
    private readonly HwndSource source;
    private readonly Dictionary<int, Action> actions = [];
    internal nint Handle => source.Handle;
    internal HotkeyManager()
    {
        source = new HwndSource(new HwndSourceParameters("RustyLlama.Hotkeys") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */, Width = 0, Height = 0, WindowStyle = 0 });
        source.AddHook(Hook);
    }
    /// <summary>Registers (or replaces) shortcut <paramref name="id"/>. Returns an error message, or null when it worked or <paramref name="text"/> is None.</summary>
    internal string? Set(int id, string? text, Action action)
    {
        UnregisterHotKey(source.Handle, id); actions.Remove(id);
        var hotkey = Hotkey.Parse(text);
        if (hotkey is null) return string.IsNullOrWhiteSpace(text) || text == "None" ? null : "\"" + text + "\" is not a supported shortcut.";
        if (!RegisterHotKey(source.Handle, id, hotkey.Modifiers, hotkey.VirtualKey)) return hotkey.Text + " is already used by another app. Choose a different shortcut.";
        actions[id] = action; return null;
    }
    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && actions.TryGetValue(wParam.ToInt32(), out var action)) { handled = true; action(); } // WM_HOTKEY
        return 0;
    }
    public void Dispose() { foreach (var id in actions.Keys.ToList()) UnregisterHotKey(source.Handle, id); actions.Clear(); source.RemoveHook(Hook); source.Dispose(); }
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterHotKey(nint window, int id);
}
