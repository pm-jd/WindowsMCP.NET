using System.Drawing;
using WindowsMcpNet.Models;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

/// <summary>
/// The visibility check behind <c>Observe</c>, driven with a painted fake window: <c>_painted</c> lists
/// the nodes from the bottom to the top layer, the fake UIA hit-test returns the topmost one at a point.
/// </summary>
public class VisibilityPassTests
{
    private const nint Window = 0x20;
    private readonly List<ObservedNode> _nodes = [];
    private readonly List<int> _painted = [];
    private readonly List<Point> _asked = [];
    private bool _budgetSpent;

    public VisibilityPassTests() => Add(null, "Window", new Rectangle(0, 0, 1000, 800), painted: true);

    private int Add(int? parent, string type, Rectangle rect, bool painted)
    {
        var index = _nodes.Count;
        _nodes.Add(new ObservedNode(index, parent, parent is int p ? _nodes[p].Depth + 1 : 0, 0, type, $"{type}{index}", "",
            rect, true, false, null, null, false, null, HitVisible: null));
        if (painted)
            _painted.Add(index);
        return index;
    }

    /// <summary>A container with a column of <paramref name="count"/> buttons in it.</summary>
    private int[] AddList(int parent, Rectangle rect, int count, out int list, bool painted = true)
    {
        list = Add(parent, "Pane", rect, painted);
        var container = list;
        return Enumerable.Range(0, count)
            .Select(i => Add(container, "Button", new Rectangle(rect.X + 10, rect.Y + 10 + i * 30, 100, 24), painted))
            .ToArray();
    }

    private int? HitAt(Point point)
    {
        _asked.Add(point);
        var hit = _painted.FindLastIndex(i => _nodes[i].Rect.Contains(point));
        return hit < 0 ? null : _painted[hit];
    }

    private bool Run(Func<Point, nint>? topLevelAt = null, Func<Point, int?>? hitAt = null)
    {
        var windows = new[] { new ObservedWindow(Window, "t", "c", "p", 1, true, false, _nodes[0].Rect) };
        return VisibilityPass.Run(windows, _nodes, n => n.Parent is not null && n.ControlType is "Button" or "TabItem" or "Group",
            topLevelAt ?? (_ => Window), hitAt ?? HitAt, () => _budgetSpent, CancellationToken.None);
    }

    [Fact]
    public void ElementsOfOneContainer_WithNothingOverThem_NeedOneHitTest()
    {
        var buttons = AddList(0, new Rectangle(0, 0, 400, 700), 20, out _);

        Run();

        Assert.All(buttons, b => Assert.True(_nodes[b].HitVisible));
        Assert.Single(_asked);
    }

    [Fact]
    public void LayerOverTheWholeContainer_ShownToBeBehindIt_IsNotAskedAboutAgain()
    {
        // Chromium lists its empty compositor panes as siblings that cover the whole window.
        Add(0, "Pane", new Rectangle(0, 0, 1000, 800), painted: false);
        var buttons = AddList(0, new Rectangle(0, 0, 400, 700), 20, out _);

        Run();

        Assert.All(buttons, b => Assert.True(_nodes[b].HitVisible));
        Assert.Single(_asked);
    }

    [Fact]
    public void HiddenDockingContent_UnderAnotherPaneOfTheSameSize_IsHidden()
    {
        var rect = new Rectangle(0, 0, 400, 700);
        var hidden = AddList(0, rect, 10, out _);
        var active = AddList(0, rect, 10, out _);

        Run();

        Assert.All(hidden, b => Assert.False(_nodes[b].HitVisible));
        Assert.All(active, b => Assert.True(_nodes[b].HitVisible));
    }

    [Fact]
    public void PopoverOverSomeElements_HidesExactlyThose()
    {
        // The popover does not cover the whole list, so what is true for one element is not for the next.
        var buttons = AddList(0, new Rectangle(0, 0, 400, 700), 20, out _);
        var layer = Add(0, "Pane", new Rectangle(0, 0, 1000, 800), painted: false);
        Add(layer, "Pane", new Rectangle(0, 100, 300, 90), painted: true);

        Run();

        foreach (var b in buttons)
        {
            var centreY = _nodes[b].Rect.Y + 12;
            Assert.Equal(centreY is < 100 or >= 190, _nodes[b].HitVisible);
        }
    }

    [Fact]
    public void PopoverReachingOutOfItsParent_StillCounts()
    {
        var buttons = AddList(0, new Rectangle(0, 100, 400, 600), 10, out _);
        var bar = Add(0, "Pane", new Rectangle(0, 0, 1000, 50), painted: true);
        Add(bar, "Pane", new Rectangle(0, 40, 300, 150), painted: true); // hangs 140 px below the bar

        Run();

        Assert.False(_nodes[buttons[0]].HitVisible);
        Assert.False(_nodes[buttons[1]].HitVisible);
        Assert.All(buttons[3..], b => Assert.True(_nodes[b].HitVisible));
    }

    [Fact]
    public void ElementNotFoundByTheHitTest_TeachesNothing()
    {
        // Something UI Automation does not list lies over everything: every element is asked about.
        var buttons = AddList(0, new Rectangle(0, 0, 400, 700), 5, out _);

        Run(hitAt: p => { _asked.Add(p); return null; });

        Assert.All(buttons, b => Assert.False(_nodes[b].HitVisible));
        Assert.Equal(5, _asked.Count);
    }

    [Fact]
    public void ChildrenOfAHiddenElement_AreNotHitTested()
    {
        var group = Add(0, "Group", new Rectangle(0, 0, 400, 400), painted: true);
        var child = Add(group, "Button", new Rectangle(10, 10, 50, 20), painted: true);
        Add(0, "Pane", new Rectangle(0, 0, 400, 400), painted: true);

        Run();

        Assert.False(_nodes[group].HitVisible);
        Assert.Null(_nodes[child].HitVisible); // the builder drops it with its parent
        Assert.Single(_asked);
    }

    [Fact]
    public void ChildrenOfATabItemTheHitTestMissed_AreStillTested()
    {
        // The builder keeps a TabItem under a Tab although UIA's hit-test misses it, so its children count.
        var tab = Add(0, "Tab", new Rectangle(0, 0, 400, 30), painted: false);
        var item = Add(tab, "TabItem", new Rectangle(0, 0, 100, 30), painted: false);
        var close = Add(item, "Button", new Rectangle(80, 5, 15, 15), painted: true);
        Add(0, "Pane", new Rectangle(0, 0, 60, 30), painted: true);

        Run();

        Assert.False(_nodes[item].HitVisible);
        Assert.True(_nodes[close].HitVisible);
    }

    [Fact]
    public void ElementDrawnInAnotherWindow_IsMarked_WithoutAHitTest()
    {
        var buttons = AddList(0, new Rectangle(0, 0, 400, 700), 4, out _);
        var last = _nodes[buttons[3]].Rect;

        Run(topLevelAt: p => last.Contains(p) ? 0x30 : Window);

        Assert.True(_nodes[buttons[3]].InOtherWindow);
        Assert.False(_nodes[buttons[3]].HitVisible);
        Assert.True(_nodes[buttons[2]].HitVisible);
    }

    [Fact]
    public void BudgetSpent_StopsTheHitTests_AndIsReported()
    {
        var buttons = AddList(0, new Rectangle(0, 0, 400, 700), 4, out _);
        _budgetSpent = true;

        Assert.True(Run());

        Assert.All(buttons, b => Assert.Null(_nodes[b].HitVisible));
        Assert.Empty(_asked);
    }

    [Fact]
    public void BudgetSpentAfterTheFirstAnswer_WhatFollowsFromIt_IsStillGiven()
    {
        var buttons = AddList(0, new Rectangle(0, 0, 400, 700), 4, out _);

        var exceeded = Run(hitAt: p => { _budgetSpent = true; return HitAt(p); });

        Assert.False(exceeded);
        Assert.All(buttons, b => Assert.True(_nodes[b].HitVisible));
    }
}
