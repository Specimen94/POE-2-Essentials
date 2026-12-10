namespace PoE2Modpack.Services;

/// <summary>Parses and formats hotkeys like "Ctrl+Shift+E". Pure logic (no WPF) so it can be tested.</summary>
public static class HotkeySpec
{
    public const uint Alt = 0x1, Ctrl = 0x2, Shift = 0x4, Win = 0x8;

    private static readonly Dictionary<string, uint> Keys = Build();
    private static readonly Dictionary<uint, string> Names = Keys.Where(k => k.Key.Length > 0).GroupBy(k => k.Value).ToDictionary(g => g.Key, g => g.First().Key);

    private static Dictionary<string, uint> Build()
    {
        var d = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        for (char c = 'A'; c <= 'Z'; c++) d[c.ToString()] = c;
        for (char c = '0'; c <= '9'; c++) d[c.ToString()] = c;
        for (int i = 1; i <= 24; i++) d["F" + i] = (uint)(0x6F + i);
        for (int i = 0; i <= 9; i++) d["Num" + i] = (uint)(0x60 + i);
        d["Space"] = 0x20; d["Tab"] = 0x09; d["Enter"] = 0x0D; d["Insert"] = 0x2D; d["Delete"] = 0x2E;
        d["Home"] = 0x24; d["End"] = 0x23; d["PageUp"] = 0x21; d["PageDown"] = 0x22;
        d["Up"] = 0x26; d["Down"] = 0x28; d["Left"] = 0x25; d["Right"] = 0x27;
        d["NumAdd"] = 0x6B; d["NumSubtract"] = 0x6D; d["NumMultiply"] = 0x6A; d["NumDivide"] = 0x6F; d["NumDecimal"] = 0x6E;
        d["`"] = 0xC0; d["-"] = 0xBD; d["="] = 0xBB; d["["] = 0xDB; d["]"] = 0xDD; d["\\"] = 0xDC;
        d[";"] = 0xBA; d["'"] = 0xDE; d[","] = 0xBC; d["."] = 0xBE; d["/"] = 0xBF;
        d["Pause"] = 0x13; d["ScrollLock"] = 0x91; d["PrintScreen"] = 0x2C;
        return d;
    }

    public static bool IsModifierVk(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    public static bool TryParse(string? text, out uint mods, out uint vk, out string error)
    {
        mods = 0; vk = 0; error = "";
        if (string.IsNullOrWhiteSpace(text)) { error = "No key set."; return false; }
        // "Ctrl++" style: a literal '+' key is not supported, everything is split on '+'.
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= Ctrl; break;
                case "alt": mods |= Alt; break;
                case "shift": mods |= Shift; break;
                case "win" or "windows": mods |= Win; break;
                default:
                    if (vk != 0) { error = "Only one non-modifier key is allowed."; return false; }
                    if (!Keys.TryGetValue(part, out vk)) { error = $"Unknown key \"{part}\"."; return false; }
                    break;
            }
        }
        if (vk == 0) { error = "Missing key. Add a key such as E or F2."; return false; }
        return true;
    }

    public static string KeyName(uint vk) => Names.TryGetValue(vk, out var n) ? n : $"VK{vk:X2}";

    public static string Format(uint mods, uint vk)
    {
        var parts = new List<string>();
        if ((mods & Ctrl) != 0) parts.Add("Ctrl");
        if ((mods & Alt) != 0) parts.Add("Alt");
        if ((mods & Shift) != 0) parts.Add("Shift");
        if ((mods & Win) != 0) parts.Add("Win");
        parts.Add(KeyName(vk));
        return string.Join("+", parts);
    }

    /// <summary>Canonical form of a user-typed spec, or null when invalid.</summary>
    public static string? Normalise(string? text) => TryParse(text, out var m, out var v, out _) ? Format(m, v) : null;
}
