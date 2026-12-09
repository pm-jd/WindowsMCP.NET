using System.Collections.Concurrent;
using System.ComponentModel;
using System.Drawing;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

/// <summary>The overlay is hidden for the server's own captures and comes back only while the AI has the
/// desktop. No real windows: the overlay thread is a queue run by hand (or inline), the windows a fake.</summary>
public class CaptureSuspensionTests
{
    private sealed class FakeSurface : IOverlaySurface
    {
        public bool Exists { get; private set; }
        public bool Visible { get; private set; }
        public bool Excludable { get; init; } = true;
        public int Created { get; private set; }

        public bool Create()
        {
            Exists = true;
            Created++;
            return Excludable;
        }

        public void SetVisible(bool visible) => Visible = visible;

        public void Destroy()
        {
            Exists = false;
            Visible = false;
        }
    }

    /// <summary>The overlay thread, with an overlay attached the way <c>ControlOverlay</c> does it.</summary>
    private sealed class Rig
    {
        public ControlOwner Owner = ControlOwner.Ai;
        public readonly CaptureSuspension Suspension;
        public readonly FakeSurface Surface = new();
        public readonly OverlayController Controller;
        public readonly ConcurrentQueue<Action> Queue = new();
        public bool Inline = true;

        public Rig(TimeSpan? timeout = null)
        {
            Suspension = new CaptureSuspension(timeout ?? TimeSpan.FromSeconds(5));
            Controller = new OverlayController(() => Owner, Suspension, Surface, NullLogger.Instance);
            Suspension.Attach(Post, () => Controller.Sync());
        }

        private bool Post(Action a)
        {
            if (Inline) a(); else Queue.Enqueue(a);
            return true;
        }

        /// <summary>The guard's OwnerChanged, posted to the overlay thread.</summary>
        public void OwnerChanges(ControlOwner owner)
        {
            Owner = owner;
            Post(() => Controller.Sync());
        }

        public void RunQueue()
        {
            while (Queue.TryDequeue(out var a)) a();
        }
    }

    [Fact]
    public void Capture_HidesTheOverlay_AndShowsItAgainAfterwards()
    {
        var rig = new Rig();
        rig.Controller.Sync();
        Assert.True(rig.Surface.Visible);

        using (var scope = rig.Suspension.Suspend())
        {
            Assert.True(scope.Confirmed);
            Assert.False(rig.Surface.Visible);
        }

        Assert.False(rig.Suspension.IsSuspended);
        Assert.True(rig.Surface.Visible);
    }

    [Fact]
    public void OwnerChangeDuringACapture_IsNotOverwrittenWhenTheCaptureEnds()
    {
        var rig = new Rig();
        rig.Controller.Sync();

        var scope = rig.Suspension.Suspend();
        rig.OwnerChanges(ControlOwner.User); // the person moved the mouse while the screen was copied
        scope.Dispose();

        Assert.False(rig.Surface.Visible);
        Assert.False(rig.Controller.Shown);
    }

    [Fact]
    public void ReleaseDuringACapture_IsNotOverwrittenWhenTheCaptureEnds()
    {
        var rig = new Rig();
        rig.Controller.Sync();

        var scope = rig.Suspension.Suspend();
        rig.OwnerChanges(ControlOwner.Free);
        scope.Dispose();

        Assert.False(rig.Surface.Visible);
    }

    [Fact]
    public void AiTakingOverDuringACapture_ShowsTheOverlayOnlyAfterIt()
    {
        var rig = new Rig { Owner = ControlOwner.Free };
        rig.Controller.Sync();

        var scope = rig.Suspension.Suspend();
        rig.OwnerChanges(ControlOwner.Ai);
        Assert.False(rig.Surface.Visible); // would be in the picture
        scope.Dispose();

        Assert.True(rig.Surface.Visible);
    }

    [Fact]
    public void NestedOrParallelCaptures_KeepTheOverlayHiddenUntilTheLastEnds()
    {
        var rig = new Rig();
        rig.Controller.Sync();

        var first = rig.Suspension.Suspend();
        var second = rig.Suspension.Suspend();
        first.Dispose();
        Assert.True(rig.Suspension.IsSuspended);
        Assert.False(rig.Surface.Visible);

        first.Dispose(); // twice: counted once
        Assert.True(rig.Suspension.IsSuspended);

        second.Dispose();
        Assert.False(rig.Suspension.IsSuspended);
        Assert.True(rig.Surface.Visible);
    }

    [Fact]
    public async Task Capture_WaitsForTheOverlayThread_UntilItHasHiddenTheWindows()
    {
        var ct = TestContext.Current.CancellationToken;
        var rig = new Rig { Inline = false };
        rig.Controller.Sync();

        var capture = Task.Run(() => rig.Suspension.Suspend(), ct);
        await Task.Delay(100, ct);
        Assert.False(capture.IsCompleted); // not before the overlay thread ran
        Assert.True(rig.Surface.Visible);

        // The overlay thread picks up the posted sync.
        while (!capture.IsCompleted)
        {
            rig.RunQueue();
            await Task.Delay(5, ct);
        }

        using var scope = await capture;
        Assert.True(scope.Confirmed);
        Assert.False(rig.Surface.Visible);
        scope.Dispose();
        rig.RunQueue();
        Assert.True(rig.Surface.Visible);
    }

    [Fact]
    public void Capture_GoesAheadAfterTheTimeout_WhenTheOverlayThreadDoesNotAnswer()
    {
        var rig = new Rig(TimeSpan.FromMilliseconds(50)) { Inline = false };

        using var scope = rig.Suspension.Suspend();

        Assert.False(scope.Confirmed);
        Assert.True(rig.Suspension.IsSuspended);
    }

    [Fact]
    public void WithoutAnOverlay_ACaptureOnlyCounts()
    {
        var suspension = new CaptureSuspension();
        using (var scope = suspension.Suspend())
        {
            Assert.False(scope.Confirmed);
            Assert.True(suspension.IsSuspended);
        }
        Assert.False(suspension.IsSuspended);
    }

    [Fact]
    public void AfterDetach_CapturesDoNotWaitForTheOverlayThread()
    {
        var rig = new Rig { Inline = false };
        rig.Suspension.Detach();

        using var scope = rig.Suspension.Suspend();

        Assert.False(scope.Confirmed);
        Assert.Empty(rig.Queue);
    }

    [Fact]
    public void Sync_ReportsWhenItHidTheWindows_SoTheCompositorIsFlushedOnlyThen()
    {
        var rig = new Rig();
        Assert.False(rig.Controller.Sync()); // shows: nothing hidden
        Assert.True(rig.Surface.Visible);

        rig.Owner = ControlOwner.User;
        Assert.True(rig.Controller.Sync());
        Assert.False(rig.Controller.Sync());
    }

    [Fact]
    public void ExclusionThatCannotBeSet_SwitchesTheOverlayOff()
    {
        var suspension = new CaptureSuspension();
        var surface = new FakeSurface { Excludable = false };
        var controller = new OverlayController(() => ControlOwner.Ai, suspension, surface, NullLogger.Instance);

        controller.Sync();
        controller.Sync();

        Assert.True(controller.Unavailable);
        Assert.False(surface.Visible);
        Assert.False(surface.Exists);
        Assert.Equal(1, surface.Created);
    }

    [Fact]
    public void Rebuild_DuringACapture_KeepsTheNewWindowsHidden()
    {
        var rig = new Rig();
        rig.Controller.Sync();

        using (rig.Suspension.Suspend())
        {
            rig.Controller.Rebuild();
            Assert.False(rig.Surface.Visible);
        }

        Assert.True(rig.Surface.Visible);
    }

    [Fact]
    public void ScreenCapture_HidesTheOverlayWhileTheScreenIsCopied()
    {
        var rig = new Rig();
        rig.Controller.Sync();
        bool? visibleDuringCopy = null;
        var service = new ScreenCaptureService(
            bounds =>
            {
                visibleDuringCopy = rig.Surface.Visible;
                return new Bitmap(bounds.Width, bounds.Height);
            },
            _ => throw new Win32Exception(),
            rig.Suspension);

        using var bitmap = service.CaptureBitmap(new Rectangle(0, 0, 4, 3), out _);

        Assert.False(visibleDuringCopy);
        Assert.True(rig.Surface.Visible);
    }

    [Fact]
    public void ScreenCapture_ThatFails_StillShowsTheOverlayAgain()
    {
        var rig = new Rig();
        rig.Controller.Sync();
        var service = new ScreenCaptureService(_ => throw new ArgumentException("boom"), _ => throw new Win32Exception(), rig.Suspension);

        Assert.Throws<ArgumentException>(() => service.CaptureBitmap(new Rectangle(0, 0, 4, 3), out _));

        Assert.False(rig.Suspension.IsSuspended);
        Assert.True(rig.Surface.Visible);
    }
}
