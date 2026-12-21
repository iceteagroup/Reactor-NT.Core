// Licensed under the MIT license. See LICENSE in the repository root.

namespace NT.Reactor;

/// <summary>Mounts, updates and unmounts nodes. Element nodes reconcile their own children (<see cref="ElementNode"/>).</summary>
internal static class Reconciler
{
    /// <summary>Mounts <paramref name="node"/> under <paramref name="parent"/> and returns its native control.</summary>
    public static object? Mount(VisualNode node, VisualNode? parent, ReactorRoot root)
    {
        if (node._mounted)
            throw new InvalidOperationException($"The same {node.GetType().Name} node is used twice; nodes are made anew on each render.");
        node.Attach(parent, root);
        switch (node)
        {
            case ElementNode element:
                return element.Mount();
            case Component component:
                VisualNode? child = component.Render();
                component._child = child;
                object? native = child is null ? null : Mount(child, component, root);
                component.RaiseMounted();
                return native;
            default:
                throw new NotSupportedException(node.GetType().FullName);
        }
    }

    /// <summary><paramref name="next"/> takes over from <paramref name="previous"/> (<see cref="VisualNode.CanUpdate"/>),
    /// under <paramref name="parent"/> (the node that rendered <paramref name="next"/>; null for a root).</summary>
    public static void Update(VisualNode previous, VisualNode next, VisualNode? parent)
    {
        next.TakeOver(previous, parent);
        switch (next)
        {
            case ElementNode element:
                element.Update((ElementNode)previous);
                break;
            case Component component:
                var old = (Component)previous;
                component.TakeStateFrom(old);
                component._child = old._child;
                old._child = null;
                if (component._child is not null)
                    component._child._parent = component;
                component.RaiseParametersChanged();
                Render(component);
                break;
        }
    }

    /// <summary>Unmounts <paramref name="node"/> and what is below it.</summary>
    public static void Unmount(VisualNode node)
    {
        if (!node._mounted)
            return;
        switch (node)
        {
            case ElementNode element:
                element.Unmount();
                break;
            case Component component:
                component.RaiseWillUnmount();
                if (component._child is not null)
                    Unmount(component._child);
                component._mounted = false;
                break;
        }
    }

    /// <summary>Renders <paramref name="component"/> again and reconciles the result with its previous render.</summary>
    public static void Render(Component component)
    {
        component._dirty = false;
        VisualNode? previous = component._child;
        VisualNode? next = component.Render();
        if (previous is null && next is null)
            return;
        if (previous is not null && next is not null && next.CanTakeOver(previous))
        {
            object? before = previous.NativeObject;
            Update(previous, next, component);
            component._child = next;
            object? after = next.NativeObject;
            if (!ReferenceEquals(before, after))
                Replaced(component, before, after, replaced: null);
            return;
        }
        object? oldNative = previous?.NativeObject;
        component._child = next;
        object? newNative = next is null ? null : Mount(next, component, component._root!);
        bool done = Replaced(component, oldNative, newNative, previous);
        if (done && previous is not null)
            Unmount(previous);
    }

    /// <summary>Called once a node's native control is in its parent: applies the properties that belong to the
    /// parent.</summary>
    public static void OnAttached(VisualNode node)
    {
        while (node is Component component)
        {
            if (component._child is null)
                return;
            node = component._child;
        }
        (node as ElementNode)?.ApplyAfterAttach();
    }

    /// <summary>The native control of <paramref name="node"/> changed: tells the nearest element above it (or the
    /// root) to swap it.</summary>
    /// <returns>False when the element defers it (it is reconciling; it unmounts <paramref name="replaced"/> itself).</returns>
    private static bool Replaced(VisualNode node, object? oldNative, object? newNative, VisualNode? replaced)
    {
        VisualNode current = node;
        while (true)
        {
            switch (current._parent)
            {
                case Component parent:
                    current = parent;
                    continue;
                case ElementNode element:
                    return element.ReplaceChildNative(current, oldNative, newNative, replaced);
                default:
                    current._root!.SetNative(newNative);
                    if (newNative is not null)
                        OnAttached(current);
                    return true;
            }
        }
    }
}
