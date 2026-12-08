using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace OOTRemakeTrainer.Services;

/// <summary>System-wide hotkeys (RegisterHotKey) so they work while the game has focus.</summary>
public sealed class HotkeyManager : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    const int WM_HOTKEY = 0x0312;
    const uint MOD_NOREPEAT = 0x4000;

    readonly HwndSource _src;
    readonly Dictionary<int, string> _idToAction = new();
    int _nextId = 0x5100;
    public event Action<string>? Pressed;

    public HotkeyManager(IntPtr hwnd)
    {
        _src = HwndSource.FromHwnd(hwnd);
        _src.AddHook(Hook);
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _idToAction.TryGetValue(wParam.ToInt32(), out var action)) { Pressed?.Invoke(action); handled = true; }
        return IntPtr.Zero;
    }

    /// <summary>Re-registers all bindings. Returns the actions whose key is already taken by another program.</summary>
    public List<string> RegisterAll(IDictionary<string, HotkeyBinding> bindings)
    {
        UnregisterAll();
        var failed = new List<string>();
        foreach (var (action, b) in bindings)
        {
            if (b.Key == 0) continue;
            int id = _nextId++;
            if (RegisterHotKey(_src.Handle, id, b.Modifiers | MOD_NOREPEAT, b.Key)) _idToAction[id] = action;
            else failed.Add(action);
        }
        return failed;
    }

    public void UnregisterAll()
    {
        foreach (var id in _idToAction.Keys) UnregisterHotKey(_src.Handle, id);
        _idToAction.Clear();
    }

    public static string Describe(HotkeyBinding? b)
    {
        if (b == null || b.Key == 0) return "—";
        var parts = new List<string>();
        if ((b.Modifiers & 2) != 0) parts.Add("Ctrl");
        if ((b.Modifiers & 1) != 0) parts.Add("Alt");
        if ((b.Modifiers & 4) != 0) parts.Add("Maj");
        var key = KeyInterop.KeyFromVirtualKey((int)b.Key);
        var name = key.ToString();
        if (name.StartsWith("NumPad")) name = "Num " + name[6..];
        else if (key == Key.Decimal) name = "Num .";
        else if (name.StartsWith("D") && name.Length == 2) name = name[1..];
        parts.Add(name);
        return string.Join(" + ", parts);
    }

    public void Dispose() { UnregisterAll(); _src.RemoveHook(Hook); }
}
