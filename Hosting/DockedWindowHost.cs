using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PoE2Modpack.Services;
using static PoE2Modpack.Hosting.NativeMethods;

namespace PoE2Modpack.Hosting;

/// <summary>
/// "Docked window" mode for an UNMODIFIED external program (Path of Building). The program keeps its own top-level window and its own
/// input queue. This host only (1) removes the window's caption and border, (2) makes it OWNED by the main window (so Windows keeps it just above
/// the main window and hides it with it) and takes it off the taskbar and Alt+Tab, and (3) keeps it positioned exactly over the tab's rectangle.
/// Nothing is ever shared with the program's input queue (no AttachThreadInput), so typing works as in any window, and a busy or hung program cannot
/// freeze this app: every call that can wait for the program (restyling, reading its window, giving it focus) runs on a worker thread, and the UI thread
/// only posts queued placement requests (SWP_ASYNCWINDOWPOS).
/// </summary>
public sealed class DockedWindowHost : Border, IPobHost
{
    private static readonly TimeSpan MinProcessAge = TimeSpan.FromSeconds(3);   // PoB restyles or replaces its first window while it starts up

    private readonly string _titleHint;
    private Process? _process;
    private Window? _window;
    private IntPtr _owner;
    private volatile IntPtr _hwnd;
    private volatile bool _docked;
    private bool _launching, _loadedOnce, _suppress, _airspace, _topmost;
    private DateTime _launchedAt;
    private CancellationTokenSource? _cts;
    private readonly DispatcherTimer _sizeTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private bool _allowSize;

    // what was last asked of the program's window (guarded by _gate; also written by the worker when it repairs a mismatch)
    private readonly object _gate = new();
    private bool _hasApplied, _appliedShow;
    private (int X, int Y, int W, int H) _applied;
    // what the window should look like now (written on the UI thread, read by the worker)
    private volatile bool _wantShow;
    private (int X, int Y, int W, int H) _want;

    // the program's window before we changed it, kept so docking can be undone if it did not work
    private long _origStyle, _origEx; private IntPtr _origOwner;
    private int _redocks;
    private IntPtr _candidate; private (int, int) _candidateSize; private DateTime _candidateSince;
    private int _mismatchLogs;
    private bool _exitReported;

    public event Action<string>? StatusChanged;
    public event Action? HostReady;
    public FrameworkElement Element => this;
    public bool IsForeground => _hwnd != IntPtr.Zero && GetForegroundWindow() == _hwnd;
    public bool IsDocked => _docked;

    public DockedWindowHost(string titleHint)
    {
        _titleHint = titleHint;
        Background = Brushes.Black;                     // what shows for the instant before the program's window is in place
        Loaded += (_, _) => OnLoaded();
        Unloaded += (_, _) => OnUnloaded();
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) OnShown(); else OnHidden(); };
        LayoutUpdated += (_, _) => Sync(false);
        _sizeTimer.Tick += (_, _) => { _sizeTimer.Stop(); _allowSize = true; try { Sync(false); } finally { _allowSize = false; } };
    }

    // ---- hooking up to the main window --------------------------------------------------------
    private void OnLoaded()
    {
        _window = Window.GetWindow(this);
        if (_window is null) { AppLog.Write("pob", "docked mode: the tab is not inside a window yet"); return; }
        _owner = new WindowInteropHelper(_window).EnsureHandle();
        _window.LocationChanged += OnWindowMoved;
        _window.SizeChanged += OnWindowMoved;
        _window.StateChanged += OnWindowState;
        _window.DpiChanged += OnWindowDpi;
        DependencyPropertyDescriptor.FromProperty(Window.TopmostProperty, typeof(Window)).AddValueChanged(_window, OnTopmostChanged);
        _topmost = _window.Topmost;
        if (!_loadedOnce) { _loadedOnce = true; AppLog.Write("pob", $"docked mode ready: owner window {_owner}"); Dispatcher.BeginInvoke(() => HostReady?.Invoke()); }
    }

    private void OnUnloaded()
    {
        if (_window is null) return;
        _window.LocationChanged -= OnWindowMoved; _window.SizeChanged -= OnWindowMoved; _window.StateChanged -= OnWindowState; _window.DpiChanged -= OnWindowDpi;
        DependencyPropertyDescriptor.FromProperty(Window.TopmostProperty, typeof(Window)).RemoveValueChanged(_window, OnTopmostChanged);
        _window = null;
    }

    private void OnWindowMoved(object? s, EventArgs e) => Sync(false);
    private void OnWindowState(object? s, EventArgs e) => Sync(true);
    private void OnWindowDpi(object? s, DpiChangedEventArgs e) { AppLog.Write("pob", $"DPI changed to {e.NewDpi.DpiScaleX:0.##}; placing the window again"); Sync(true); }

    private void OnTopmostChanged(object? s, EventArgs e)
    {
        if (_window is null) return;
        _topmost = _window.Topmost;
        var h = _hwnd;
        if (!_docked || h == IntPtr.Zero) return;
        SetWindowPos(h, _topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        AppLog.Write("pob", _topmost ? "main window is on top: the program's window follows" : "main window is no longer on top: the program's window follows");
    }

    // ---- where the window should be -------------------------------------------------------------
    private bool ComputeTarget(out (int X, int Y, int W, int H) rect, out bool show)
    {
        rect = default; show = false;
        if (_window is null || PresentationSource.FromVisual(this) is null) return false;
        var dpi = VisualTreeHelper.GetDpi(this);
        var pt = PointToScreen(new Point(0, 0));
        rect = PobDocking.ToScreenRect(pt.X, pt.Y, ActualWidth, ActualHeight, dpi.DpiScaleX, dpi.DpiScaleY);
        show = IsVisible && !_suppress && !_airspace && _window.IsVisible && _window.WindowState != WindowState.Minimized && ActualWidth > 1 && ActualHeight > 1;
        return true;
    }

    /// <summary>Puts the program's window where the tab is. Moving is immediate; a new size (which makes PoB rebuild its drawing surface) waits
    /// until the size has stopped changing for 60 ms, so dragging the window edge does not flood a busy PoB with requests.</summary>
    private void Sync(bool force)
    {
        if (!_docked || !ComputeTarget(out var r, out var show)) return;
        _want = r; _wantShow = show;
        bool sizeChanged;
        lock (_gate) sizeChanged = _hasApplied && (_applied.W != r.W || _applied.H != r.H);
        if (sizeChanged && show && !force && !_allowSize)
        {
            PlaceMoveOnly(r);
            _sizeTimer.Stop(); _sizeTimer.Start();
            return;
        }
        Place(r, show, force);
    }

    private void PlaceMoveOnly((int X, int Y, int W, int H) r)
    {
        var h = _hwnd; if (h == IntPtr.Zero) return;
        SetWindowPos(h, IntPtr.Zero, r.X, r.Y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    }

    /// <summary>Asks the program's window to take a place. Always a queued request, so the caller never waits for the program.
    /// Safe to call from any thread.</summary>
    private void Place((int X, int Y, int W, int H) r, bool show, bool force)
    {
        var h = _hwnd; if (h == IntPtr.Zero) return;
        lock (_gate)
        {
            if (!force && _hasApplied && _appliedShow == show && (!show || !PobDocking.Differs(_applied, r, 0))) return;
            uint flags = SWP_NOACTIVATE | SWP_NOZORDER | SWP_ASYNCWINDOWPOS;
            if (show)
            {
                flags |= SWP_SHOWWINDOW;
                if (_hasApplied && _applied.W == r.W && _applied.H == r.H) flags |= SWP_NOSIZE;   // same size: only move, never make the program re-layout
                SetWindowPos(h, IntPtr.Zero, r.X, r.Y, r.W, r.H, flags);
                _applied = r;
            }
            else SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, flags | SWP_HIDEWINDOW | SWP_NOMOVE | SWP_NOSIZE);
            _hasApplied = true; _appliedShow = show;
        }
    }

    // ---- launching and docking ----------------------------------------------------------------
    public async Task LaunchAsync(string exePath, TimeSpan? timeout = null)
    {
        if (_launching || IsRunning) return;
        if (!File.Exists(exePath)) { Report($"Executable not found: {exePath}"); return; }
        if (!WebPolicy.IsAcceptableProgramPath(exePath)) { Report("Path of Building must be a .exe on this computer (not on a network share)."); return; }
        if (_owner == IntPtr.Zero) { Report("The tab is not ready yet."); return; }

        _launching = true;
        try
        {
            Report("Launching…");
            _process = Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = Path.GetDirectoryName(exePath)!, UseShellExecute = false });
            if (_process is null) { Report("Failed to start process."); return; }
            AppLog.Write("pob", $"mode docked: started pid {_process.Id}");
            _launchedAt = DateTime.UtcNow; _exitReported = false; _redocks = 0; _mismatchLogs = 0;
            StartWorker();

            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(45));
            bool dumped5 = false, dumped20 = false, surfaced = false;
            while (DateTime.UtcNow < deadline && !_docked)
            {
                await Task.Delay(200);
                var age = DateTime.UtcNow - _launchedAt;
                if (!dumped5 && age.TotalSeconds >= 5 && !_docked) { dumped5 = true; _ = Task.Run(() => DumpWindows("5 s after start")); }
                if (!dumped20 && age.TotalSeconds >= 20 && !_docked) { dumped20 = true; _ = Task.Run(() => DumpWindows("20 s after start")); }
                if (!surfaced && age.TotalSeconds >= 25 && !_docked) { surfaced = true; _ = Task.Run(() => Surface("It could not be docked into this tab yet, so it is shown as a normal window. It will still be docked if possible.")); }
            }
            if (!_docked) Report("Could not find the tool's window yet. It will be docked as soon as it appears (or use Focus PoB).");
        }
        finally { _launching = false; }
    }

    private bool IsRunning { get { try { return _process is { HasExited: false }; } catch { return false; } } }

    private void StartWorker()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_docked ? 700 : 150, cts.Token);
                    var sw = Stopwatch.StartNew();
                    if (!_docked) TryDock(); else Watch();
                    if (sw.ElapsedMilliseconds > 400) AppLog.Write("pob", $"slow: one check of the program's window took {sw.ElapsedMilliseconds} ms (the program was slow to answer; this app was not waiting)");
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { AppLog.Write("pob", "window check failed: " + ex.Message); }
            }
        });
    }

    /// <summary>Top-level, visible, unowned, titled window by process id; a title match only once our own process is gone
    /// (the program may restart itself after updating, which changes the process id).</summary>
    private IntPtr FindMainWindow()
    {
        IntPtr byPid = IntPtr.Zero, byTitle = IntPtr.Zero;
        var proc = _process;
        uint pid = 0; bool gone = true;
        try { if (proc is not null) { pid = (uint)proc.Id; gone = proc.HasExited; } } catch { }
        bool relaxed = pid != 0 && DateTime.UtcNow - _launchedAt > TimeSpan.FromSeconds(15);
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out var p);
            bool owned = GetWindow(h, GW_OWNER) != IntPtr.Zero;
            if (owned && !(relaxed && p == pid && IsBig(h))) return true;
            var title = GetTitle(h);
            if (title.Length == 0) return true;
            if (p == pid && pid != 0 && byPid == IntPtr.Zero) byPid = h;
            if (gone && byTitle == IntPtr.Zero && title.Contains(_titleHint, StringComparison.OrdinalIgnoreCase)) byTitle = h;
            return true;
        }, IntPtr.Zero);
        return byPid != IntPtr.Zero ? byPid : byTitle;
    }

    private static bool IsBig(IntPtr h) => GetWindowRect(h, out var r) && r.Right - r.Left >= 300 && r.Bottom - r.Top >= 200;

    /// <summary>Docks the window only after it has been the same big window on two checks in a row and the program has run a few seconds,
    /// so a splash or start-up window that is about to disappear is never grabbed.</summary>
    private void TryDock()
    {
        var h = FindMainWindow();
        if (h == IntPtr.Zero) { _candidate = IntPtr.Zero; return; }
        GetWindowRect(h, out var r);
        var size = (r.Right - r.Left, r.Bottom - r.Top);
        bool bigEnough = size.Item1 >= 300 && size.Item2 >= 200;
        bool same = h == _candidate && size == _candidateSize;
        if (!same) _candidateSince = DateTime.UtcNow;
        _candidate = h; _candidateSize = size;
        bool old = true;
        try { old = _process is null || _process.HasExited || DateTime.Now - _process.StartTime >= MinProcessAge; } catch { }
        if (bigEnough && same && old && DateTime.UtcNow - _candidateSince >= TimeSpan.FromMilliseconds(500)) Dock(h);
    }

    /// <summary>Worker thread. Strips the caption and border, takes the window off the taskbar, makes it owned by the main window.</summary>
    private void Dock(IntPtr h)
    {
        try
        {
            var sw = Stopwatch.StartNew();
            _origStyle = GetWindowLongPtr(h, GWL_STYLE).ToInt64(); _origEx = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64(); _origOwner = GetWindow(h, GW_OWNER);
            GetWindowRect(h, out var before);
            AppLog.Write("pob", $"docking hwnd {h}: style 0x{_origStyle:X}, ex 0x{_origEx:X}, owner {_origOwner}, rect {before.Left},{before.Top},{before.Right},{before.Bottom}, maximised={IsZoomed(h)}, z-order {ZOrder(h)} (main window {ZOrder(_owner)})");
            if (IsZoomed(h)) ShowWindow(h, SW_RESTORE);

            long style = (_origStyle & ~(WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) | WS_POPUP;
            SetWindowLongPtr(h, GWL_STYLE, (IntPtr)style);
            long ex = (_origEx & ~(WS_EX_APPWINDOW | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_DLGMODALFRAME)) | WS_EX_TOOLWINDOW;
            SetWindowLongPtr(h, GWL_EXSTYLE, (IntPtr)ex);
            SetWindowLongPtr(h, GWLP_HWNDPARENT, _owner);

            var owner = GetWindow(h, GW_OWNER);
            long now = GetWindowLongPtr(h, GWL_STYLE).ToInt64();
            bool ownedOk = owner == _owner, styleOk = (now & WS_CAPTION) == 0;
            if (!ownedOk)
            {
                AppLog.Write("pob", $"docking failed: the window did not accept the main window as owner (owner is {owner}); leaving it as a normal window");
                Undock(h); Surface("Path of Building could not be docked, so it is shown as a normal window. Switch the PoB mode to Embedded in Settings if you prefer.");
                _docked = false; _candidate = IntPtr.Zero; _redocks = 99;   // do not try again
                return;
            }
            if (!styleOk) AppLog.Write("pob", $"the window kept its caption after restyling (style now 0x{now:X}); continuing");

            _hwnd = h;
            SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_ASYNCWINDOWPOS);
            lock (_gate) _hasApplied = false;
            _docked = true;
            GetWindowThreadProcessId(h, out var pid);
            ExternalWindowHost.TunePid(pid, true);
            AppLog.Write("pob", $"docked hwnd {h} (pid {pid}) in {sw.ElapsedMilliseconds} ms; owner {owner}, style 0x{now:X}");
            Dispatcher.BeginInvoke(() =>
            {
                if (_window?.Topmost == true) OnTopmostChanged(null, EventArgs.Empty);
                Sync(true);
                Report("Docked.");
            });
        }
        catch (Exception ex)
        {
            _docked = false;
            AppLog.Write("pob", "docking failed: " + ex.Message);
            Report($"Docking failed ({ex.Message}); Path of Building runs as a normal window.");
        }
    }

    /// <summary>Gives the window back its caption, border and taskbar button and removes the owner.</summary>
    private void Undock(IntPtr h)
    {
        try
        {
            SetWindowLongPtr(h, GWLP_HWNDPARENT, _origOwner);
            SetWindowLongPtr(h, GWL_STYLE, (IntPtr)_origStyle);
            SetWindowLongPtr(h, GWL_EXSTYLE, (IntPtr)_origEx);
            SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_ASYNCWINDOWPOS);
        }
        catch (Exception ex) { AppLog.Write("pob", "could not restore the window: " + ex.Message); }
    }

    /// <summary>Worker thread, about every 0.7 s once docked: notices a lost, restyled or moved window and puts things right.</summary>
    private void Watch()
    {
        var h = _hwnd;
        bool exited = false;
        try { exited = _process is null || _process.HasExited; } catch { exited = true; }

        if (h == IntPtr.Zero || !IsWindow(h))
        {
            if (exited && !_exitReported) { _exitReported = true; AppLog.Write("pob", "the program has exited"); Report("Path of Building was closed. Use Relaunch to start it again."); }
            else if (!exited) AppLog.Write("pob", "window lost, looking for it again");
            _docked = false; _hwnd = IntPtr.Zero; _candidate = IntPtr.Zero; lock (_gate) _hasApplied = false;
            return;
        }

        long style = GetWindowLongPtr(h, GWL_STYLE).ToInt64();
        var owner = GetWindow(h, GW_OWNER);
        if ((style & WS_CAPTION) != 0 || owner != _owner)
        {
            if (_redocks >= 5) { if (_redocks == 5) { _redocks++; AppLog.Write("pob", "the window keeps changing its own frame or owner; giving up on keeping it docked"); Report("Path of Building keeps changing its window, so docking was given up. Use Relaunch to try again."); } return; }
            _redocks++;
            AppLog.Write("pob", $"the window changed (caption={(style & WS_CAPTION) != 0}, owner {owner}, expected {_owner}); docking it again ({_redocks}/5)");
            _docked = false; _candidate = h; _candidateSince = DateTime.UtcNow.AddSeconds(-1); _candidateSize = (-1, -1);
            Dock(h);
            return;
        }

        // is it where it should be?
        bool visible = IsWindowVisible(h);
        var want = _want; bool wantShow = _wantShow;
        if (wantShow)
        {
            GetWindowRect(h, out var r);
            var actual = (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            bool off = !visible || PobDocking.Differs(actual, want, 3);
            if (off && !_sizeTimer.IsEnabled)
            {
                if (_mismatchLogs++ < 6) AppLog.Write("pob", $"window is not where the tab is (visible={visible}, at {actual.Item1},{actual.Item2} {actual.Item3}x{actual.Item4}, wanted {want.X},{want.Y} {want.W}x{want.H}); moving it");
                Place(want, true, true);
            }
        }
        else if (visible)
        {
            if (_mismatchLogs++ < 6) AppLog.Write("pob", "window is showing while its tab is hidden; hiding it");
            Place(want, false, true);
        }
    }

    // ---- tab shown / hidden -------------------------------------------------------------------
    private void OnShown()
    {
        var sw = Stopwatch.StartNew();
        _suppress = false;
        if (_docked) { Sync(true); var pid = ProcessIdOf(); Task.Run(() => ExternalWindowHost.TunePid(pid, true)); }
        LogUi("show", sw);
    }

    private void OnHidden()
    {
        var sw = Stopwatch.StartNew();
        if (_docked) { Place(_want, false, true); var pid = ProcessIdOf(); Task.Run(() => ExternalWindowHost.TunePid(pid, false)); }
        LogUi("hide", sw);
    }

    private uint ProcessIdOf() { var h = _hwnd; if (h == IntPtr.Zero) return 0; GetWindowThreadProcessId(h, out var pid); return pid; }

    private static void LogUi(string what, Stopwatch sw)
    {
        if (sw.ElapsedMilliseconds > 30) AppLog.Write("pob", $"tab {what}: {sw.ElapsedMilliseconds} ms of work on the UI thread (should be near 0)");
    }

    public void PrepareHide()
    {
        _suppress = true;
        if (_docked) Place(_want, false, true);
    }

    public void SetAirspaceHidden(bool hidden)
    {
        _airspace = hidden; _suppress = hidden;
        if (_docked) Sync(true);
    }

    /// <summary>The tab was opened: show the window in place and, if this app is the one in front, give Path of Building the keyboard focus.</summary>
    public void Nudge()
    {
        var sw = Stopwatch.StartNew();
        _suppress = false;
        if (_docked) { Sync(true); if (_window is { IsActive: true }) FocusChild(); }
        LogUi("switch", sw);
    }

    // ---- keyboard focus -------------------------------------------------------------------------
    /// <summary>Gives the program's window the keyboard focus. Done on a worker thread (activating another program's window can wait for it),
    /// and the log says afterwards whether the focus really went there.</summary>
    public void FocusChild()
    {
        var h = _hwnd;
        if (h == IntPtr.Zero || !_docked) { Task.Run(() => Surface(null)); return; }
        Task.Run(() =>
        {
            try
            {
                if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
                bool ok = SetForegroundWindow(h);
                string how = "SetForegroundWindow";
                if (!ok) { ForceForeground(h); how = "ForceForeground"; }
                Thread.Sleep(250);
                var fg = GetForegroundWindow();
                GetWindowThreadProcessId(fg, out var fgPid); GetWindowThreadProcessId(h, out var pobPid);
                AppLog.Write("pob", $"focus request ({how}): foreground window is now {fg}, {(fg == h ? "the program's window: typing goes to it" : fgPid == pobPid ? "another window of the program" : "NOT the program's window (typing will not reach it)")}");
            }
            catch (Exception ex) { AppLog.Write("pob", "focus request failed: " + ex.Message); }
        });
    }

    // ---- fallback / diagnostics ---------------------------------------------------------------
    /// <summary>Worker thread. Brings the program's own window to the front as a normal window, so it is never left hidden behind this one.</summary>
    private void Surface(string? message)
    {
        IntPtr target = _hwnd;
        if (target == IntPtr.Zero || !IsWindow(target)) target = FindMainWindow();
        if (target == IntPtr.Zero) { if (message is not null) AppLog.Write("pob", "no window to bring forward yet"); return; }
        if (IsIconic(target)) ShowWindow(target, SW_RESTORE);
        SetWindowPos(target, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        ForceForeground(target);
        AppLog.Write("pob", $"brought window {target} to the front (z-order {ZOrder(target)}, main window {ZOrder(_owner)})");
        if (message is not null) Report(message);
    }

    /// <summary>Position of a window in the stacking order (0 = in front of everything).</summary>
    private static int ZOrder(IntPtr h)
    {
        if (h == IntPtr.Zero) return -1;
        int n = 0;
        for (var w = GetWindow(h, GW_HWNDPREV); w != IntPtr.Zero && n < 5000; w = GetWindow(w, GW_HWNDPREV)) n++;
        return n;
    }

    private void DumpWindows(string when)
    {
        var proc = _process; if (proc is null) return;
        uint pid; try { pid = (uint)proc.Id; } catch { return; }
        var lines = new List<string>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var p);
            if (p != pid) return true;
            GetWindowRect(h, out var r);
            lines.Add($"hwnd {h} visible={IsWindowVisible(h)} owner={GetWindow(h, GW_OWNER)} iconic={IsIconic(h)} rect={r.Left},{r.Top},{r.Right},{r.Bottom} title=\"{GetTitle(h)}\"");
            return true;
        }, IntPtr.Zero);
        AppLog.Write("pob", $"windows of pid {pid} {when}: " + (lines.Count == 0 ? "none" : string.Join(" | ", lines)));
    }

    // ---- restart / shutdown ---------------------------------------------------------------------
    public async Task RestartAsync()
    {
        await Task.Run(() => CloseProgram(wait: true));
        _candidate = IntPtr.Zero; _redocks = 0;
    }

    public void Shutdown()
    {
        _sizeTimer.Stop();
        CloseProgram(wait: true);
    }

    private void CloseProgram(bool wait)
    {
        _cts?.Cancel();
        var h = _hwnd; var proc = _process;
        _docked = false; _hwnd = IntPtr.Zero; _process = null;
        lock (_gate) _hasApplied = false;
        try
        {
            if (proc is { HasExited: false })
            {
                if (h == IntPtr.Zero) h = proc.MainWindowHandle;
                if (h != IntPtr.Zero) PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                if (wait && !proc.WaitForExit(3000)) { AppLog.Write("pob", "the program did not close in 3 s; ending it"); proc.Kill(entireProcessTree: true); }
            }
        }
        catch { /* best effort */ }
    }

    private void Report(string s) { try { Dispatcher.BeginInvoke(() => StatusChanged?.Invoke(s)); } catch { } }
}
