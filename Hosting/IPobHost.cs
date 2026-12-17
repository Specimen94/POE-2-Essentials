using System.Windows;

namespace PoE2Modpack.Hosting;

/// <summary>What the PoB tab needs from the thing that shows Path of Building: the embedded (reparented) host or the docked window host.</summary>
public interface IPobHost
{
    /// <summary>The element placed in the tab; the program's window is shown exactly over it.</summary>
    FrameworkElement Element { get; }
    event Action<string>? StatusChanged;
    event Action? HostReady;
    /// <summary>True while the program's own window has the keyboard focus.</summary>
    bool IsForeground { get; }
    Task LaunchAsync(string exePath, TimeSpan? timeout = null);
    Task RestartAsync();
    void Shutdown();
    void FocusChild();
    /// <summary>The tab was shown: make sure the window is in place, awake and focused.</summary>
    void Nudge();
    /// <summary>Called just before the tab is hidden, so the window is hidden by a queued request instead of making the tab switch wait.</summary>
    void PrepareHide();
    /// <summary>Hide the window while a WPF overlay needs to cover the tab's rectangle, and show it again afterwards.</summary>
    void SetAirspaceHidden(bool hidden);
}
