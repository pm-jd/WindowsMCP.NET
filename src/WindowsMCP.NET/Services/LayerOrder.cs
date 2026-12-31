using System.Drawing;
using WindowsMcpNet.Models;

namespace WindowsMcpNet.Services;

/// <summary>
/// What the UIA hit-tests of one observation have shown about which elements lie on top, so that not
/// every element needs its own hit-test. UI Automation reports no z-order, and rectangles alone do not
/// tell: e.g. Chromium lists empty panes that cover the whole window but are painted behind everything.
/// <para>The rule: an element <c>O</c> whose rectangle contains a whole container <c>A</c> it is not
/// related to is a layer either in front of everything in <c>A</c> or behind all of it. One hit-test
/// that finds something of <c>A</c> at a point inside <c>O</c> proves "behind", for all of <c>A</c>.
/// An element that covers only a part of the container (popover, sticky header) is never learned.</para>
/// <para>Only "visible" is ever concluded, never "hidden": in doubt UI Automation is asked.
/// <b>Not protected</b>: an element that UI Automation does not list, or a layer painted only in places
/// and without elements of its own there, lying over a part of a container that is already known.</para>
/// </summary>
internal sealed class LayerOrder
{
    private readonly IList<ObservedNode> _nodes;
    private readonly int[] _subtreeEnd;
    private readonly Rectangle[] _inWindow;
    private readonly bool[] _seen;
    private readonly HashSet<(int Container, int Layer)> _behind = [];

    /// <param name="nodes">Pre-order list, <see cref="ObservedNode.Index"/> = position.</param>
    public LayerOrder(IList<ObservedNode> nodes)
    {
        _nodes = nodes;
        _subtreeEnd = new int[nodes.Count];
        _inWindow = new Rectangle[nodes.Count];
        _seen = new bool[nodes.Count];

        var root = Rectangle.Empty;
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Parent is null)
                root = nodes[i].Rect;
            // Scrolled content is larger than what can be seen of it.
            _inWindow[i] = Rectangle.Intersect(nodes[i].Rect, root);
        }

        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            _subtreeEnd[i] = Math.Max(_subtreeEnd[i], i + 1);
            if (nodes[i].Parent is int parent)
                _subtreeEnd[parent] = Math.Max(_subtreeEnd[parent], _subtreeEnd[i]);
        }
    }

    /// <summary>One is the other, or lies in its subtree.</summary>
    public bool AreRelated(int a, int b) => IsAncestorOrSelf(a, b) || IsAncestorOrSelf(b, a);

    /// <summary>Whether earlier hit-tests already show that <paramref name="index"/> is visible at
    /// <paramref name="point"/>: something of one of its containers was found before, and every
    /// unrelated element at the point is known to lie behind it.</summary>
    public bool IsKnownVisible(int index, Point point)
    {
        var seen = false;
        for (int? a = index; a is int container && _nodes[container].Parent is not null; a = _nodes[container].Parent)
            seen |= _seen[container];

        return seen && UnrelatedAt(index, point).All(layer => IsKnownBehind(index, layer));
    }

    /// <summary>Takes in a hit-test that showed <paramref name="index"/> to be visible at
    /// <paramref name="point"/> by finding <paramref name="hit"/> there.</summary>
    public void Learn(int index, Point point, int hit)
    {
        var layers = UnrelatedAt(index, point).ToList();
        for (int? a = index; a is int container && _nodes[container].Parent is not null; a = _nodes[container].Parent)
        {
            if (!IsAncestorOrSelf(container, hit))
                continue; // an ancestor answered: that says nothing about the levels below it

            _seen[container] = true;
            foreach (var layer in layers)
            {
                if (!IsAncestorOrSelf(container, layer) && _inWindow[layer].Contains(_inWindow[container]))
                    _behind.Add((container, layer));
            }
        }
    }

    private bool IsKnownBehind(int index, int layer)
    {
        for (int? a = index; a is int container && !IsAncestorOrSelf(container, layer); a = _nodes[container].Parent)
        {
            if (_behind.Contains((container, layer)))
                return true;
        }

        return false;
    }

    /// <summary>The elements of the same window at a point that are neither the element itself nor one
    /// of its ancestors or descendants.</summary>
    private IEnumerable<int> UnrelatedAt(int index, Point point)
    {
        var root = index;
        while (_nodes[root].Parent is int parent)
            root = parent;

        for (var i = root + 1; i < _subtreeEnd[root]; i++)
        {
            if (_inWindow[i].Contains(point) && !AreRelated(index, i))
                yield return i;
        }
    }

    private bool IsAncestorOrSelf(int ancestor, int index) => ancestor <= index && index < _subtreeEnd[ancestor];
}
