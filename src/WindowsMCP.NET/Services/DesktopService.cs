using FuzzySharp;
using WindowsMcpNet.Models;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

public sealed class DesktopService
{
    private readonly ILogger<DesktopService> _logger;

    public DesktopService(ILogger<DesktopService> logger)
    {
        _logger = logger;
    }

    public List<WindowInfo> ListWindows()
    {
        var windows = new List<WindowInfo>();
        User32.EnumWindows((hWnd, _) =>
        {
            if (!User32.IsWindowVisible(hWnd)) return true;

            var titleBuf = new char[256];
            var titleLen = User32.GetWindowTextW(hWnd, titleBuf, 256);
            if (titleLen == 0) return true;

            var title = new string(titleBuf, 0, titleLen);
            User32.GetWindowThreadProcessId(hWnd, out var pid);
            User32.GetWindowRect(hWnd, out var rect);

            windows.Add(new WindowInfo(
                Handle: hWnd,
                Title: title,
                ProcessId: pid,
                X: rect.Left, Y: rect.Top,
                Width: rect.Right - rect.Left,
                Height: rect.Bottom - rect.Top,
                IsVisible: true));
            return true;
        }, nint.Zero);
        return windows;
    }

    public WindowInfo? GetForegroundWindow()
    {
        var hWnd = User32.GetForegroundWindow();
        if (hWnd == nint.Zero) return null;

        var titleBuf = new char[256];
        var titleLen = User32.GetWindowTextW(hWnd, titleBuf, 256);
        var title = titleLen > 0 ? new string(titleBuf, 0, titleLen) : "";

        User32.GetWindowThreadProcessId(hWnd, out var pid);
        User32.GetWindowRect(hWnd, out var rect);

        return new WindowInfo(hWnd, title, pid,
            rect.Left, rect.Top,
            rect.Right - rect.Left, rect.Bottom - rect.Top, true);
    }

    /// <summary>
    /// Enumerates all visible top-level windows with their owning process names,
    /// then delegates matching to ProcessWindowMatcher.
    /// Preserves Z-order (EnumWindows returns top-to-bottom).
    /// </summary>
    public List<(WindowInfo Window, string ProcessName)> FindMatches(string name)
    {
        var windows = ListWindows();  // Z-ordered via EnumWindows
        var pidToName = new Dictionary<uint, string>();

        foreach (var proc in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                pidToName[(uint)proc.Id] = proc.ProcessName;
            }
            catch { /* access denied — skip */ }
            finally { proc.Dispose(); }
        }

        var candidates = windows
            .Where(w => pidToName.ContainsKey(w.ProcessId))
            .Select(w => (Process: new ProcessSnapshot(w.ProcessId, pidToName[w.ProcessId]),
                          Window: w));

        return ProcessWindowMatcher.Match(candidates, name);
    }

    /// <summary>
    /// Brings a window to the foreground. Windows lets <c>SetForegroundWindow</c> through only
    /// for a thread that shares input state with the current foreground window, so the calling
    /// thread is attached to the thread of the window that is in front now (not to the target's
    /// thread, which holds no foreground right). Returns whether the window is in front
    /// afterwards; false means the foreground lock held (the window may flash in the taskbar).
    /// </summary>
    public bool BringToForeground(nint hWnd)
    {
        if (User32.IsIconic(hWnd))
            User32.ShowWindow(hWnd, User32.SW_RESTORE);

        nint foreground = User32.GetForegroundWindow();
        if (foreground == hWnd)
            return true;

        uint currentThread    = Kernel32.GetCurrentThreadId();
        uint foregroundThread = foreground == 0 ? 0 : User32.GetWindowThreadProcessId(foreground, out _);

        bool attached = foregroundThread != 0 && foregroundThread != currentThread
            && User32.AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            User32.SetForegroundWindow(hWnd);
            User32.BringWindowToTop(hWnd);
        }
        finally
        {
            if (attached)
                User32.AttachThreadInput(currentThread, foregroundThread, false);
        }

        return User32.GetForegroundWindow() == hWnd;
    }

    public WindowInfo? SwitchToWindow(string name)
    {
        var windows = ListWindows();
        var best = windows
            .Select(w => (Window: w, Score: Fuzz.PartialRatio(name.ToLowerInvariant(), w.Title.ToLowerInvariant())))
            .OrderByDescending(x => x.Score)
            .FirstOrDefault();

        if (best.Score < 60) return null;

        if (BringToForeground(best.Window.Handle))
            _logger.LogInformation("Switched to window: {Title}", best.Window.Title);
        else
            _logger.LogWarning("Window {Title} did not come to the foreground", best.Window.Title);
        return best.Window;
    }

    public bool ResizeWindow(nint hWnd, int x, int y, int width, int height)
    {
        return User32.MoveWindow(hWnd, x, y, width, height, true);
    }

    public Task<WindowInfo?> LaunchApp(string name) => LaunchApp(name, null);

    public async Task<WindowInfo?> LaunchApp(string name, string? launchCommand, CancellationToken ct = default)
    {
        var target = string.IsNullOrWhiteSpace(launchCommand) ? name : launchCommand;
        _logger.LogInformation("Launching app: {Name} (command={Command})", name, target);

        var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = target,
            UseShellExecute = true,
        });

        if (process is null) return null;

        try
        {
            process.WaitForInputIdle(3000);
        }
        catch (InvalidOperationException)
        {
            // Console apps and URI launches have no message loop; the launch itself succeeded.
        }
        await Task.Delay(500, ct);

        var windows = ListWindows();
        return windows.FirstOrDefault(w => w.ProcessId == (uint)process.Id);
    }
}
