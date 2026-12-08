using System.ComponentModel;
using System.Runtime.InteropServices;
using ModelContextProtocol.Server;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Tools;

[McpServerToolType]
public static class ClipboardTools
{
    [McpServerTool(Name = "Clipboard", Destructive = true, OpenWorld = true, ReadOnly = false)]
    [Description("Get or set the Windows clipboard text content.")]
    public static string Clipboard(
        [Description("Operation")] ClipboardMode mode,
        [Description("Text to place on clipboard (required for mode=set)")] string? text = null)
    {
        try
        {
            return mode switch
            {
                ClipboardMode.Get => ClipboardGet(),
                ClipboardMode.Set => ClipboardSet(text),
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
            };
        }
        catch (Exception ex)
        {
            return $"[ERROR] {ex.GetType().Name}: {ex.Message}";
        }
    }

    internal const int OpenAttempts = 10;
    internal static readonly TimeSpan OpenRetryDelay = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Runs <paramref name="attempt"/> up to <paramref name="attempts"/> times, sleeping <paramref name="delay"/>
    /// between tries; true as soon as one succeeds.
    /// </summary>
    internal static bool TryWithRetry(Func<bool> attempt, int attempts, TimeSpan delay, Action<TimeSpan> sleep)
    {
        for (var i = 1; ; i++)
        {
            if (attempt())
                return true;
            if (i >= attempts)
                return false;
            sleep(delay);
        }
    }

    /// <summary>
    /// <c>OpenClipboard</c> fails while another process has the clipboard open — usually for a few milliseconds
    /// (clipboard managers, RDP clipboard sync). Tries <see cref="OpenAttempts"/> times
    /// <see cref="OpenRetryDelay"/> apart, then gives up naming the holder where it can be found.
    /// </summary>
    private static void OpenClipboardWithRetry()
    {
        var lastError = 0;
        if (TryWithRetry(() =>
            {
                if (User32.OpenClipboard(nint.Zero))
                    return true;
                lastError = Marshal.GetLastPInvokeError();
                return false;
            }, OpenAttempts, OpenRetryDelay, Thread.Sleep))
            return;

        var waited = (int)(OpenRetryDelay.TotalMilliseconds * (OpenAttempts - 1));
        throw new InvalidOperationException(
            $"The clipboard is in use by another process{DescribeClipboardHolder()}: OpenClipboard failed {OpenAttempts} times " +
            $"within {waited} ms (Win32 error {lastError}). Try again.");
    }

    private static string DescribeClipboardHolder()
    {
        try
        {
            var hwnd = User32.GetOpenClipboardWindow();
            if (hwnd == nint.Zero)
                return "";
            User32.GetWindowThreadProcessId(hwnd, out var pid);
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return $" ({process.ProcessName}, PID {pid})";
        }
        catch (Exception)
        {
            return ""; // the holder is only a hint; it may have exited meanwhile
        }
    }

    private static string ClipboardGet()
    {
        OpenClipboardWithRetry();

        try
        {
            var hMem = User32.GetClipboardData(User32.CF_UNICODETEXT);
            if (hMem == nint.Zero)
                return "(clipboard is empty or not text)";

            var ptr = Kernel32.GlobalLock(hMem);
            if (ptr == nint.Zero)
                throw new InvalidOperationException("GlobalLock failed.");

            try
            {
                return Marshal.PtrToStringUni(ptr) ?? "";
            }
            finally
            {
                Kernel32.GlobalUnlock(hMem);
            }
        }
        finally
        {
            User32.CloseClipboard();
        }
    }

    private static string ClipboardSet(string? text)
    {
        if (text is null)
            throw new ArgumentException("'text' is required for mode=set.");

        OpenClipboardWithRetry();

        try
        {
            User32.EmptyClipboard();

            // Allocate global memory: (length + 1) wide chars (null terminator)
            int byteCount = (text.Length + 1) * 2;
            var hMem = Kernel32.GlobalAlloc(Kernel32.GMEM_MOVEABLE, (nuint)byteCount);
            if (hMem == nint.Zero)
                throw new InvalidOperationException("GlobalAlloc failed.");

            var ptr = Kernel32.GlobalLock(hMem);
            if (ptr == nint.Zero)
            {
                Kernel32.GlobalFree(hMem);
                throw new InvalidOperationException("GlobalLock failed.");
            }

            try
            {
                Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                // Write null terminator
                Marshal.WriteInt16(ptr, text.Length * 2, 0);
            }
            finally
            {
                Kernel32.GlobalUnlock(hMem);
            }

            var result = User32.SetClipboardData(User32.CF_UNICODETEXT, hMem);
            if (result == nint.Zero)
            {
                Kernel32.GlobalFree(hMem);
                throw new InvalidOperationException("SetClipboardData failed.");
            }

            return $"Clipboard set ({text.Length} character(s))";
        }
        finally
        {
            User32.CloseClipboard();
        }
    }
}
