using System.Drawing;
using WindowsMcpNet.Models;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

/// <summary>
/// The visibility check of <c>Observe</c>: decides for every node of a hit-tested window (<see cref="WindowRoles"/>) whether
/// it is visible at its centre, with as few UI Automation hit-tests as possible: each one is a
/// cross-process call (measured: about 3 ms), and UI Automation has none for several points at once.
/// What earlier hit-tests already show is not asked again (<see cref="LayerOrder"/>), nor is anything
/// asked about the children of a hidden element. Pure: the desktop is reached only through the delegates.
/// </summary>
internal static class VisibilityPass
{
    /// <summary>
    /// Hit-tests <paramref name="nodes"/> (pre-order, <see cref="ObservedNode.Index"/> = position) and
    /// writes <see cref="ObservedNode.HitVisible"/>/<see cref="ObservedNode.InOtherWindow"/> back.
    /// Returns whether the time budget left a node without its UIA hit-test.
    /// </summary>
    /// <param name="isTestable">Whether the node takes part: not a root, of a type that can be emitted,
    /// in a hit-tested window.</param>
    /// <param name="topLevelAt">The top-level window at a screen point (Win32).</param>
    /// <param name="uiaHitAt">The UIA hit-test: index of the collected node at a screen point, null when
    /// it failed or found an element that was not collected.</param>
    public static bool Run(
        IReadOnlyList<ObservedWindow> windows, IList<ObservedNode> nodes, Func<ObservedNode, bool> isTestable,
        Func<Point, nint> topLevelAt, Func<Point, int?> uiaHitAt, Func<bool> budgetSpent, CancellationToken ct)
    {
        var budgetExceeded = false;
        var order = new LayerOrder(nodes);
        var dropped = new bool[nodes.Count];
        for (var i = 0; i < nodes.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var node = nodes[i];
            if (node.Parent is int parent && dropped[parent])
            {
                dropped[i] = true; // goes with its parent, whatever a hit-test would say
                continue;
            }

            if (!isTestable(node))
                continue;

            var centre = new Point(node.Rect.X + node.Rect.Width / 2, node.Rect.Y + node.Rect.Height / 2);
            var knownVisible = order.IsKnownVisible(i, centre);
            var hit = ObservationService.ClassifyHit(
                topLevelAt(centre), windows[node.Window].Handle, budgetSpent: !knownVisible && budgetSpent(),
                () => knownVisible || IsHit(i, centre));
            if (hit == ObservationService.NodeHit.NotTested)
            {
                budgetExceeded = true; // the node keeps HitVisible = null and the observation is truncated
                continue;
            }

            nodes[i] = node with
            {
                HitVisible = hit == ObservationService.NodeHit.Visible,
                InOtherWindow = hit == ObservationService.NodeHit.InOtherWindow,
            };
            dropped[i] = ObservationBuilder.IsDroppedByHitTest(nodes[i], node.Parent is int p ? nodes[p] : null);
        }

        return budgetExceeded;

        // Visible: the hit-test finds the node itself, one of its descendants (an inner element took the
        // point) or one of its ancestors (list and tree items are not always found on their own).
        bool IsHit(int index, Point centre)
        {
            if (uiaHitAt(centre) is not { } found || !order.AreRelated(index, found))
                return false;

            order.Learn(index, centre, found);
            return true;
        }
    }
}
