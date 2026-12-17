namespace PoE2Modpack.Services;

/// <summary>How Path of Building is shown inside the PoB tab.</summary>
public enum PobMode
{
    /// <summary>PoB stays its own top-level window (own input queue), owned by the main window and kept exactly over the tab.</summary>
    Docked,
    /// <summary>PoB's window is made a child window of the tab (Win32 reparenting). Shares the app's input queue; the older method.</summary>
    Embedded
}

/// <summary>Pure helpers for the PoB tab (no window code, so they can be tested).</summary>
public static class PobDocking
{
    public const string DockedName = "Docked window", EmbeddedName = "Embedded";

    /// <summary>The saved setting to a mode. Anything unknown or empty means Docked (the default).</summary>
    public static PobMode ParseMode(string? setting) =>
        string.Equals(setting?.Trim(), "Embedded", StringComparison.OrdinalIgnoreCase) ? PobMode.Embedded : PobMode.Docked;

    public static string ToSetting(PobMode m) => m == PobMode.Embedded ? "Embedded" : "Docked";
    public static string Label(PobMode m) => m == PobMode.Embedded ? EmbeddedName : DockedName;

    /// <summary>Screen rectangle in pixels for an element: its top-left corner is already in pixels (PointToScreen), its size is in
    /// device-independent units and is scaled by the monitor's DPI factor. Sizes never go below 1 pixel.</summary>
    public static (int X, int Y, int W, int H) ToScreenRect(double xPx, double yPx, double widthDip, double heightDip, double scaleX, double scaleY)
    {
        int x = (int)Math.Round(xPx), y = (int)Math.Round(yPx);
        int w = Math.Max(1, (int)Math.Round(widthDip * scaleX)), h = Math.Max(1, (int)Math.Round(heightDip * scaleY));
        return (x, y, w, h);
    }

    /// <summary>True when two rectangles differ by more than the tolerance in any edge (used to notice that PoB was moved by something else).</summary>
    public static bool Differs((int X, int Y, int W, int H) a, (int X, int Y, int W, int H) b, int tolerance = 2) =>
        Math.Abs(a.X - b.X) > tolerance || Math.Abs(a.Y - b.Y) > tolerance || Math.Abs(a.W - b.W) > tolerance || Math.Abs(a.H - b.H) > tolerance;
}
