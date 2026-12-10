using System.Diagnostics;

namespace PoE2Modpack.Services;

/// <summary>Restarting this app, and closing every running copy of it.</summary>
public static class AppLifecycle
{
    /// <summary>The name of this program's process; the "close every copy" action only ever touches processes with exactly this name.</summary>
    public const string ProcessName = "PoE2Essentials";
    public const string WaitArg = "--wait-for-pid";

    /// <summary>Reads "--wait-for-pid N" from the command line. Returns null when it is not there or not a number.</summary>
    public static int? ParseWaitPid(string[] args)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], WaitArg, StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out var pid) && pid > 0) return pid;
        return null;
    }

    /// <summary>Called at start-up of a restarted copy: waits (up to 15 seconds) for the copy it replaces to finish exiting,
    /// so the two never share the hotkeys, the tray or the settings file.</summary>
    public static void WaitForPrevious(string[] args)
    {
        if (ParseWaitPid(args) is not int pid) return;
        try { using var old = Process.GetProcessById(pid); old.WaitForExit(15000); }
        catch (ArgumentException) { /* it is already gone */ }
        catch (Exception ex) { AppLog.Write("lifecycle", "waiting for the previous copy failed: " + ex.Message); }
    }

    /// <summary>Starts a new copy of this app that waits for this one to exit. Returns false (and logs why) if it could not be started.</summary>
    public static bool StartReplacement()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            var psi = new ProcessStartInfo { FileName = exe, UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);      // started as "dotnet PoE2Essentials.dll": pass the dll along
            psi.ArgumentList.Add(WaitArg);
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(psi);
            return true;
        }
        catch (Exception ex) { AppLog.Write("lifecycle", "could not start the replacement copy: " + ex.Message); return false; }
    }

    /// <summary>Closes every other running copy of this app, including copies hidden in the tray, and the Path of Building each one started.
    /// A copy is asked to close first; any that is still running after about two seconds is ended. Returns how many copies were found.
    /// Does nothing unless this process is really named <see cref="ProcessName"/>, so it can never touch an unrelated program.</summary>
    public static int CloseOtherInstances()
    {
        var me = Process.GetCurrentProcess();
        if (!string.Equals(me.ProcessName, ProcessName, StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Write("lifecycle", $"not looking for other copies: this process is called \"{me.ProcessName}\", not \"{ProcessName}\"");
            return 0;
        }
        // Only copies in this Windows session: on a shared PC another user's copy is not ours to end.
        var others = Process.GetProcessesByName(ProcessName).Where(p => p.Id != me.Id && p.SessionId == me.SessionId).ToList();
        foreach (var p in others) { try { p.CloseMainWindow(); } catch { } }     // fails for copies hidden in the tray; they are ended below
        var deadline = DateTime.UtcNow.AddSeconds(2);
        foreach (var p in others)
        {
            try
            {
                var left = deadline - DateTime.UtcNow;
                if (left > TimeSpan.Zero) p.WaitForExit((int)left.TotalMilliseconds);
                if (!p.HasExited) { AppLog.Write("lifecycle", $"ending copy {p.Id}"); p.Kill(entireProcessTree: true); }
            }
            catch (Exception ex) { AppLog.Write("lifecycle", $"could not end copy {p.Id}: {ex.Message}"); }
            finally { p.Dispose(); }
        }
        return others.Count;
    }

    // ---- sign-out -------------------------------------------------------------------------
    private static string ResetFlag => Path.Combine(AppPaths.Root, "reset-web-data.flag");

    /// <summary>Asks for the browser profile (saved sign-ins, cookies, site data) to be deleted the next time the app starts, before any
    /// browser uses it. The caller restarts the app.</summary>
    public static void RequestWebDataReset()
    {
        try { File.WriteAllText(ResetFlag, DateTime.UtcNow.ToString("O")); }
        catch (Exception ex) { AppLog.Write("lifecycle", "could not request a sign-out: " + ex.Message); }
    }

    /// <summary>Called first thing at start-up. Deletes the browser profile if a sign-out was requested.</summary>
    public static void ApplyPendingWebDataReset()
    {
        try
        {
            if (!File.Exists(ResetFlag)) return;
            var dir = Path.Combine(AppPaths.Root, "webview");
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            File.Delete(ResetFlag);
            AppLog.Write("lifecycle", "saved sign-ins and site data were deleted");
        }
        catch (Exception ex) { AppLog.Write("lifecycle", "sign-out could not finish: " + ex.Message); }
    }
}
