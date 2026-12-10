using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PoE2Modpack.Services;

/// <summary>
/// Global hotkeys. A hotkey flagged "only while the game is focused" is registered only then, so it never steals the key
/// from other programs; the others (like show/hide this app) are always registered.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;

    private sealed class Reg
    {
        public int Id; public string Name = ""; public uint Mods, Vk; public bool OnlyGame; public Action Handler = () => { }; public bool Registered;
    }

    private readonly HwndSource _source;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, Reg> _regs = new();
    private int _nextId = 0x2B00;
    private IntPtr _lastForeground;
    private bool _lastResult;
    private int _tick;

    public string GameTitle { get; set; }
    public bool GameActive { get; private set; }
    public event Action<bool>? GameActiveChanged;

    public HotkeyManager(string gameTitle)
    {
        GameTitle = gameTitle;
        _source = new HwndSource(new HwndSourceParameters("PoE2EssentialsHotkeys") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ });
        _source.AddHook(Hook);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }

    /// <summary>Sets (or replaces) a named hotkey. Returns an error message, or null on success.</summary>
    public string? Set(string name, string spec, bool onlyWhenGameActive, Action handler)
    {
        if (!HotkeySpec.TryParse(spec, out var mods, out var vk, out var error)) return error;
        foreach (var o in _regs.Values)
            if (o.Name != name && o.Mods == mods && o.Vk == vk) return $"That combination is already used for \"{o.Name}\".";

        if (_regs.TryGetValue(name, out var old)) Unregister(old);
        var r = new Reg { Id = old?.Id ?? _nextId++, Name = name, Mods = mods, Vk = vk, OnlyGame = onlyWhenGameActive, Handler = handler };
        _regs[name] = r;
        if (!onlyWhenGameActive || GameActive)
            if (!Register(r)) return "Windows refused this combination, probably because another program already uses it.";
        return null;
    }

    public void Remove(string name)
    {
        if (_regs.TryGetValue(name, out var r)) { Unregister(r); _regs.Remove(name); }
    }

    private bool Register(Reg r) => r.Registered = RegisterHotKey(_source.Handle, r.Id, r.Mods | 0x4000 /* MOD_NOREPEAT */, r.Vk);

    private void Unregister(Reg r) { if (r.Registered) UnregisterHotKey(_source.Handle, r.Id); r.Registered = false; }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != WM_HOTKEY) return IntPtr.Zero;
        var id = w.ToInt32();
        foreach (var r in _regs.Values)
            if (r.Id == id) { handled = true; r.Handler(); break; }
        return IntPtr.Zero;
    }

    private void Refresh()
    {
        // Only game-bound hotkeys need the foreground check, so skip it when there are none.
        if (!_regs.Values.Any(r => r.OnlyGame)) return;
        var active = ForegroundIsGame();
        if (active != GameActive) { GameActive = active; GameActiveChanged?.Invoke(active); }
        foreach (var r in _regs.Values.Where(r => r.OnlyGame))
        {
            if (active && !r.Registered) Register(r);
            else if (!active && r.Registered) Unregister(r);
        }
    }

    /// <summary>The foreground window's title is only re-read when the window changes (and every few ticks, in case it renamed itself).</summary>
    private bool ForegroundIsGame()
    {
        var h = GetForegroundWindow();
        if (h == _lastForeground && (++_tick % 6) != 0) return _lastResult;
        _lastForeground = h;
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        return _lastResult = sb.ToString().Contains(GameTitle, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _timer.Stop();
        foreach (var r in _regs.Values) Unregister(r);
        _source.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
}

/// <summary>Small helpers that talk to the game window: one Ctrl+Alt+C per key press, and the cursor position.</summary>
public static class GameInput
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);

    /// <summary>Sends Ctrl+Alt+C (advanced item text) to the focused game window and returns the clipboard text, or null.</summary>
    public static async Task<string?> CopyItemTextAsync(CancellationToken ct = default)
    {
        // The clipboard has to be emptied to tell when the game has put the item on it. Keep what was there (text only) and put it back.
        string? previous = null;
        try { if (Clipboard.ContainsText()) previous = Clipboard.GetText(); } catch { }
        try { Clipboard.Clear(); } catch { }
        try
        {
            SendCtrlAltC();
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(60, ct);
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        var t = Clipboard.GetText();
                        if (t.StartsWith("Item Class:") || t.StartsWith("Rarity:")) return t;
                    }
                }
                catch (COMException) { /* clipboard busy, retry */ }
            }
            return null;
        }
        finally
        {
            if (previous is not null) { try { Clipboard.SetText(previous); } catch { } }
        }
    }

    private static void SendCtrlAltC()
    {
        INPUT Key(ushort vk, bool up) => new() { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } } };
        var seq = new[] { Key(0x11, false), Key(0x12, false), Key(0x43, false), Key(0x43, true), Key(0x12, true), Key(0x11, true) };
        SendInput((uint)seq.Length, seq, Marshal.SizeOf<INPUT>());
    }
}
