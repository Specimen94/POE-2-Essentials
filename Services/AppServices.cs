using PoE2Modpack.Economy;
using PoE2Modpack.Views;

namespace PoE2Modpack.Services;

/// <summary>Everything the tabs share: settings, hotkeys, economy data and the price checker, plus the few things only the main window can do.</summary>
public sealed class AppServices
{
    public const string PriceHotkeyName = "Price check";
    public const string SummonHotkeyName = "Show / hide the app";
    public const string RestartHotkeyName = "Restart the app";
    public const string QuitAllHotkeyName = "Close every copy of the app";

    public required Settings Settings { get; init; }
    public required HotkeyManager Hotkeys { get; init; }
    public required PoE2Modpack.Updater.UpdateService Updates { get; init; }
    /// <summary>Quits this copy of the app (used after handing over to a downloaded installer).</summary>
    public Action Exit { get; set; } = () => { };
    public required EconomyService Economy { get; init; }
    public required PriceCheckController PriceCheck { get; init; }

    /// <summary>Filled in by the main window.</summary>
    /// <summary>Downloads the newest version, verifies it and runs the installer (asks the user first). Filled in by the main window.</summary>
    public Func<Task> InstallUpdate { get; set; } = () => Task.CompletedTask;
    public Action Summon { get; set; } = () => { };
    public Action Restart { get; set; } = () => { };
    public Action QuitAll { get; set; } = () => { };
    public Action<bool> SetPinned { get; set; } = _ => { };
    public Func<bool> IsPinned { get; set; } = () => false;
    public Action<bool> SetTrayEnabled { get; set; } = _ => { };
    public event Action<bool>? PinnedChanged;
    public void RaisePinnedChanged(bool pinned) => PinnedChanged?.Invoke(pinned);

    public void InstallHotkeys()
    {
        var e1 = Hotkeys.Set(PriceHotkeyName, Settings.PriceCheckHotkey, true, () => _ = PriceCheck.CheckFromGameAsync());
        var e2 = Hotkeys.Set(SummonHotkeyName, Settings.SummonHotkey, false, () => Summon());
        var e3 = Hotkeys.Set(RestartHotkeyName, Settings.RestartHotkey, false, () => Restart());
        var e4 = Hotkeys.Set(QuitAllHotkeyName, Settings.QuitAllHotkey, false, () => QuitAll());
        if (e3 is not null) AppLog.Write("hotkey", $"restart hotkey: {e3}");
        if (e4 is not null) AppLog.Write("hotkey", $"close-all hotkey: {e4}");
        if (e1 is not null) AppLog.Write("hotkey", $"price check hotkey: {e1}");
        if (e2 is not null) AppLog.Write("hotkey", $"summon hotkey: {e2}");
    }

    /// <summary>Returns an error message, or null when the hotkey was applied and saved. An empty spec removes the hotkey.</summary>
    public string? ApplyPriceHotkey(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) { Hotkeys.Remove(PriceHotkeyName); Settings.PriceCheckHotkey = ""; Settings.Save(); return null; }
        var err = Hotkeys.Set(PriceHotkeyName, spec, true, () => _ = PriceCheck.CheckFromGameAsync());
        if (err is null) { Settings.PriceCheckHotkey = spec; Settings.Save(); }
        return err;
    }

    public string? ApplySummonHotkey(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) { Hotkeys.Remove(SummonHotkeyName); Settings.SummonHotkey = ""; Settings.Save(); return null; }
        var err = Hotkeys.Set(SummonHotkeyName, spec, false, () => Summon());
        if (err is null) { Settings.SummonHotkey = spec; Settings.Save(); }
        return err;
    }

    public string? ApplyRestartHotkey(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) { Hotkeys.Remove(RestartHotkeyName); Settings.RestartHotkey = ""; Settings.Save(); return null; }
        var err = Hotkeys.Set(RestartHotkeyName, spec, false, () => Restart());
        if (err is null) { Settings.RestartHotkey = spec; Settings.Save(); }
        return err;
    }

    public string? ApplyQuitAllHotkey(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) { Hotkeys.Remove(QuitAllHotkeyName); Settings.QuitAllHotkey = ""; Settings.Save(); return null; }
        var err = Hotkeys.Set(QuitAllHotkeyName, spec, false, () => QuitAll());
        if (err is null) { Settings.QuitAllHotkey = spec; Settings.Save(); }
        return err;
    }
}
