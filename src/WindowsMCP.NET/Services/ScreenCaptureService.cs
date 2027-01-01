using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

/// <summary>A PNG screenshot. <see cref="Note"/> is set when the session had no display and the image was composed
/// from its windows — the caller should pass that on, because such a picture can lack windows or show stale parts.
/// <see cref="Bounds"/> is the screen area the image shows: image pixel (0, 0) is screen <c>Bounds.Location</c>.</summary>
public sealed record ScreenCapture(byte[] Png, string? Note, Rectangle Bounds);

public sealed class ScreenCaptureService
{
    /// <summary>ERROR_INVALID_HANDLE: what the GDI screen copy fails with when the session has no display.</summary>
    internal const int ErrorInvalidHandle = 6;

    /// <summary>Click targets were hit as reliably as on a PNG (144 of 144, PNG 96 of 96), at a sixth to an eighth of the size.</summary>
    private const long JpegQuality = 80;

    private readonly Func<Rectangle, Bitmap> _grabScreen;
    private readonly Func<Rectangle, CompositeCapture> _composeWindows;
    private readonly CaptureSuspension _suspension;

    public ScreenCaptureService() : this(new CaptureSuspension()) { }

    /// <summary><paramref name="suspension"/> hides the control overlay while the screen is copied.</summary>
    public ScreenCaptureService(CaptureSuspension suspension) : this(GrabScreen, WindowCompositor.Capture, suspension) { }

    /// <summary>Test seam: the GDI screen copy and the window compositor are the two native dependencies.</summary>
    internal ScreenCaptureService(Func<Rectangle, Bitmap> grabScreen, Func<Rectangle, CompositeCapture> composeWindows,
        CaptureSuspension? suspension = null)
    {
        _grabScreen = grabScreen;
        _composeWindows = composeWindows;
        _suspension = suspension ?? new CaptureSuspension();
    }

    /// <summary>A screen area as JPEG, never scaled: the model clicks in pixels. <paramref name="labels"/> are in
    /// screen coordinates, those outside the area are dropped. <paramref name="note"/> is set when the image was
    /// composed from the windows, see <see cref="CaptureBitmap"/>.</summary>
    public byte[] CaptureJpeg(Rectangle area, out string? note, Func<IReadOnlyList<(int X, int Y, string Label)>>? labels = null)
    {
        using var captured = CaptureBitmap(area, out note);
        if (labels is not null)
            DrawLabels(captured, DisplayLayout.ToImage(labels(), area));
        return EncodeJpeg(captured, JpegQuality);
    }

    private static byte[] EncodeJpeg(Bitmap bitmap, long quality)
    {
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);

        using var ms = new MemoryStream();
        bitmap.Save(ms, codec, parameters);
        return ms.ToArray();
    }

    /// <summary>Captures a screen region, one monitor or the primary as PNG (see
    /// <see cref="DisplayLayout.ResolveCaptureArea"/>: a region that does not fit, or a display that does not exist,
    /// is an <see cref="ArgumentException"/>). In a session without a display the image is composed from the windows
    /// and <see cref="ScreenCapture.Note"/> says so.</summary>
    public ScreenCapture CaptureScreenWithNote(int? displayIndex = null, int[]? region = null)
    {
        var bounds = DisplayLayout.ResolveCaptureArea(Monitors.Enumerate(), Monitors.VirtualScreen(), displayIndex, region);
        using var bitmap = CaptureBitmap(bounds, out var note);
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        return new ScreenCapture(ms.ToArray(), note, bounds);
    }

    /// <summary>Copies <paramref name="bounds"/> from the screen. Only the "no display" failure of the GDI copy
    /// (<see cref="Win32Exception"/> with ERROR_INVALID_HANDLE, "The handle is invalid": RDP disconnected or its
    /// client minimized) switches to composing the windows; anything else — other Win32 errors included — still
    /// fails, so real errors are not papered over with a partial picture.
    /// <paramref name="note"/> is null for a normal screen copy. The caller owns the returned bitmap.
    /// Every capture of the server's goes through here: the control overlay is hidden until the copy is done
    /// (<see cref="CaptureSuspension"/>), so it is never in the server's own pictures.</summary>
    internal Bitmap CaptureBitmap(Rectangle bounds, out string? note)
    {
        using var overlayHidden = _suspension.Suspend();
        try
        {
            var screen = _grabScreen(bounds);
            note = null;
            return screen;
        }
        catch (Win32Exception noDisplay) when (noDisplay.NativeErrorCode == ErrorInvalidHandle)
        {
            var composite = _composeWindows(bounds);
            if (composite.WindowCount == 0)
            {
                composite.Dispose();
                throw new InvalidOperationException(
                    "The session has no display (RDP disconnected or its window minimized) and no window could be " +
                    $"rendered instead: {noDisplay.Message}", noDisplay);
            }

            note = CompositedNote(composite.WindowCount, bounds.Size, composite.UnansweredCount);
            return composite.Image;
        }
    }

    /// <summary>A plain screen copy for comparing pictures, or null when the screen cannot be copied. Never composes
    /// the windows: that takes longer than what the comparison is meant to save. The caller owns the bitmap.</summary>
    internal Bitmap? TryCopyScreen(Rectangle bounds)
    {
        using var overlayHidden = _suspension.Suspend();
        try { return _grabScreen(bounds); }
        catch (Win32Exception) { return null; }
    }

    /// <summary>Keeps the control overlay hidden across several captures, so it does not flicker between them.</summary>
    internal CaptureSuspension.Scope HideOverlay() => _suspension.Suspend();

    internal static string CompositedNote(int windowCount, Size size, int unansweredCount = 0) =>
        "Composited screenshot: this session has no display (RDP disconnected or the RDP window minimized), so " +
        $"the image was assembled from {windowCount} windows rendered one by one. Minimized windows are missing, and " +
        "parts that do not repaint without a display (e.g. the taskbar clock) can show an older state; the window " +
        $"positions are those of the session's current screen, of which this image covers {size.Width}x{size.Height}." +
        (unansweredCount == 0
            ? ""
            : $" {unansweredCount} more window(s) did not answer within " +
              $"{WindowCompositor.RenderLimit.TotalSeconds:0} s (busy application) and are missing too.");

    private static Bitmap GrabScreen(Rectangle bounds)
    {
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>Draws the labels on a PNG. Without labels the same bytes come back: decoding and encoding a full
    /// screen again takes about 70 ms.</summary>
    public byte[] AnnotateScreenshot(byte[] pngBytes, IReadOnlyList<(int X, int Y, string Label)> annotations)
    {
        if (annotations.Count == 0) return pngBytes;

        using var ms = new MemoryStream(pngBytes);
        using var bitmap = new Bitmap(ms);
        DrawLabels(bitmap, annotations);

        using var outMs = new MemoryStream();
        bitmap.Save(outMs, ImageFormat.Png);
        return outMs.ToArray();
    }

    private static void DrawLabels(Bitmap bitmap, IReadOnlyList<(int X, int Y, string Label)> annotations)
    {
        if (annotations.Count == 0) return;

        using var graphics = Graphics.FromImage(bitmap);

        using var font = new Font("Arial", 10, FontStyle.Bold);
        using var bgBrush = new SolidBrush(Color.FromArgb(200, Color.Red));
        using var textBrush = new SolidBrush(Color.White);

        foreach (var (x, y, label) in annotations)
        {
            var textSize = graphics.MeasureString(label, font);
            var rect = new RectangleF(x - 2, y - textSize.Height - 2, textSize.Width + 4, textSize.Height + 2);
            graphics.FillRectangle(bgBrush, rect);
            graphics.DrawString(label, font, textBrush, x, y - textSize.Height - 1);
        }
    }
}
