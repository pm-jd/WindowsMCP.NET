using WindowsMcpNet.Native;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

public class ClipboardToolsTests
{
    [Fact]
    public void TryWithRetry_SucceedsOnThirdAttempt_SleepsTwice()
    {
        var calls = 0;
        var sleeps = new List<TimeSpan>();

        var ok = ClipboardTools.TryWithRetry(() => ++calls == 3, attempts: 10, TimeSpan.FromMilliseconds(50), sleeps.Add);

        Assert.True(ok);
        Assert.Equal(3, calls);
        Assert.Equal([TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50)], sleeps);
    }

    [Fact]
    public void TryWithRetry_NeverSucceeds_GivesUpAfterAllAttemptsWithoutTrailingSleep()
    {
        var calls = 0;
        var sleeps = 0;

        var ok = ClipboardTools.TryWithRetry(() => { calls++; return false; }, attempts: 10, TimeSpan.Zero, _ => sleeps++);

        Assert.False(ok);
        Assert.Equal(10, calls);
        Assert.Equal(9, sleeps);
    }

    [Fact]
    public void Clipboard_Get_WaitsForAnotherHolderToRelease()
    {
        using var opened = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            if (!User32.OpenClipboard(nint.Zero))
            {
                opened.Set();
                return;
            }
            opened.Set();
            Thread.Sleep(150);
            User32.CloseClipboard();
        });
        holder.Start();
        opened.Wait(TestContext.Current.CancellationToken);

        var result = ClipboardTools.Clipboard(ClipboardMode.Get);
        holder.Join();

        Assert.DoesNotContain("[ERROR]", result);
    }
}
