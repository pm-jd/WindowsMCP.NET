using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WindowsMcpNet.Config;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

public enum HookEvent { Ignore, Move, ButtonOrWheel }

/// <summary>Pure rules for the hook callbacks: which events are the server's own (tagged in
/// <c>dwExtraInfo</c>) and which input messages can be a takeover.</summary>
internal static class HookClassifier
{
    public static bool IsOwn(nuint extraInfo) => extraInfo == InputTag.Value;

    /// <summary>The key press Windows itself injects while it serves a UI Automation call (select, set value, set
    /// focus): the reserved key 0xB9, which no keyboard sends. It is not the person, and the server's own element
    /// actions cause it.</summary>
    public static bool IsAccessibilityKey(uint vk, uint flags) =>
        vk == 0xB9 && (flags & InputHooks.LLKHF_INJECTED) != 0;

    /// <summary>A move event the server caused: tagged, or the echo of one of its own recent <c>SetCursorPos</c>
    /// calls (which carry no tag) at exactly a point it set.</summary>
    public static bool IsOwnMove(nuint extraInfo, Point pt) => IsOwn(extraInfo) || ServerCursor.WasSetTo(pt);

    public static HookEvent ClassifyMouse(int message) => message switch
    {
        0x0200 => HookEvent.Move,                          // WM_MOUSEMOVE
        0x0201 or 0x0204 or 0x0207 or 0x020B               // WM_L/R/M/XBUTTONDOWN
            or 0x020A or 0x020E => HookEvent.ButtonOrWheel, // WM_MOUSEWHEEL, WM_MOUSEHWHEEL
        _ => HookEvent.Ignore,
    };

    public static HookEvent ClassifyKeyboard(int message) => message switch
    {
        0x0100 or 0x0104 => HookEvent.ButtonOrWheel, // WM_KEYDOWN, WM_SYSKEYDOWN
        _ => HookEvent.Ignore,
    };
}

/// <summary>Pure rules that keep the hooks alive: Windows removes a low-level hook whose callback took longer
/// than <c>LowLevelHooksTimeout</c> without telling the application, and hooks cannot be installed while
/// there is no interactive desktop.</summary>
internal static class HookWatchdog
{
    public const uint StaleAfterMs = 2000;
    public const long RetryEveryMs = 5000;

    /// <summary>The system saw input (<c>GetLastInputInfo</c>) clearly later than the last event the hooks
    /// saw (own events included): the hooks are gone. Both are <c>GetTickCount</c> values (wrap-safe).</summary>
    public static bool IsStale(uint lastSystemInput, uint lastHookEvent) =>
        unchecked((int)(lastSystemInput - lastHookEvent)) > StaleAfterMs;

    public static bool ShouldRetryInstall(bool enabled, bool running, long msSinceLastAttempt) =>
        enabled && !running && msSinceLastAttempt >= RetryEveryMs;
}

/// <summary>
/// Runs control status: the hook thread (a <see cref="StaLoop"/> that owns only the low-level mouse and keyboard
/// hooks and a one-second timer for the guard's auto-release, the hook watchdog and install retries) and, apart
/// from it, the overlay thread (the overlay windows). Started by both transports. The hook thread does nothing
/// else: while it is busy every input event of the machine waits for it, and Windows silently removes a
/// low-level hook whose callback exceeds <c>LowLevelHooksTimeout</c> - painting or creating windows there could
/// cost the hook. The watchdog notices a removed hook (the system saw input the hook did not) and installs it
/// again; while hooks cannot be installed (no interactive desktop, e.g. the session was locked at start) the
/// install is retried every 5 s.
/// </summary>
public sealed unsafe class ControlHost(ControlGuard guard, ControlConfig config, CaptureSuspension suspension, ILogger<ControlHost> logger)
    : IHostedService, IDisposable
{
    // The hook callbacks are static (unmanaged function pointers); there is one host per process.
    private static ControlGuard? s_guard;
    private static nint s_mouseHook, s_keyboardHook;
    private static int s_lastHookEvent; // Environment.TickCount of the last event either hook saw (own included)

    private readonly StaLoop _hooks = new("WindowsMCP control hooks", logger);
    private readonly StaLoop _overlayThread = new("WindowsMCP control overlay", logger);
    private ControlOverlay? _overlay;
    private long _lastInstallAttempt;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!guard.Enabled)
        {
            logger.LogInformation("Control status switched off");
            return Task.CompletedTask;
        }

        ServerCursor.MovedByServer = guard.OnServerCursorMoved;
        _hooks.Start(InstallHooks, OnTimer, () =>
        {
            Unhook();
            guard.SetHooksRunning(false, "the server is stopping");
        });

        if (!config.Overlay)
            logger.LogInformation("Control overlay switched off");
        else if (!OverlaySupport.IsSupported(Environment.OSVersion.Version.Build, config.OverlayExcludeFromCapture))
            logger.LogWarning("Control overlay excluded from capture needs Windows 10 2004 (build 19041) or later; running without it");
        else
        {
            logger.LogInformation("Control overlay: {Mode}", config.OverlayExcludeFromCapture
                ? "excluded from screen capture (not visible through remote support)"
                : "visible to screen capture (remote support), hidden for the server's own screenshots");
            _overlayThread.Start(
                () => _overlay = new ControlOverlay(guard, suspension, config.OverlayExcludeFromCapture, _overlayThread.Post, logger),
                onExit: () => _overlay?.Dispose());
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _overlayThread.Stop();
        _hooks.Stop();
        ServerCursor.MovedByServer = null;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _hooks.Dispose();
        _overlayThread.Dispose();
    }

    /// <summary>Hook thread, once a second.</summary>
    private void OnTimer()
    {
        guard.Tick();

        var sinceAttempt = Environment.TickCount64 - _lastInstallAttempt;
        if (HookWatchdog.ShouldRetryInstall(guard.Enabled, guard.Active, sinceAttempt))
        {
            InstallHooks();
            return;
        }

        if (guard.Active && InputHooks.GetLastInputTick() is { } lastInput
            && HookWatchdog.IsStale(lastInput, unchecked((uint)Volatile.Read(ref s_lastHookEvent))))
        {
            logger.LogWarning("The input hooks stopped receiving events (removed by Windows?): installing them again");
            Unhook();
            InstallHooks();
        }
    }

    private void InstallHooks()
    {
        _lastInstallAttempt = Environment.TickCount64;
        if (User32.GetForegroundWindow() == 0)
        {
            guard.SetHooksRunning(false, "no interactive desktop (session disconnected or not rendered)");
            logger.LogWarning("Control status inactive: no interactive desktop");
            return;
        }

        s_guard = guard;
        var module = InputHooks.GetModuleHandleW(null);
        s_mouseHook = InputHooks.SetWindowsHookExW(InputHooks.WH_MOUSE_LL,
            (nint)(delegate* unmanaged<int, nint, nint, nint>)&MouseProc, module, 0);
        var mouseError = Marshal.GetLastPInvokeError();
        s_keyboardHook = InputHooks.SetWindowsHookExW(InputHooks.WH_KEYBOARD_LL,
            (nint)(delegate* unmanaged<int, nint, nint, nint>)&KeyboardProc, module, 0);
        var keyboardError = Marshal.GetLastPInvokeError();

        if (s_mouseHook == 0 || s_keyboardHook == 0)
        {
            var error = s_mouseHook == 0 ? mouseError : keyboardError;
            Unhook();
            var reason = $"the input hooks could not be installed: {new Win32Exception(error).Message}";
            guard.SetHooksRunning(false, reason);
            logger.LogWarning("Control status inactive: {Reason}", reason);
            return;
        }

        Volatile.Write(ref s_lastHookEvent, Environment.TickCount);
        guard.SetHooksRunning(true, null);
        logger.LogInformation("Control status active (idle timeout {Idle} s, auto-release {Release} s)",
            guard.IdleTimeoutSeconds, guard.AutoReleaseSeconds);
    }

    private static void Unhook()
    {
        if (s_mouseHook != 0) InputHooks.UnhookWindowsHookEx(s_mouseHook);
        if (s_keyboardHook != 0) InputHooks.UnhookWindowsHookEx(s_keyboardHook);
        s_mouseHook = s_keyboardHook = 0;
    }

    [UnmanagedCallersOnly]
    private static nint MouseProc(int nCode, nint wParam, nint lParam)
    {
        // An exception escaping an UnmanagedCallersOnly method ends the process: swallow everything here.
        try
        {
            Volatile.Write(ref s_lastHookEvent, Environment.TickCount);
            if (nCode >= 0 && s_guard is { } g)
                OnMouse(g, (int)wParam, in *(InputHooks.MSLLHOOKSTRUCT*)lParam);
        }
        catch { /* never let the input hook fail */ }
        return InputHooks.CallNextHookEx(0, nCode, wParam, lParam);
    }

    private static void OnMouse(ControlGuard g, int message, in InputHooks.MSLLHOOKSTRUCT info)
    {
        switch (HookClassifier.ClassifyMouse(message))
        {
            case HookEvent.Move:
                var pt = new Point(info.pt.X, info.pt.Y);
                // An own move is ignored: InputFactory.MoveCursor already re-anchored the guard at the new point, and
                // a late echo must not move the anchor back to an older one.
                if (!HookClassifier.IsOwnMove(info.dwExtraInfo, pt)) g.OnUserMouseMove(pt);
                break;
            case HookEvent.ButtonOrWheel:
                if (!HookClassifier.IsOwn(info.dwExtraInfo)) g.OnUserButtonKeyOrWheel();
                break;
        }
    }

    [UnmanagedCallersOnly]
    private static nint KeyboardProc(int nCode, nint wParam, nint lParam)
    {
        try
        {
            Volatile.Write(ref s_lastHookEvent, Environment.TickCount);
            if (nCode >= 0 && s_guard is { } g)
            {
                ref readonly var info = ref *(InputHooks.KBDLLHOOKSTRUCT*)lParam;
                if (!HookClassifier.IsOwn(info.dwExtraInfo) && !HookClassifier.IsAccessibilityKey(info.vkCode, info.flags)
                    && HookClassifier.ClassifyKeyboard((int)wParam) == HookEvent.ButtonOrWheel)
                    g.OnUserButtonKeyOrWheel();
            }
        }
        catch { /* never let the input hook fail */ }
        return InputHooks.CallNextHookEx(0, nCode, wParam, lParam);
    }
}
