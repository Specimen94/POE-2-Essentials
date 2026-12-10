using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace PoE2Modpack.Services;

/// <summary>A notification-area (system tray) icon, using the plain Win32 API so the project needs no WinForms reference.
/// Left click raises <see cref="Open"/>; right click shows a small menu (Show / Exit).</summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8001;                 // WM_APP + 1
    private const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_NULL = 0;
    private const uint NIM_ADD = 0, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private const uint MF_STRING = 0, MF_SEPARATOR = 0x800, TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 2;
    private const int CmdShow = 1, CmdExit = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize; public IntPtr hWnd; public int uID; public uint uFlags; public int uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr ExtractIcon(IntPtr instance, string file, int index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr reserved);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PT point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    private readonly HwndSource _source;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");   // sent when Explorer restarts and the tray is rebuilt
    private readonly string _tip;
    private IntPtr _icon;
    private bool _added;

    /// <summary>Left click on the icon, or "Show" in its menu.</summary>
    public event Action? Open;
    public event Action? ExitRequested;

    public TrayIcon(string tip)
    {
        _tip = tip.Length > 127 ? tip[..127] : tip;
        // A hidden top-level window (not message-only) so the menu can take the foreground and close when you click elsewhere.
        _source = new HwndSource(new HwndSourceParameters("PoE2EssentialsTray")
        {
            WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80 /* WS_EX_TOOLWINDOW */, Width = 0, Height = 0, PositionX = -32000, PositionY = -32000
        });
        _source.AddHook(Hook);
        _icon = LoadAppIcon();
        Add();
    }

    private static IntPtr LoadAppIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var h = ExtractIcon(GetModuleHandle(null), exe, 0);
                if (h.ToInt64() > 1) return h;
            }
        }
        catch { }
        return LoadIcon(IntPtr.Zero, new IntPtr(32512) /* IDI_APPLICATION */);
    }

    private NOTIFYICONDATA Data() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _source.Handle, uID = 1, uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = CallbackMessage, hIcon = _icon, szTip = _tip, szInfo = "", szInfoTitle = ""
    };

    private void Add()
    {
        var d = Data();
        _added = Shell_NotifyIcon(NIM_ADD, ref d);
        if (!_added) AppLog.Write("tray", "could not add the tray icon");
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            int mouse = (int)(l.ToInt64() & 0xFFFF);
            if (mouse == WM_LBUTTONUP) { handled = true; Open?.Invoke(); }
            else if (mouse == WM_RBUTTONUP) { handled = true; ShowMenu(); }
        }
        else if (msg == _taskbarCreated && _taskbarCreated != 0) { handled = true; Add(); }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        try
        {
            AppendMenu(menu, MF_STRING, new UIntPtr(CmdShow), "Show PoE 2 Essentials");
            AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenu(menu, MF_STRING, new UIntPtr(CmdExit), "Exit");
            GetCursorPos(out var p);
            SetForegroundWindow(_source.Handle);
            int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, p.X, p.Y, _source.Handle, IntPtr.Zero);
            PostMessage(_source.Handle, WM_NULL, IntPtr.Zero, IntPtr.Zero);   // lets the menu close properly
            if (cmd == CmdShow) Open?.Invoke();
            else if (cmd == CmdExit) ExitRequested?.Invoke();
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (_added) { var d = Data(); Shell_NotifyIcon(NIM_DELETE, ref d); _added = false; }
        _source.Dispose();
        if (_icon != IntPtr.Zero) { DestroyIcon(_icon); _icon = IntPtr.Zero; }
    }
}
