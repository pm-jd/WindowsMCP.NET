using System.Drawing;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

/// <summary>
/// Saves the reading before an element step of a <c>Perform</c> chain: the signature read after the previous step
/// still holds when the application's windows look exactly as they did when that reading began. The picture decides,
/// so that a late reaction to one step is not credited to the next. It decides only whether the old reading may be
/// used, never whether a step had an effect. One instance per chain.
/// </summary>
internal sealed class SignatureReuse : IDisposable
{
    /// <summary>What a reading returns that failed (<c>ElementTargets.GuardSignature</c>).</summary>
    internal const string Unreadable = "-";

    /// <summary>Two pictures and their comparison cost 30 to 200 ms; a quicker reading is simply repeated.</summary>
    internal const int WorthwhileMs = 250;

    private readonly Func<int, Bitmap?> _picture;
    private readonly Func<long> _clockMs;
    private Reading? _last;
    private bool _worthwhile;

    public SignatureReuse(ScreenCaptureService capture)
        : this(pid => WindowArea(pid) is { IsEmpty: false } area ? capture.TryCopyScreen(area) : null,
            () => Environment.TickCount64) { }

    /// <summary>Test seam: the picture of a process's windows (null = there is no screen) and the time.</summary>
    internal SignatureReuse(Func<int, Bitmap?> picture, Func<long> clockMs)
    {
        _picture = picture;
        _clockMs = clockMs;
    }

    /// <summary>The signature function for one step on the process <paramref name="pid"/>. As in
    /// <see cref="ActionExecutor"/>, its first call is the baseline before the action, every later one comes after it.
    /// The step takes the last reading with it: if it reads nothing after acting, nothing is left to reuse.</summary>
    public Func<string> ForStep(int pid, Func<string> read)
    {
        var last = _last;
        _last = null;
        var isBaseline = true;

        return () =>
        {
            if (isBaseline)
            {
                isBaseline = false;
                using (last)
                    return last is not null && last.Pid == pid && LooksLike(last) ? last.Signature : Timed(read);
            }

            Forget();
            var picture = _worthwhile ? TryPicture(pid) : null;
            string signature;
            try { signature = Timed(read); }
            catch { picture?.Dispose(); throw; }

            if (picture is not null && signature != Unreadable)
                _last = new Reading(pid, signature, picture);
            else
                picture?.Dispose();
            return signature;
        };
    }

    /// <summary>Something else acted (keys, scrolling, a click at coordinates): the next baseline is read.</summary>
    public void Forget()
    {
        _last?.Dispose();
        _last = null;
    }

    public void Dispose() => Forget();

    private bool LooksLike(Reading last)
    {
        using var now = TryPicture(last.Pid);
        return now is not null && ScreenSettler.SamePicture(last.Picture, now, ignoredPixels: 0);
    }

    private Bitmap? TryPicture(int pid)
    {
        try { return _picture(pid); }
        catch (Exception) { return null; } // only the reuse is lost
    }

    private string Timed(Func<string> read)
    {
        var start = _clockMs();
        var signature = read();
        _worthwhile = _clockMs() - start >= WorthwhileMs;
        return signature;
    }

    /// <summary>The part of the screen that shows the windows the signature is built from.</summary>
    private static Rectangle WindowArea(int pid)
    {
        var area = Rectangle.Empty;
        foreach (var hwnd in ObservationService.EnumerateVisibleTopLevelWindows((uint)pid))
        {
            if (User32.IsIconic(hwnd) || !User32.GetWindowRect(hwnd, out var r)) continue;
            var window = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            area = area.IsEmpty ? window : Rectangle.Union(area, window);
        }
        return Rectangle.Intersect(area, Monitors.VirtualScreen());
    }

    private sealed record Reading(int Pid, string Signature, Bitmap Picture) : IDisposable
    {
        public void Dispose() => Picture.Dispose();
    }
}
