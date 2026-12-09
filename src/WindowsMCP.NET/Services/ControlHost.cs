using System.Collections.Concurrent;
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

/// <summary>
/// Runs the control thread: one STA thread with a message loop that owns the low-level mouse and keyboard hooks
/// (feeding <see cref="ControlGuard"/>), a one-second timer for the guard's auto-release, and — through
/// <see cref="Post"/> — any window work that must happen on it (the overlay). Started by both transports.
/// The hook callbacks only classify and hand the event to the guard: Windows silently removes a low-level hook
/// whose callback exceeds <c>LowLevelHooksTimeout</c>.
/// </summary>
public sealed unsafe class ControlHost(ControlGuard guard, ControlConfig config, ILogger<ControlHost> logger) : IHostedService, IDisposable
{
    private const uint WM_RUN_POSTED = InputHooks.WM_APP + 1;

    // The hook callbacks are static (unmanaged function pointers); there is one host per process.
    private static ControlGuard? s_guard;
    private static nint s_mouseHook, s_keyboardHook;

    private readonly ConcurrentQueue<Action> _posted = new();
    private readonly ManualResetEventSlim _ready = new();
    private Thread? _thread;
    private ControlOverlay? _overlay;

    /// <summary>The control thread's id once it runs (0 before).</summary>
    public uint ThreadId { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!guard.Enabled)
        {
            logger.LogInformation("Control status switched off");
            return Task.CompletedTask;
        }
        _thread = new Thread(Run) { IsBackground = true, Name = "WindowsMCP control" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5), cancellationToken);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_thread is null) return Task.CompletedTask;
        InputHooks.PostThreadMessageW(ThreadId, InputHooks.WM_QUIT, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
        return Task.CompletedTask;
    }

    public void Dispose() => _ready.Dispose();

    /// <summary>Runs <paramref name="action"/> on the control thread. False when the thread does not run.</summary>
    public bool Post(Action action)
    {
        if (ThreadId == 0) return false;
        _posted.Enqueue(action);
        return InputHooks.PostThreadMessageW(ThreadId, WM_RUN_POSTED, 0, 0);
    }

    private void Run()
    {
        ThreadId = Kernel32.GetCurrentThreadId();
        InputHooks.PeekMessageW(out _, 0, 0, 0, InputHooks.PM_NOREMOVE); // create the queue before Post is used
        try
        {
            InstallHooks();
            InputHooks.SetTimer(0, 0, 1000, 0);
            if (config.Overlay && guard.Active)
            {
                try { _overlay = new ControlOverlay(guard, this, logger); }
                catch (Exception ex) { logger.LogWarning(ex, "Control overlay could not be created"); }
            }
        }
        finally
        {
            _ready.Set();
        }

        while (InputHooks.GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.hwnd == 0 && msg.message == WM_RUN_POSTED)
            {
                RunPosted();
                continue;
            }
            if (msg.hwnd == 0 && msg.message == InputHooks.WM_TIMER)
            {
                guard.Tick();
                continue;
            }
            InputHooks.TranslateMessage(in msg);
            InputHooks.DispatchMessageW(in msg);
        }

        RunPosted();
        _overlay?.Dispose();
        Unhook();
        guard.SetHooksRunning(false, "the server is stopping");
    }

    private void RunPosted()
    {
        while (_posted.TryDequeue(out var action))
        {
            try { action(); }
            catch (Exception ex) { logger.LogWarning(ex, "Control thread work item failed"); }
        }
    }

    private void InstallHooks()
    {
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
            if (nCode >= 0 && s_guard is { } g)
                OnMouse(g, (int)wParam, in *(InputHooks.MSLLHOOKSTRUCT*)lParam);
        }
        catch { /* never let the input hook fail */ }
        return InputHooks.CallNextHookEx(0, nCode, wParam, lParam);
    }

    private static void OnMouse(ControlGuard g, int message, in InputHooks.MSLLHOOKSTRUCT info)
    {
        if (HookClassifier.IsOwn(info.dwExtraInfo)) return;
        switch (HookClassifier.ClassifyMouse(message))
        {
            case HookEvent.Move: g.OnUserMouseMove(new Point(info.pt.X, info.pt.Y)); break;
            case HookEvent.ButtonOrWheel: g.OnUserButtonKeyOrWheel(); break;
        }
    }

    [UnmanagedCallersOnly]
    private static nint KeyboardProc(int nCode, nint wParam, nint lParam)
    {
        try
        {
            if (nCode >= 0 && s_guard is { } g)
            {
                ref readonly var info = ref *(InputHooks.KBDLLHOOKSTRUCT*)lParam;
                if (!HookClassifier.IsOwn(info.dwExtraInfo) && HookClassifier.ClassifyKeyboard((int)wParam) == HookEvent.ButtonOrWheel)
                    g.OnUserButtonKeyOrWheel();
            }
        }
        catch { /* never let the input hook fail */ }
        return InputHooks.CallNextHookEx(0, nCode, wParam, lParam);
    }
}
