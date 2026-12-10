using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PoE2Modpack.Services;

namespace PoE2Modpack.Views;

/// <summary>Click it and press the key combination you want. Esc cancels, Backspace clears.</summary>
public sealed class HotkeyBox : TextBox
{
    private string _value = "";
    public event Action<string>? ValueChanged;

    public string Value => _value;

    public HotkeyBox(string initial)
    {
        IsReadOnly = true; IsReadOnlyCaretVisible = false; Width = 200; Cursor = Cursors.Hand;
        ToolTip = "Click, then press the key combination. Esc cancels, Backspace clears.";
        Set(initial, false);
    }

    public void Set(string spec, bool raise)
    {
        _value = spec ?? "";
        Text = _value.Length > 0 ? _value : "Not set";
        if (raise) ValueChanged?.Invoke(_value);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); Text = "Press a key combination…"; }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); Text = _value.Length > 0 ? _value : "Not set"; }

    private static string Mods(ModifierKeys m)
    {
        var p = new List<string>();
        if (m.HasFlag(ModifierKeys.Control)) p.Add("Ctrl");
        if (m.HasFlag(ModifierKeys.Alt)) p.Add("Alt");
        if (m.HasFlag(ModifierKeys.Shift)) p.Add("Shift");
        if (m.HasFlag(ModifierKeys.Windows)) p.Add("Win");
        return string.Join("+", p);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None)
        {
            var live = Mods(Keyboard.Modifiers);
            Text = live.Length > 0 ? live + "+…" : "Press a key combination…";
            return;
        }
        if (key == Key.Escape) { Keyboard.ClearFocus(); return; }
        if (key == Key.Back) { Set("", true); Keyboard.ClearFocus(); return; }

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        uint mods = 0;
        var m = Keyboard.Modifiers;
        if (m.HasFlag(ModifierKeys.Control)) mods |= HotkeySpec.Ctrl;
        if (m.HasFlag(ModifierKeys.Alt)) mods |= HotkeySpec.Alt;
        if (m.HasFlag(ModifierKeys.Shift)) mods |= HotkeySpec.Shift;
        if (m.HasFlag(ModifierKeys.Windows)) mods |= HotkeySpec.Win;

        var spec = HotkeySpec.Format(mods, vk);
        if (HotkeySpec.Normalise(spec) is null) { Text = "That key isn't supported. Try another."; return; }
        Set(spec, true);
        Keyboard.ClearFocus();
    }
}
