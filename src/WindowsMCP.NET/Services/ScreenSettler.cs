using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

/// <summary>How waiting for a quiet screen ended.</summary>
public enum SettleOutcome
{
    /// <summary>Switched off, nothing was waited for.</summary>
    Off,
    /// <summary>Two pictures in a row were the same.</summary>
    Quiet,
    /// <summary>The limit was reached while the screen still changed.</summary>
    StillChanging,
    /// <summary>The screen cannot be copied (session without a display): only the minimum was waited.</summary>
    NotWatched,
}

/// <summary>
/// Waits after an action until the screen has come to rest, so that the picture taken next shows the result. Two
/// copies of the foreground window (with its menus and dialogs) <see cref="IntervalMs"/> apart decide; the first
/// decision falls after <see cref="MinMs"/>, because an application that has not reacted yet looks quiet too.
/// A reaction that starts later than that is missed — waiting for something specific is what WaitFor is for.
/// </summary>
public sealed class ScreenSettler
{
    public const int DefaultMaxMs = 1200;
    public const int LongestMaxMs = 5000;
    internal const int MinMs = 400;
    internal const int IntervalMs = 100;

    /// <summary>Up to this many differing pixels are no change: a blinking caret, also at 200 %.</summary>
    internal const int IgnoredPixels = 200;

    private readonly ScreenCaptureService _capture;
    private readonly Func<Rectangle> _watchArea;

    public ScreenSettler(ScreenCaptureService capture) : this(capture, CurrentWatchArea) { }

    /// <summary>Test seam: the area to watch is read from the desktop.</summary>
    internal ScreenSettler(ScreenCaptureService capture, Func<Rectangle> watchArea)
    {
        _capture = capture;
        _watchArea = watchArea;
    }

    /// <summary>The foreground windows now, clipped to the primary display; the whole display without one there.</summary>
    internal Rectangle Area => _watchArea();

    /// <summary>Returns when the screen is quiet, at the latest after about <paramref name="maxMs"/>
    /// (0–<see cref="LongestMaxMs"/>, 0 = do not wait).</summary>
    public Task<SettleOutcome> WaitUntilQuiet(int maxMs, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        return WaitUntilQuiet(Sample, (a, b) => a.Bounds == b.Bounds && SamePicture(a.Picture, b.Picture),
            Math.Clamp(maxMs, 0, LongestMaxMs), () => (int)clock.ElapsedMilliseconds, Task.Delay, ct);
    }

    /// <summary>The rule, without clock and screen. <paramref name="sample"/> returns null when there is no
    /// picture to compare; samples are disposed here.</summary>
    internal static async Task<SettleOutcome> WaitUntilQuiet<T>(Func<T?> sample, Func<T, T, bool> same, int maxMs,
        Func<int> elapsedMs, Func<int, CancellationToken, Task> delay, CancellationToken ct) where T : class
    {
        if (maxMs <= 0) return SettleOutcome.Off;

        // The first copy is taken one interval before the first decision: earlier ones could not change it.
        await delay(Math.Max(0, Math.Min(MinMs, maxMs) - IntervalMs), ct);

        T? previous = null, current = null;
        try
        {
            previous = sample();
            while (true)
            {
                await delay(Math.Clamp(maxMs - elapsedMs(), 0, IntervalMs), ct);
                if (previous is null) return SettleOutcome.NotWatched;

                current = sample();
                if (current is null) return SettleOutcome.NotWatched;
                if (same(previous, current)) return SettleOutcome.Quiet;
                if (elapsedMs() >= maxMs) return SettleOutcome.StillChanging;

                (previous as IDisposable)?.Dispose();
                (previous, current) = (current, null);
            }
        }
        finally
        {
            (previous as IDisposable)?.Dispose();
            (current as IDisposable)?.Dispose();
        }
    }

    private Frame? Sample()
    {
        var area = _watchArea();
        return _capture.TryCopyScreen(area) is { } picture ? new Frame(area, picture) : null;
    }

    private sealed record Frame(Rectangle Bounds, Bitmap Picture) : IDisposable
    {
        public void Dispose() => Picture.Dispose();
    }

    /// <summary>Same size and at most <paramref name="ignoredPixels"/> pixels different.</summary>
    internal static bool SamePicture(Bitmap a, Bitmap b, int ignoredPixels = IgnoredPixels)
    {
        if (a.Size != b.Size) return false;

        var all = new Rectangle(Point.Empty, a.Size);
        var dataA = a.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var dataB = b.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var different = 0;
                for (var y = 0; y < all.Height; y++)
                {
                    var rowA = Row(dataA, y);
                    var rowB = Row(dataB, y);
                    if (rowA.SequenceEqual(rowB)) continue;

                    for (var x = 0; x < rowA.Length; x++)
                        if (rowA[x] != rowB[x] && ++different > ignoredPixels)
                            return false;
                }
                return true;
            }
            finally { b.UnlockBits(dataB); }
        }
        finally { a.UnlockBits(dataA); }
    }

    private static unsafe ReadOnlySpan<int> Row(BitmapData data, int y) =>
        new((byte*)data.Scan0 + (nint)y * data.Stride, data.Width);

    /// <summary>What to watch: the part of <paramref name="windows"/> on the primary display, which is what the
    /// returned picture shows. Without one there, the whole display.</summary>
    internal static Rectangle WatchArea(IReadOnlyList<Rectangle> windows, Rectangle primary)
    {
        var visible = windows.Select(w => Rectangle.Intersect(w, primary)).Where(w => !w.IsEmpty).ToList();
        return visible.Count == 0 ? primary : visible.Aggregate(Rectangle.Union);
    }

    /// <summary>Menus, drop-downs and dialogs are windows of their own that reach beyond the foreground window;
    /// they normally belong to the same thread.</summary>
    private static Rectangle CurrentWatchArea()
    {
        var primary = DisplayLayout.ResolveCaptureArea(Monitors.Enumerate(), Monitors.VirtualScreen(), null, null);
        var windows = new List<Rectangle>();
        var foreground = User32.GetForegroundWindow();
        if (foreground != 0)
            User32.EnumThreadWindows(User32.GetWindowThreadProcessId(foreground, out _), (hwnd, _) =>
            {
                if (User32.IsWindowVisible(hwnd) && !User32.IsIconic(hwnd) && User32.GetWindowRect(hwnd, out var r))
                    windows.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                return true;
            }, 0);
        return WatchArea(windows, primary);
    }
}
