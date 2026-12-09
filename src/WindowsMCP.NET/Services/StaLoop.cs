using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

/// <summary>
/// A background STA thread with a Win32 message loop: windows and low-level hooks created on it get their
/// messages, <see cref="Post"/> runs work on it, and an optional one-second timer calls back on it.
/// </summary>
internal sealed class StaLoop(string name, ILogger logger) : IDisposable
{
    private const uint WM_RUN_POSTED = InputHooks.WM_APP + 1;

    private readonly ConcurrentQueue<Action> _posted = new();
    private readonly ManualResetEventSlim _ready = new();
    private Thread? _thread;
    private Action? _onTimer;
    private Action? _onExit;

    /// <summary>The thread's id once it runs (0 before).</summary>
    public uint ThreadId { get; private set; }

    /// <summary>Starts the thread, runs <paramref name="init"/> on it and waits (up to 5 s) until that is done.
    /// <paramref name="onTimer"/> is called once a second, <paramref name="onExit"/> when the loop ends.</summary>
    public void Start(Action init, Action? onTimer = null, Action? onExit = null)
    {
        _onTimer = onTimer;
        _onExit = onExit;
        _thread = new Thread(() => Run(init)) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    public void Stop()
    {
        if (_thread is null) return;
        InputHooks.PostThreadMessageW(ThreadId, InputHooks.WM_QUIT, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    /// <summary>Runs <paramref name="action"/> on the thread. False when the thread does not run.</summary>
    public bool Post(Action action)
    {
        if (ThreadId == 0) return false;
        _posted.Enqueue(action);
        return InputHooks.PostThreadMessageW(ThreadId, WM_RUN_POSTED, 0, 0);
    }

    public void Dispose() => _ready.Dispose();

    private void Run(Action init)
    {
        ThreadId = Kernel32.GetCurrentThreadId();
        InputHooks.PeekMessageW(out _, 0, 0, 0, InputHooks.PM_NOREMOVE); // create the queue before Post is used
        try
        {
            Guarded(init, "start");
            if (_onTimer is not null) InputHooks.SetTimer(0, 0, 1000, 0);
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
                if (_onTimer is { } timer) Guarded(timer, "timer");
                continue;
            }
            InputHooks.TranslateMessage(in msg);
            InputHooks.DispatchMessageW(in msg);
        }

        RunPosted();
        if (_onExit is { } exit) Guarded(exit, "exit");
    }

    private void RunPosted()
    {
        while (_posted.TryDequeue(out var action)) Guarded(action, "work item");
    }

    private void Guarded(Action action, string what)
    {
        try { action(); }
        catch (Exception ex) { logger.LogWarning(ex, "{Thread}: {What} failed", name, what); }
    }
}
