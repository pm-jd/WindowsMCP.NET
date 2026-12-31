using System.ComponentModel;
using System.Drawing;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

/// <summary>
/// A session without a display (RDP disconnected, or the RDP client minimized) makes the GDI screen copy throw
/// <see cref="Win32Exception"/> ("The handle is invalid"). The windows still render, so
/// <see cref="ScreenCaptureService"/> falls back to compositing them — and says so — instead of failing.
/// </summary>
public class ScreenCaptureFallbackTests
{
    private const int ErrorInvalidHandle = ScreenCaptureService.ErrorInvalidHandle;
    private const int ErrorAccessDenied = 5;

    [Fact]
    public void AnnotateScreenshot_WithoutLabels_ReturnsThePictureUntouched()
    {
        // Decoding and encoding it again cost about 70 ms per picture; these bytes are not even a PNG.
        byte[] png = [1, 2, 3];

        Assert.Same(png, new ScreenCaptureService().AnnotateScreenshot(png, []));
    }

    [Fact]
    public void CaptureBitmap_UsesTheScreenWhenTheSessionHasADisplay()
    {
        var composed = false;
        var service = new ScreenCaptureService(
            r => new Bitmap(r.Width, r.Height),
            r => { composed = true; return new CompositeCapture(new Bitmap(r.Width, r.Height), 1); });

        using var bitmap = service.CaptureBitmap(new Rectangle(0, 0, 4, 3), out var note);

        Assert.Equal(new Size(4, 3), bitmap.Size);
        Assert.Null(note);
        Assert.False(composed);
    }

    [Fact]
    public void CaptureBitmap_ComposesTheWindowsWhenTheSessionHasNoDisplay()
    {
        var service = new ScreenCaptureService(
            _ => throw new Win32Exception(ErrorInvalidHandle),
            r => new CompositeCapture(new Bitmap(r.Width, r.Height), 3));

        using var bitmap = service.CaptureBitmap(new Rectangle(0, 0, 2560, 1600), out var note);

        Assert.Equal(new Size(2560, 1600), bitmap.Size);
        Assert.NotNull(note);
        Assert.Contains("3 windows", note);
        Assert.Contains("2560x1600", note);
        // The note rides along a successful result; the [ERROR] prefix would make ErrorFlagFilter flag it.
        Assert.DoesNotContain("[ERROR]", note);
    }

    [Fact]
    public void CaptureBitmap_WindowsThatDidNotAnswerInTime_AreNamedInTheNote()
    {
        var service = new ScreenCaptureService(
            _ => throw new Win32Exception(ErrorInvalidHandle),
            r => new CompositeCapture(new Bitmap(r.Width, r.Height), 3, unansweredCount: 2));

        using var bitmap = service.CaptureBitmap(new Rectangle(0, 0, 8, 8), out var note);

        Assert.Contains("3 windows", note);
        Assert.Contains("2 more window(s) did not answer within 1 s", note);
    }

    [Fact]
    public void CompositedNote_WhenEveryWindowAnswered_SaysNothingAboutBusyWindows() =>
        Assert.DoesNotContain("did not answer", ScreenCaptureService.CompositedNote(3, new Size(8, 8)));

    [Fact]
    public void CaptureBitmap_WithoutAnyRenderableWindow_ReportsTheMissingDisplay()
    {
        var service = new ScreenCaptureService(
            _ => throw new Win32Exception(ErrorInvalidHandle),
            r => new CompositeCapture(new Bitmap(r.Width, r.Height), 0));

        var ex = Assert.Throws<InvalidOperationException>(() => service.CaptureBitmap(new Rectangle(0, 0, 8, 8), out _));

        Assert.Contains("no display", ex.Message);
    }

    [Fact]
    public void CaptureBitmap_OtherWin32FailuresAreNotHiddenByTheFallback()
    {
        // Only "The handle is invalid" means "no display"; a composite labelled "RDP disconnected" would be wrong here.
        var composed = false;
        var service = new ScreenCaptureService(
            _ => throw new Win32Exception(ErrorAccessDenied),
            r => { composed = true; return new CompositeCapture(new Bitmap(r.Width, r.Height), 1); });

        var ex = Assert.Throws<Win32Exception>(() => service.CaptureBitmap(new Rectangle(0, 0, 8, 8), out _));

        Assert.Equal(ErrorAccessDenied, ex.NativeErrorCode);
        Assert.False(composed);
    }

    [Fact]
    public void CaptureBitmap_OtherFailuresAreNotHiddenByTheFallback()
    {
        var composed = false;
        var service = new ScreenCaptureService(
            _ => throw new ArgumentException("bad region"),
            r => { composed = true; return new CompositeCapture(new Bitmap(r.Width, r.Height), 1); });

        Assert.Throws<ArgumentException>(() => service.CaptureBitmap(new Rectangle(0, 0, 8, 8), out _));
        Assert.False(composed);
    }
}
