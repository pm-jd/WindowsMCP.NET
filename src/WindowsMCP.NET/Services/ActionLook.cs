using System.Drawing;
using ModelContextProtocol.Protocol;
using WindowsMcpNet.Native;
using WindowsMcpNet.Tools;

namespace WindowsMcpNet.Services;

/// <summary>
/// What an acting tool returns besides its text (<see cref="Look"/>): waits until the screen is quiet
/// (<see cref="ScreenSettler"/>), then adds the screenshot, the state as Observe gives it (its element ids can be used
/// for the next action), or both. A failed look never turns an executed action into an error.
/// </summary>
public sealed class ActionLook
{
    private const int MaxElements = 300;

    private readonly ScreenCaptureService _capture;
    private readonly ScreenSettler _settler;
    private readonly Func<List<(int X, int Y, string Label)>> _labels;
    private readonly Func<CancellationToken, string> _readState;

    public ActionLook(ScreenCaptureService capture, ScreenSettler settler, UiTreeService uiTree,
        ObservationService observation, ObservationStore store)
        : this(capture, settler, uiTree.GetAnnotationPoints, ct =>
        {
            var state = observation.Observe(ObserveScope.Foreground, process: null, MaxElements, ct);
            store.Remember(state);
            return ObservationFormatter.ToMarkdown(state);
        }) { }

    /// <summary>Test seam: the labels and the state come from UI Automation.</summary>
    internal ActionLook(ScreenCaptureService capture, ScreenSettler settler,
        Func<List<(int X, int Y, string Label)>> labels, Func<CancellationToken, string> readState)
    {
        _capture = capture;
        _settler = settler;
        _labels = labels;
        _readState = readState;
    }

    /// <summary>Runs one action and looks at the result. Nothing is looked at when the action was refused because the
    /// person has the desktop: nothing was done, and the screen would not come to rest.</summary>
    public async Task<CallToolResult> Around(Look look, Func<string> action, CancellationToken ct)
    {
        using var before = Before(look);
        var text = action();
        List<ContentBlock> content = [Text(text)];
        if (!text.StartsWith($"[ERROR] {nameof(ControlException)}", StringComparison.Ordinal))
            await AddTo(content, look, before, ScreenSettler.DefaultMaxMs, ct);
        return new CallToolResult { Content = content };
    }

    /// <summary>The screen before the action, for <see cref="AddTo"/> to tell whether it changed; null when no picture
    /// is wanted or the screen cannot be copied.</summary>
    public Bitmap? Before(Look look)
    {
        if (look is not (Look.Image or Look.Both)) return null;
        try { return CopyPrimary(); }
        catch (Exception) { return null; } // only the comparison is lost
    }

    /// <summary>Adds what was asked for: the picture in front of <paramref name="content"/>, everything else behind
    /// it.</summary>
    public async Task AddTo(List<ContentBlock> content, Look look, Bitmap? before, int settleMaxMs, CancellationToken ct)
    {
        if (look == Look.None) return;

        if (look is Look.Image or Look.Both)
            await AddPicture(content, before, settleMaxMs, ct);
        else
            await Settle(content, settleMaxMs, ct);

        if (look is Look.State or Look.Both)
            AddState(content, ct);
    }

    private async Task AddPicture(List<ContentBlock> content, Bitmap? before, int settleMaxMs, CancellationToken ct)
    {
        try
        {
            var primary = Primary();
            Rectangle area;
            byte[] jpeg;
            string? composedNote;
            using (_capture.HideOverlay()) // once for all copies
            {
                await Settle(content, settleMaxMs, ct);
                if (before is not null)
                {
                    using var after = CopyPrimary();
                    if (after is not null && ScreenSettler.SamePicture(before, after, ignoredPixels: 0))
                    {
                        content.Add(Text("screen unchanged: the primary display looks exactly as before the action, so no picture is attached. " +
                                         "The action may have had no visible effect, or the application reacts later (WaitFor)."));
                        return;
                    }
                }
                area = DisplayLayout.PictureArea(_settler.Area, primary);
                jpeg = _capture.CaptureJpeg(area, out composedNote, _labels);
            }

            content.Insert(0, ImageContentBlock.FromBytes(jpeg, "image/jpeg"));
            if (DisplayLayout.PictureNote(area, primary) is { } note)
                content.Add(Text(note));
            if (composedNote is not null)
                content.Add(Text(composedNote));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            content.Add(Text($"screenshot not available: {ex.GetType().Name}: {ex.Message}"));
        }
    }

    private async Task Settle(List<ContentBlock> content, int maxMs, CancellationToken ct)
    {
        if (await _settler.WaitUntilQuiet(maxMs, ct) == SettleOutcome.StillChanging)
            content.Add(Text($"screen still changing after {Math.Min(maxMs, ScreenSettler.LongestMaxMs)} ms (animation, video or loading) — " +
                             "the screenshot or state may show an intermediate step; use WaitFor to wait for the expected result."));
    }

    private void AddState(List<ContentBlock> content, CancellationToken ct)
    {
        try
        {
            content.Add(Text(_readState(ct)));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            content.Add(Text($"state not available: {ex.GetType().Name}: {ex.Message}"));
        }
    }

    /// <summary>For one chain of element steps, on the same screen this looks at.</summary>
    internal SignatureReuse ReuseSignatures() => new(_capture);

    private Bitmap? CopyPrimary() => _capture.TryCopyScreen(Primary());

    private static Rectangle Primary() =>
        DisplayLayout.ResolveCaptureArea(Monitors.Enumerate(), Monitors.VirtualScreen(), null, null);

    private static TextContentBlock Text(string text) => new() { Text = text };
}
