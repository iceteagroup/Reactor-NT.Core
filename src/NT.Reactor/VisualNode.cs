// Licensed under the MIT license. See LICENSE in the repository root.

namespace NT.Reactor;

/// <summary>
/// A node of the tree a render returns: an <see cref="ElementNode"/>, which stands for one native control, or a
/// <see cref="Component"/>, which renders other nodes. Nodes are descriptions, made anew on each render; the reconciler
/// matches each one to the node that stood in its place on the previous render and changes the native controls only
/// where the two differ.
/// </summary>
public abstract class VisualNode
{
    internal VisualNode? _parent;
    internal ReactorRoot? _root;
    internal int _depth;
    internal bool _mounted;

    /// <summary>
    /// Identifies the node among its siblings, so that a list that is reordered, filtered or added to keeps each
    /// item's control (and a component's state) instead of matching items by position.
    /// </summary>
    public object? Key { get; internal set; }

    /// <summary>True while the node is the one on screen (between its mount and its unmount or replacement).</summary>
    public bool IsMounted => _mounted;

    /// <summary>The root the node is mounted under.</summary>
    public ReactorRoot? Root => _root;

    /// <summary>The native control the node stands for (for a component, the one its render stands for), or null.</summary>
    public abstract object? NativeObject { get; }

    /// <summary>Whether the node can take over from <paramref name="previous"/>, which stood in its place: by default
    /// when both have the same type and key.</summary>
    protected virtual bool CanUpdate(VisualNode previous) =>
        previous.GetType() == GetType() && Equals(previous.Key, Key);

    internal bool CanTakeOver(VisualNode previous) => CanUpdate(previous);

    internal void Attach(VisualNode? parent, ReactorRoot root)
    {
        _parent = parent;
        _root = root;
        _depth = parent is null ? 0 : parent._depth + 1;
        _mounted = true;
    }

    internal void TakeOver(VisualNode previous, VisualNode? parent)
    {
        _parent = parent;
        _root = previous._root;
        _depth = previous._depth;
        _mounted = true;
        previous._mounted = false;
    }
}

/// <summary>Methods every node has.</summary>
public static class VisualNodeExtensions
{
    /// <summary>Sets <see cref="VisualNode.Key"/>: the identity of the node among its siblings.</summary>
    public static T WithKey<T>(this T node, object key) where T : VisualNode
    {
        node.Key = key;
        return node;
    }
}
