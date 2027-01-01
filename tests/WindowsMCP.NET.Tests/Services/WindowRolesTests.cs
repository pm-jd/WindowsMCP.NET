using System.Drawing;
using WindowsMcpNet.Models;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

/// <summary>
/// Which windows of a process <c>Observe</c> hit-tests and which one is its main window. The lists are
/// topmost first, as <c>EnumWindows</c> returns them.
/// </summary>
public class WindowRolesTests
{
    private const nint Main = 0x10;
    private static readonly Rectangle Large = new(0, 0, 1900, 1000);
    private static readonly Rectangle Small = new(80, 80, 200, 300);

    private static ObservedWindow Window(nint handle, Rectangle rect, int pid = 1) =>
        new(handle, "t", "c", "p", pid, false, false, rect);

    private static ObservedWindow Minimized(nint handle, int pid = 1) =>
        Window(handle, new Rectangle(-32000, -32000, 160, 28), pid) with { Minimized = true };

    private static int[] HitTested(params ObservedWindow[] windows)
    {
        var roles = new WindowRoles(windows);
        return Enumerable.Range(0, windows.Length).Where(roles.IsHitTested).ToArray();
    }

    private static int[] MainWindows(params ObservedWindow[] windows)
    {
        var roles = new WindowRoles(windows);
        return Enumerable.Range(0, windows.Length).Where(roles.IsMain).ToArray();
    }

    [Fact]
    public void MinimizedWindowAtTheBottom_DoesNotReplaceTheMainWindow()
    {
        ObservedWindow[] windows = [Window(Main, Large), Minimized(0x20)];

        Assert.Equal([0], MainWindows(windows));
        Assert.Equal([0], HitTested(windows));
    }

    [Fact]
    public void FloatingPanesWithoutOwnerBehindTheMainWindow_AreCheckedLikeIt()
    {
        ObservedWindow[] windows = [Window(Main, Large), Window(0x20, Small), Window(0x30, Small), Minimized(0x40)];

        Assert.Equal([0], MainWindows(windows));
        Assert.Equal([0, 1, 2], HitTested(windows));
    }

    [Fact]
    public void FloatingPaneWithoutOwnerInFront_DoesNotReplaceTheMainWindow()
    {
        ObservedWindow[] windows = [Window(0x20, Small), Window(Main, Large)];

        Assert.Equal([1], MainWindows(windows));
        Assert.Equal([0, 1], HitTested(windows));
    }

    [Fact]
    public void OwnedDialogAndFloatingPane_AreTrustedAndTransient()
    {
        // Larger than its owner on purpose: a dialog never becomes the main window.
        ObservedWindow[] windows =
            [Window(0x30, Large) with { Owner = Main, Modal = true }, Window(0x20, Small) with { Owner = Main }, Window(Main, Small)];

        Assert.Equal([2], MainWindows(windows));
        Assert.Equal([2], HitTested(windows));
    }

    [Fact]
    public void MenuWithoutOwner_IsTrustedAndTransient()
    {
        ObservedWindow[] windows = [Window(0x20, Small) with { Popup = true }, Window(Main, Large), Minimized(0x30)];

        Assert.Equal([1], MainWindows(windows));
        Assert.Equal([1], HitTested(windows));
    }

    [Fact]
    public void EqualWindows_AreAllChecked_AndTheBottomMostIsTheMainOne()
    {
        ObservedWindow[] windows = [Window(0x20, Large), Window(0x30, Large)];

        Assert.Equal([1], MainWindows(windows));
        Assert.Equal([0, 1], HitTested(windows));
    }

    [Fact]
    public void OwnerThatIsNotAListedWindow_DoesNotCount()
    {
        // WinForms (ShowInTaskbar = false) and Delphi own their main form by a hidden or empty window.
        ObservedWindow[] windows = [Window(0x20, Small) with { Popup = true }, Window(Main, Large) with { Owner = 0x99 }, Minimized(0x30)];

        Assert.Equal([1], MainWindows(windows));
        Assert.Equal([1], HitTested(windows));
    }

    [Fact]
    public void BorderlessMainWindow_IsStillTheMainWindow()
    {
        ObservedWindow[] windows = [Window(0x20, Small) with { Popup = true }, Window(Main, Large) with { Popup = true }, Minimized(0x30)];

        Assert.Equal([1], MainWindows(windows));
        Assert.Equal([1], HitTested(windows));
    }

    [Fact]
    public void OnlyMinimizedWindows_TheBottomMostIsTheMainOne()
    {
        ObservedWindow[] windows = [Minimized(0x20), Minimized(Main)];

        Assert.Equal([1], MainWindows(windows));
        Assert.Empty(HitTested(windows));
    }

    [Fact]
    public void EveryProcessHasItsOwnMainWindow()
    {
        ObservedWindow[] windows =
            [Window(Main, Small, pid: 1), Window(0x20, Large, pid: 2), Minimized(0x30, pid: 1), Minimized(0x40, pid: 2)];

        Assert.Equal([0, 1], MainWindows(windows));
    }
}
