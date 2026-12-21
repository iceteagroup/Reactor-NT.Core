// Licensed under the MIT license. See LICENSE in the repository root.

using System.Reflection.Metadata;

[assembly: MetadataUpdateHandler(typeof(NT.Reactor.ReactorRoot))]

namespace NT.Reactor;

/// <summary>
/// Where a tree of nodes is shown: a window's content, a host control, an item container. The stack adapters create it
/// with the UI thread's dispatcher and the place the root control goes.
/// </summary>
/// <remarks>
/// Renders are batched: <see cref="Component.Invalidate"/> marks a component and posts one flush to the UI thread,
/// which renders the marked components, parents before children. Hot reload (<c>dotnet watch</c>, Visual Studio,
/// Rider) renders every root again, keeping the components' state.
/// </remarks>
public sealed class ReactorRoot
{
    private static readonly List<WeakReference<ReactorRoot>> s_roots = [];

    private readonly Action<Action> _post;
    private readonly Action<object?> _setNative;
    private readonly object _lock = new();
    private readonly HashSet<Component> _dirty = new(ReferenceEqualityComparer.Instance);
    private bool _flushPosted;
    private VisualNode? _node;

    /// <param name="post">Runs an action on the UI thread, later (a dispatcher's BeginInvoke).</param>
    /// <param name="setNative">Puts the root's native control where it is shown (null removes it).</param>
    public ReactorRoot(Action<Action> post, Action<object?> setNative)
    {
        _post = post;
        _setNative = setNative;
        lock (s_roots)
            s_roots.Add(new WeakReference<ReactorRoot>(this));
    }

    /// <summary>The node shown.</summary>
    public VisualNode? Node => _node;

    /// <summary>The native control shown.</summary>
    public object? NativeObject => _node?.NativeObject;

    /// <summary>Raised after each batch of renders (and after <see cref="Render"/>).</summary>
    public event EventHandler? Rendered;

    /// <summary>Shows <paramref name="node"/>, reconciling it with what is shown. Call on the UI thread.</summary>
    public void Render(VisualNode? node)
    {
        VisualNode? previous = _node;
        if (previous is not null && node is not null && node.CanTakeOver(previous))
        {
            object? before = previous.NativeObject;
            Reconciler.Update(previous, node, null);
            _node = node;
            if (!ReferenceEquals(before, node.NativeObject))
            {
                _setNative(node.NativeObject);
                Reconciler.OnAttached(node);
            }
        }
        else
        {
            _node = node;
            object? native = node is null ? null : Reconciler.Mount(node, null, this);
            _setNative(native);
            if (native is not null)
                Reconciler.OnAttached(node!);
            if (previous is not null)
                Reconciler.Unmount(previous);
        }
        Rendered?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Removes what is shown and unmounts it.</summary>
    public void Unmount()
    {
        VisualNode? previous = _node;
        _node = null;
        _setNative(null);
        if (previous is not null)
            Reconciler.Unmount(previous);
        lock (s_roots)
            s_roots.RemoveAll(r => !r.TryGetTarget(out var root) || root == this);
    }

    /// <summary>Renders the marked components now, instead of waiting for the posted flush. Call on the UI thread.</summary>
    public void Flush()
    {
        while (true)
        {
            Component[] batch;
            lock (_lock)
            {
                _flushPosted = false;
                if (_dirty.Count == 0)
                    break;
                batch = [.. _dirty];
                _dirty.Clear();
            }
            Array.Sort(batch, static (a, b) => a._depth.CompareTo(b._depth));
            foreach (var component in batch)
            {
                // A parent rendered earlier in the batch has replaced (unmounted) or already rendered it.
                if (component._mounted && component._dirty)
                    Reconciler.Render(component);
            }
        }
        Rendered?.Invoke(this, EventArgs.Empty);
    }

    internal void Schedule(Component component)
    {
        bool post;
        lock (_lock)
        {
            component._dirty = true;
            _dirty.Add(component);
            post = !_flushPosted;
            _flushPosted = true;
        }
        if (post)
            _post(Flush);
    }

    internal void SetNative(object? native) => _setNative(native);

    /// <summary>Renders every component of this root again (hot reload).</summary>
    public void RenderAll()
    {
        if (_node is not null)
            MarkAll(_node);

        void MarkAll(VisualNode node)
        {
            if (node is Component component && component._mounted)
            {
                Schedule(component);
                return; // its render renders the components below it
            }
            if (node is ElementNode element)
            {
                foreach (var child in element.AllChildren())
                    MarkAll(child);
            }
        }
    }

    // Hot reload: called by the runtime after an edit is applied (MetadataUpdateHandler).
    internal static void ClearCache(Type[]? types) { }

    internal static void UpdateApplication(Type[]? types)
    {
        ReactorRoot[] roots;
        lock (s_roots)
        {
            s_roots.RemoveAll(r => !r.TryGetTarget(out _));
            roots = [.. s_roots.Select(r => r.TryGetTarget(out var root) ? root : null).OfType<ReactorRoot>()];
        }
        foreach (var root in roots)
            root._post(root.RenderAll);
    }
}
