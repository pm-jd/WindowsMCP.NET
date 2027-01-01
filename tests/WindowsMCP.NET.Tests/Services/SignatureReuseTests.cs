using System.Drawing;
using System.Text.Json;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

/// <summary>The rule of <see cref="SignatureReuse"/> against a fake application: no screen, no UI Automation.</summary>
public sealed class SignatureReuseTests : IDisposable
{
    private const int Pid = 7;
    private const int OtherPid = 8;

    private readonly SignatureReuse _reuse;
    private readonly List<string> _log = [];
    private string _state = "A";
    private Color _screen = Color.White;
    private bool _hasScreen = true;
    private long _clock;
    private int _readMs = 500;

    public SignatureReuseTests() => _reuse = new SignatureReuse(Picture, () => _clock);

    public void Dispose() => _reuse.Dispose();

    private Bitmap? Picture(int pid)
    {
        _log.Add("picture");
        if (!_hasScreen) return null;
        var picture = new Bitmap(4, 4);
        picture.SetPixel(1, 1, _screen);
        return picture;
    }

    private string Read()
    {
        _log.Add("read");
        _clock += _readMs;
        return _state;
    }

    private int Reads => _log.Count(l => l == "read");

    /// <summary>One verified click: baseline, action, reading after it — the order <see cref="ActionExecutor"/> uses.</summary>
    private bool Click(string newState, int pid = Pid)
    {
        var signature = _reuse.ForStep(pid, Read);
        var before = signature();
        _state = newState;
        _screen = Color.FromArgb(_screen.ToArgb() ^ 0x10);
        return signature() != before;
    }

    [Fact]
    public void FiveClicks_NeedSixReadings()
    {
        foreach (var state in new[] { "B", "C", "D", "E", "F" })
            Assert.True(Click(state));

        Assert.Equal(6, Reads);
    }

    [Fact]
    public void AClickWithoutEffect_IsStillUnchanged()
    {
        Assert.True(Click("B"));
        Assert.False(Click("B"));
        Assert.Equal(3, Reads);
    }

    [Fact]
    public void ALateReaction_IsNotCreditedToTheNextStep()
    {
        Click("B");
        _state = "late";
        _screen = Color.Red;

        Assert.False(Click("late"));
        Assert.Equal(4, Reads);
    }

    [Fact]
    public void AReactionDuringTheReading_IsNotCreditedToTheNextStep()
    {
        var signature = _reuse.ForStep(Pid, () =>
        {
            var read = Read();
            if (Reads == 2) (_state, _screen) = ("late", Color.Red);
            return read;
        });
        signature();
        signature();

        Assert.False(Click("late"));
    }

    [Fact]
    public void ThePictureIsTakenBeforeTheReading()
    {
        var signature = _reuse.ForStep(Pid, Read);
        signature();
        signature();

        Assert.Equal(["read", "picture", "read"], _log);
    }

    [Fact]
    public void AnotherProcess_GetsItsOwnBaseline()
    {
        Click("B");
        Click("C", OtherPid);

        Assert.Equal(4, Reads);
    }

    [Fact]
    public void AfterForget_TheBaselineIsReadAgain()
    {
        Click("B");
        _reuse.Forget();
        Click("C");

        Assert.Equal(4, Reads);
    }

    [Fact]
    public void AStepWithoutAReadingAfterIt_LeavesNoBaseline()
    {
        Click("B");
        _reuse.ForStep(Pid, Read); // Type judged by the field's value: acts, but reads no signature
        _state = "typed";

        Assert.False(Click("typed"));
        Assert.Equal(4, Reads);
    }

    [Fact]
    public void ABaselineWithoutAReadingAfterIt_IsNotReused()
    {
        _reuse.ForStep(Pid, Read)(); // Type with Enter: baseline read, then judged by the field's value
        _state = "typed";

        Assert.False(Click("typed"));
    }

    [Fact]
    public void WithoutAScreen_EveryBaselineIsRead()
    {
        _hasScreen = false;
        Click("B");
        Click("C");

        Assert.Equal(4, Reads);
    }

    [Fact]
    public void AFailedReading_IsNoBaseline()
    {
        Click(SignatureReuse.Unreadable);
        Click("C");

        Assert.Equal(4, Reads);
    }

    [Fact]
    public void QuickReadings_AreNotWorthAPicture()
    {
        _readMs = SignatureReuse.WorthwhileMs - 1;
        Click("B");
        Click("C");

        Assert.DoesNotContain("picture", _log);
        Assert.Equal(4, Reads);
    }

    [Fact]
    public void AFailingPicture_OnlyCostsTheReuse()
    {
        using var reuse = new SignatureReuse(_ => throw new InvalidOperationException("no screen"), () => _clock);
        for (var i = 0; i < 2; i++)
        {
            var signature = reuse.ForStep(Pid, Read);
            signature();
            signature();
        }

        Assert.Equal(4, Reads);
    }

    [Theory]
    [InlineData("""{"action":"wait","duration":0}""", true)]
    [InlineData("""{"action":"click","loc":[5,5],"button":"none"}""", true)] // the invalid button fails before any input
    [InlineData("""{"action":"click","element":"e1"}""", false)]
    public async Task AStepThatReadsNoSignature_EndsTheReuse(string json, bool verify)
    {
        Click("B");
        var step = PerformTools.ParseSteps(JsonElement.Parse($"[{json}]"))[0];
        await PerformTools.RunStep(new ControlTurn(ControlGuard.Off), step, 2, null!, null!, null!, null!, null!, null, verify, 0,
            TestContext.Current.CancellationToken, _reuse);
        Click("C");

        Assert.Equal(4, Reads);
    }
}
