using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using PoE2Modpack.Services;
using static PoE2Modpack.Hosting.NativeMethods;

namespace PoE2Modpack.Hosting;

/// <summary>
/// Hosts the main window of an UNMODIFIED external program (Path of Building) inside a tab by reparenting it.
/// It waits for the real window to settle before embedding, keeps checking afterwards (the program may recreate its window),
/// stops Windows from throttling it while it sits in a hidden tab (without taking CPU from this app), and wakes it up again when the tab is shown.
/// If embedding fails the program keeps running as a normal window (fallback mode).
/// </summary>
public sealed class ExternalWindowHost : HwndHost, IPobHost
{
    private IntPtr _host;
    private IntPtr _child;
    private Process? _process;
    private readonly string _titleHint;
    private readonly DispatcherTimer _monitor = new() { Interval = TimeSpan.FromSeconds(1) };
    private IntPtr _candidate;
    private RECT _candidateRect;
    private bool _launching;
    private DateTime _candidateSince;
    private int _reclaims;
    private DateTime _launchedAt;
    private uint _attachedTid;          // thread of the hosted program while its input queue is shared with ours (0 = not shared)
    private bool _mouseWasDown;
    private readonly DispatcherTimer _clickPoll = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
    private static readonly TimeSpan MinProcessAge = TimeSpan.FromSeconds(3);   // PoB restyles or replaces its first window while it starts up

    public bool IsEmbedded { get; private set; }
    public FrameworkElement Element => this;
    public bool IsForeground => _child != IntPtr.Zero && GetForegroundWindow() == _child;
    public Task RestartAsync() { Restart(); return Task.CompletedTask; }

    /// <summary>Hide the embedded window while a WPF overlay needs to cover its rectangle (a native window always draws above WPF content).</summary>
    public void SetAirspaceHidden(bool hidden)
    {
        if (hidden) PrepareHide();
        Visibility = hidden ? Visibility.Hidden : Visibility.Visible;
    }
    public bool IsRunning => _process is { HasExited: false };
    public event Action<string>? StatusChanged;
    public event Action? HostReady;

    public ExternalWindowHost(string titleHint)
    {
        _titleHint = titleHint;
        _monitor.Tick += (_, _) => Watch();
        _clickPoll.Tick += (_, _) => PollClick();
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) OnShown(); else OnHidden(); };
    }

    // ---- HwndHost plumbing -------------------------------------------------
    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _host = CreateWindowEx(0, "static", "", (int)(WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS),
            0, 0, 100, 100, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Dispatcher.BeginInvoke(() => HostReady?.Invoke());
        return new HandleRef(this, _host);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _monitor.Stop();
        Shutdown();           // must run before DestroyWindow, or the child dies with the host
        DestroyWindow(hwnd.Handle);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox) { base.OnWindowPositionChanged(rcBoundingBox); Fit(); }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { base.OnDpiChanged(oldDpi, newDpi); Fit(); }

    // ---- Launch / embed ----------------------------------------------------
    public async Task LaunchAsync(string exePath, TimeSpan? timeout = null)
    {
        if (_launching || IsRunning) return;
        if (!File.Exists(exePath)) { Report($"Executable not found: {exePath}"); return; }
        if (!WebPolicy.IsAcceptableProgramPath(exePath)) { Report("Path of Building must be a .exe on this computer (not on a network share)."); return; }

        _launching = true;
        try
        {
            Report("Launching…");
            _process = Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = Path.GetDirectoryName(exePath)!, UseShellExecute = false });
            if (_process is null) { Report("Failed to start process."); return; }
            AppLog.Write("pob", $"started pid {_process.Id}");
            _launchedAt = DateTime.UtcNow;
            _monitor.Start();

            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(45));
            bool dumped5 = false, dumped20 = false, surfaced = false;
            while (DateTime.UtcNow < deadline && !IsEmbedded)
            {
                await Task.Delay(100);
                TryEmbed();
                var age = DateTime.UtcNow - _launchedAt;
                // Evidence for the log, in case embedding does not work: which windows does the program have, and what are they like?
                if (!dumped5 && age.TotalSeconds >= 5 && !IsEmbedded) { dumped5 = true; DumpWindows("5 s after start"); }
                if (!dumped20 && age.TotalSeconds >= 20 && !IsEmbedded) { dumped20 = true; DumpWindows("20 s after start"); }
                // If it is still not inside the tab after a while, do not leave it hidden behind this window: show it.
                if (!surfaced && age.TotalSeconds >= 25 && !IsEmbedded) { surfaced = true; SurfaceUnembedded("It could not be placed inside this tab yet, so it is shown in its own window. It will still be moved in if possible."); }
            }
            if (!IsEmbedded) Report("Could not find the tool's window yet. It will be embedded as soon as it appears (or use Focus PoB).");
        }
        finally { _launching = false; }
    }

    /// <summary>Embeds the window only when it has been the same big window on two checks in a row, so a splash or
    /// start-up window that is about to disappear is never grabbed.</summary>
    private void TryEmbed()
    {
        var h = FindMainWindow();
        if (h == IntPtr.Zero) { _candidate = IntPtr.Zero; return; }
        GetWindowRect(h, out var r);
        bool bigEnough = r.Right - r.Left >= 300 && r.Bottom - r.Top >= 200;
        bool same = h == _candidate && r.Right - r.Left == _candidateRect.Right - _candidateRect.Left && r.Bottom - r.Top == _candidateRect.Bottom - _candidateRect.Top;
        if (!same) _candidateSince = DateTime.UtcNow;
        _candidate = h; _candidateRect = r;

        // Log evidence: embedding within the first moments of a launch was followed by "window lost" in earlier runs,
        // so wait until the program has been running a few seconds and the window has not changed.
        bool old = true;
        try { old = _process is null || _process.HasExited || DateTime.Now - _process.StartTime >= MinProcessAge; } catch { }
        if (bigEnough && same && old && DateTime.UtcNow - _candidateSince >= TimeSpan.FromMilliseconds(500)) Embed(h);
    }

    /// <summary>Top-level, visible, unowned window by PID; falls back to a title match
    /// (the program may relaunch itself after updating, which changes the PID).</summary>
    private IntPtr FindMainWindow()
    {
        IntPtr byPid = IntPtr.Zero, byTitle = IntPtr.Zero;
        uint pid = _process is null ? 0 : (uint)_process.Id;
        // A window that only matches by title could belong to another copy of the program, so it is used only when our own process is gone.
        bool allowTitle = _process is null || _process.HasExited;
        // Normally only unowned windows count. If the program has shown nothing like that for a while, a big owned window of our own process counts too.
        bool relaxed = pid != 0 && DateTime.UtcNow - _launchedAt > TimeSpan.FromSeconds(15);
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || h == _host) return true;
            GetWindowThreadProcessId(h, out var p);
            bool owned = GetWindow(h, GW_OWNER) != IntPtr.Zero;
            if (owned && !(relaxed && p == pid && IsBig(h))) return true;
            var title = GetTitle(h);
            if (title.Length == 0) return true;
            if (p == pid && pid != 0 && byPid == IntPtr.Zero) byPid = h;
            if (allowTitle && byTitle == IntPtr.Zero && title.Contains(_titleHint, StringComparison.OrdinalIgnoreCase)) byTitle = h;
            return true;
        }, IntPtr.Zero);
        return byPid != IntPtr.Zero ? byPid : byTitle;
    }

    private static bool IsBig(IntPtr h) => GetWindowRect(h, out var r) && r.Right - r.Left >= 300 && r.Bottom - r.Top >= 200;

    /// <summary>Writes every window of the program to the log (visible, owner, size, title), to see why one was not embedded.</summary>
    private void DumpWindows(string when)
    {
        if (_process is null) return;
        uint pid = (uint)_process.Id;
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

    /// <summary>Brings the program's own window to the front. Used when it cannot be placed in the tab, so that it is never left
    /// behind this window where nobody can see it.</summary>
    private void SurfaceUnembedded(string message)
    {
        if (_process is null || _process.HasExited) return;
        uint pid = (uint)_process.Id;
        IntPtr target = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var p);
            if (p == pid && IsWindowVisible(h) && IsBig(h) && GetAncestor(h, GA_PARENT) != _host) { target = h; return false; }
            return true;
        }, IntPtr.Zero);
        if (target == IntPtr.Zero) return;
        if (IsIconic(target)) ShowWindow(target, SW_RESTORE);
        SetWindowPos(target, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        ForceForeground(target);
        AppLog.Write("pob", $"brought window {target} to the front (not embedded)");
        Report(message);
    }

    private void Embed(IntPtr hwnd)
    {
        try
        {
            _child = hwnd;
            SetParent(_child, _host);
            if (GetAncestor(_child, GA_PARENT) != _host)
            {
                AppLog.Write("pob", $"SetParent did not take effect for hwnd {_child}; not embedding it");
                _child = IntPtr.Zero; IsEmbedded = false;
                return;
            }

            long style = GetWindowLongPtr(_child, GWL_STYLE).ToInt64();
            style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
            style |= WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS;
            SetWindowLongPtr(_child, GWL_STYLE, (IntPtr)style);

            long ex = GetWindowLongPtr(_child, GWL_EXSTYLE).ToInt64();
            ex &= ~(WS_EX_APPWINDOW | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_DLGMODALFRAME);
            SetWindowLongPtr(_child, GWL_EXSTYLE, (IntPtr)ex);

            SetWindowPos(_child, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOACTIVATE);
            ShowWindow(_child, SW_SHOWNA);
            SetWindowPos(_child, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);   // on top of anything else inside the tab
            IsEmbedded = true;
            Fit(); Redraw();
            GetWindowThreadProcessId(_child, out var pid);
            TunePid(pid, IsVisible);
            StartInput();
            AppLog.Write("pob", $"embedded hwnd {_child} (pid {pid})");
            Report("Embedded.");
        }
        catch (Exception ex)
        {
            IsEmbedded = false;
            AppLog.Write("pob", "embed failed: " + ex.Message);
            Report($"Embedding failed ({ex.Message}); running as a normal window.");
        }
    }

    /// <summary>Runs every second: re-embeds if the program recreated its window or the window was lost, and makes sure it is shown.
    /// "Still ours" means: a real child of the host (not merely owned by it), still styled as a child, and lying inside the host's rectangle.</summary>
    private void Watch()
    {
        if (_process is null) return;
        if (!IsEmbedded || _child == IntPtr.Zero || !IsWindow(_child))
        {
            if (IsEmbedded) { AppLog.Write("pob", "window lost, looking for it again"); IsEmbedded = false; _child = IntPtr.Zero; _candidate = IntPtr.Zero; }
            if (!_launching) TryEmbed();
            return;
        }

        bool parentOk = GetAncestor(_child, GA_PARENT) == _host;
        bool childStyle = (GetWindowLongPtr(_child, GWL_STYLE).ToInt64() & WS_CHILD) != 0;
        if (!parentOk || !childStyle)
        {
            if (_reclaims >= 5)
            {
                if (_reclaims == 5) { _reclaims++; AppLog.Write("pob", "the window keeps leaving the tab; giving up on re-embedding it"); SurfaceUnembedded("Path of Building keeps leaving this tab, so it is shown in its own window. Use Relaunch to try again."); }
                return;
            }
            _reclaims++;
            GetWindowRect(_child, out var cr);
            AppLog.Write("pob", $"window left the tab (real parent ok={parentOk}, child style={childStyle}, rect {cr.Left},{cr.Top},{cr.Right},{cr.Bottom}); embedding it again ({_reclaims}/5)");
            IsEmbedded = false;
            Embed(_child);
            return;
        }

        if (IsVisible)
        {
            if (!IsWindowVisible(_child)) ShowWindow(_child, SW_SHOWNA);
            if (GetWindowRect(_child, out var c) && GetWindowRect(_host, out var h))
            {
                bool inside = c.Left >= h.Left - 3 && c.Top >= h.Top - 3 && c.Right <= h.Right + 3 && c.Bottom <= h.Bottom + 3;
                if (!inside) { AppLog.Write("pob", $"window outside the tab (rect {c.Left},{c.Top},{c.Right},{c.Bottom}, tab {h.Left},{h.Top},{h.Right},{h.Bottom}); fitting it"); Fit(); }
            }
        }
    }

    private void Fit()
    {
        if (!IsEmbedded || _child == IntPtr.Zero || !IsWindow(_child)) return;
        GetClientRect(_host, out var r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return;
        // Resizing makes the program rebuild its drawing surface, which is slow, so only do it when the size really differs.
        if (GetClientRect(_child, out var cur) && cur.Right - cur.Left == w && cur.Bottom - cur.Top == h && GetParentOrigin(_child)) return;
        // Asynchronous: the request is queued for the hosted program, so a busy program can never make this window wait.
        SetWindowPos(_child, IntPtr.Zero, 0, 0, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    }

    /// <summary>True when the child sits at the top-left corner of the host (so only its size needed checking).</summary>
    private bool GetParentOrigin(IntPtr child)
    {
        if (!GetWindowRect(child, out var c) || !GetWindowRect(_host, out var h)) return false;
        return c.Left == h.Left && c.Top == h.Top;
    }

    private void Redraw()
    {
        if (_child != IntPtr.Zero && IsWindow(_child))
            RedrawWindow(_child, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN);   // asks for a repaint; does not wait for it
    }

    // ---- tab shown / hidden ------------------------------------------------
    /// <summary>The tab became visible again: re-fit (with a one pixel wobble so the program sees a real size change), redraw,
    /// tell it that it is active, give it focus and full speed. This is what stops the "frame drops after returning to the tab".</summary>
    public void Nudge()
    {
        if (!IsEmbedded || _child == IntPtr.Zero || !IsWindow(_child)) return;
        var child = _child;
        Fit();                                   // only changes anything if the size differs
        SetWindowPos(child, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_ASYNCWINDOWPOS);
        Redraw();
        // Tell the program it is active. This waits for the program, which may be busy for a while, so it is done off the UI thread
        // and with a time limit: switching tabs must never wait for Path of Building.
        Task.Run(() =>
        {
            SendMessageTimeout(child, WM_ACTIVATE, (IntPtr)1, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out _);
            SendMessageTimeout(child, WM_SETFOCUS, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out _);
        });
        FocusChild();
    }

    private void OnShown()
    {
        if (!IsEmbedded) return;
        GetWindowThreadProcessId(_child, out var pid);
        Task.Run(() => TunePid(pid, true));      // opening the process and setting its priority is not UI work
        StartInput();
        Dispatcher.BeginInvoke(Nudge, DispatcherPriority.Loaded);
    }

    private void OnHidden()
    {
        if (!IsEmbedded) return;
        GetWindowThreadProcessId(_child, out var pid);
        Task.Run(() => TunePid(pid, false));
        StopInput();
    }

    /// <summary>Called just before this tab is hidden. Hiding the tab hides the program's window too, and hiding a window that belongs to
    /// another program normally waits until that program answers (which can take a whole frame or more while it is busy). Asking for
    /// the program's window to be hidden first, as a queued request, means the tab switch itself does not have to wait for it.</summary>
    public void PrepareHide()
    {
        StopInput();
        if (IsEmbedded && _child != IntPtr.Zero && IsWindow(_child))
            SetWindowPos(_child, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW | SWP_ASYNCWINDOWPOS);
    }

    // ---- Keyboard focus -----------------------------------------------------
    // Keystrokes go to the program that owns the focused window. For a window of another program inside ours, that only works while
    // the two programs share one input queue, so while this tab is in front the queues are joined (and separated again when it is hidden,
    // so a busy Path of Building cannot hold up the other tabs).
    private void StartInput()
    {
        if (!IsEmbedded || _child == IntPtr.Zero || !IsVisible) return;
        AttachInput();
        _clickPoll.Start();
    }

    private void StopInput()
    {
        _clickPoll.Stop(); _mouseWasDown = false;
        DetachInput();
    }

    private void AttachInput()
    {
        uint tid = GetWindowThreadProcessId(_child, out _);
        if (tid == 0 || tid == _attachedTid) return;
        DetachInput();
        if (AttachThreadInput(GetCurrentThreadId(), tid, true)) _attachedTid = tid;
        else AppLog.Write("pob", "could not share the input queue with the program; typing may not reach it");
    }

    private void DetachInput()
    {
        if (_attachedTid == 0) return;
        AttachThreadInput(GetCurrentThreadId(), _attachedTid, false);
        _attachedTid = 0;
    }

    /// <summary>A click inside the program's area gives it the keyboard focus, as a click does for any window.</summary>
    private void PollClick()
    {
        if (!IsEmbedded || !IsVisible || _child == IntPtr.Zero) return;
        bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0;   // VK_LBUTTON
        if (down && !_mouseWasDown && GetCursorPos(out var pt))
        {
            var under = WindowFromPoint(pt);
            if (under == _child || (under != IntPtr.Zero && IsChild(_child, under))) FocusChild();
        }
        _mouseWasDown = down;
    }

    /// <summary>Windows 11 puts programs whose windows are hidden or covered into "efficiency mode" and also stops honouring their
    /// high-resolution timer request. A program that asked for that timer once at start-up (as many game-style render loops do) then
    /// stays slow after it comes back, until it is restarted. Opt the program out of both, and run it at normal priority while its
    /// tab is in front and slightly lower while the tab is hidden.</summary>
    internal static void TunePid(uint pid, bool active)
    {
        if (pid == 0) return;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            // ControlMask says which behaviours we are setting; StateMask 0 means "do not throttle" for each of them.
            const uint ExecutionSpeed = 0x1, IgnoreTimerResolution = 0x4;
            var state = new PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = ExecutionSpeed | IgnoreTimerResolution, StateMask = 0 };
            bool ok = SetProcessInformation(p.Handle, 4 /* ProcessPowerThrottling */, ref state, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            if (!ok)
            {
                // Older Windows versions don't know the timer flag; fall back to the speed flag alone.
                state.ControlMask = ExecutionSpeed;
                ok = SetProcessInformation(p.Handle, 4, ref state, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            }
            if (!ok) AppLog.Write("pob", $"power-throttling opt-out failed (Win32 error {Marshal.GetLastWin32Error()})");
            // Never above normal: at a higher priority Path of Building (which uses a full core while drawing) took CPU time away from this
            // app's own window and made every tab switch stutter. In a hidden tab it only gets what is left over.
            p.PriorityClass = active ? ProcessPriorityClass.Normal : ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) { AppLog.Write("pob", "could not tune process: " + ex.Message); }
    }

    // ---- Focus -------------------------------------------------------------
    /// <summary>Give keyboard focus to the hosted window (cross-process, so attach input queues briefly).</summary>
    public void FocusChild()
    {
        var target = _child != IntPtr.Zero ? _child : FindMainWindow();
        if (target == IntPtr.Zero) return;
        if (!IsEmbedded) { ShowWindow(target, SW_RESTORE); SetForegroundWindow(target); return; }

        if (IsVisible) AttachInput();      // stays joined while the tab is in front, so the focus (and the typing) stays with the program
        SetFocus(target);
    }

    // ---- Shutdown ----------------------------------------------------------
    public void Shutdown()
    {
        _monitor.Stop(); StopInput();
        try
        {
            if (IsEmbedded && IsWindow(_child)) SetParent(_child, IntPtr.Zero); // detach so host teardown can't kill it
            if (_process is { HasExited: false })
            {
                var h = _child != IntPtr.Zero ? _child : _process.MainWindowHandle;
                if (h != IntPtr.Zero) PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                if (!_process.WaitForExit(3000)) _process.Kill(entireProcessTree: true);
            }
        }
        catch { /* best effort on shutdown */ }
        IsEmbedded = false;
        _child = IntPtr.Zero;
        _process = null;
    }

    /// <summary>Close and start again (the Relaunch button).</summary>
    public void Restart() { Shutdown(); _candidate = IntPtr.Zero; _reclaims = 0; }

    private void Report(string s) => Dispatcher.Invoke(() => StatusChanged?.Invoke(s));
}
