using System.Drawing;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

public class ClickWindowGuardTests
{
    private const nint App = 1, Other = 2, Dialog = 3, Menu = 4;

    /// <summary>Dialog and menu belong to the application.</summary>
    private sealed class FakeWindows : IClickWindows
    {
        public nint Front = App;
        public nint UnderPoint = App;
        public nint Foreground() => Front;
        public nint At(Point p) => UnderPoint;
        public nint OwnerOf(nint window) => window is Dialog or Menu ? App : 0;
        public string TitleOf(nint window) => window == Dialog ? "Save changes?" : "";
    }

    private readonly FakeWindows _windows = new();
    private readonly ClickWindowGuard _guard;

    public ClickWindowGuardTests() => _guard = new ClickWindowGuard(_windows);

    private void Click(nint underPoint)
    {
        _windows.UnderPoint = underPoint;
        _guard.BeforeClick(new Point(10, 10));
    }

    [Fact]
    public void ADialogThatOpened_StopsTheNextClick_AndIsNamed()
    {
        Click(App);
        _windows.Front = Dialog;

        var ex = Assert.Throws<WindowChangedException>(() => Click(App));

        Assert.Contains("nothing was clicked", ex.Message);
        Assert.Contains("'Save changes?'", ex.Message);
        Assert.Contains("stop_on_window_change=false", ex.Message);
    }

    [Fact]
    public void TheFirstClick_IsNeverStopped()
    {
        _windows.Front = Dialog;
        Click(App);
    }

    [Fact]
    public void AClickThatBringsItsOwnWindowToTheFront_IsNoChange()
    {
        _windows.Front = Other;
        Click(App);
        _windows.Front = App;
        Click(App);
    }

    [Fact]
    public void AMenuOverTheWindow_IsNoChange()
    {
        Click(App);
        Click(Menu);
        Click(App);
    }

    [Fact]
    public void ClosingADialog_LeadsBackToItsOwner()
    {
        _windows.Front = Dialog;
        Click(Dialog);
        _windows.Front = App;
        Click(App);
    }

    [Fact]
    public void ADialogOpenedFromAMenu_StopsTheNextClick()
    {
        Click(App);
        Click(Menu);
        _windows.Front = Dialog;

        Assert.Throws<WindowChangedException>(() => Click(Dialog));
    }

    [Fact]
    public void AnotherApplicationInFront_StopsTheNextClick()
    {
        Click(App);
        _windows.Front = Other;

        Assert.Throws<WindowChangedException>(() => Click(App));
    }

    [Fact]
    public void WithoutAForegroundWindow_NothingCanBeSaid()
    {
        Click(App);
        _windows.Front = 0;
        Click(App);
    }
}
