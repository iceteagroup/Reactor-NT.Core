// Licensed under the MIT license. See LICENSE in the repository root.

namespace NT.Reactor;

/// <summary>
/// A node that stands for one native control: the properties it sets, the events it handles and its children. The
/// stack adapters derive from it once (<c>Node&lt;T&gt;</c>), creating the control and naming where its children go;
/// the generated fluent methods fill in the rest.
/// </summary>
public abstract class ElementNode : VisualNode
{
    private List<PropertyKey>? _propertyOrder;
    private Dictionary<PropertyKey, object?>? _properties;
    private Dictionary<EventKey, Delegate>? _handlers;
    private List<SlotChildren>? _slots;

    // Mount state: moved from node to node as renders replace each other.
    private object? _native;
    private Dictionary<EventKey, Subscription>? _subscriptions;
    private bool _reconciling;
    private List<VisualNode>? _deferredUnmounts;

    public override object? NativeObject => _native;

    /// <summary>The native control, once mounted.</summary>
    protected object? Native => _native;

    /// <summary>Creates the native control.</summary>
    protected abstract object CreateNative();

    /// <summary>The slot the children go to when no slot is named (<see cref="AddChildren"/> with a null slot); null when
    /// the control has none.</summary>
    protected abstract ChildSlot? GetDefaultSlot(object native);

    /// <summary>Called when the node is unmounted, after its children; disposes the native control where the stack
    /// needs it.</summary>
    protected virtual void DisposeNative(object native) { }

    /// <summary>Called before a render changes the control (suspend layout).</summary>
    protected virtual void BeginUpdate(object native) { }

    /// <summary>Called after a render changed the control (resume layout).</summary>
    protected virtual void EndUpdate(object native) { }

    /// <summary>Called once the native control is created and has its properties, before its children are added
    /// (suspend layout).</summary>
    protected virtual void OnCreated(object native) { }

    /// <summary>Called once the native control has its children, before it is put in its parent (resume layout).</summary>
    protected virtual void OnChildrenMounted(object native) { }

    /// <summary>Sets <paramref name="key"/> to <paramref name="value"/>; a later set of the same key wins.</summary>
    public void SetProperty(PropertyKey key, object? value)
    {
        _properties ??= [];
        _propertyOrder ??= [];
        if (!_properties.ContainsKey(key))
            _propertyOrder.Add(key);
        _properties[key] = value;
    }

    /// <summary>The value this node sets for <paramref name="key"/>.</summary>
    public bool TryGetProperty(PropertyKey key, out object? value)
    {
        value = null;
        return _properties is not null && _properties.TryGetValue(key, out value);
    }

    /// <summary>Handles <paramref name="key"/> with <paramref name="handler"/>, a delegate of the type the key's
    /// trampoline calls; a later handler for the same key replaces it.</summary>
    public void SetHandler(EventKey key, Delegate handler)
    {
        _handlers ??= [];
        _handlers[key] = handler;
    }

    /// <summary>Adds children to <paramref name="slot"/> (null: the control's default slot). Null children are skipped,
    /// so that <c>condition ? node : null</c> works in a child list.</summary>
    public void AddChildren(ChildSlot? slot, IEnumerable<VisualNode?> children)
    {
        _slots ??= [];
        SlotChildren? entry = null;
        foreach (var existing in _slots)
        {
            if (existing.Slot == slot)
            {
                entry = existing;
                break;
            }
        }
        if (entry is null)
        {
            entry = new SlotChildren(slot);
            _slots.Add(entry);
        }
        foreach (var child in children)
        {
            if (child is not null)
                entry.Children.Add(child);
        }
    }

    /// <summary>The children of <paramref name="slot"/> (null: the default slot).</summary>
    public IReadOnlyList<VisualNode> GetChildren(ChildSlot? slot = null)
    {
        if (_slots is not null)
        {
            foreach (var entry in _slots)
            {
                if (entry.Slot == slot)
                    return entry.Children;
            }
        }
        return [];
    }

    internal IEnumerable<VisualNode> AllChildren()
    {
        if (_slots is null)
            yield break;
        foreach (var entry in _slots)
        {
            foreach (var child in entry.Children)
                yield return child;
        }
    }

    // ---- reconciler ----

    internal object Mount()
    {
        object native = CreateNative();
        _native = native;
        ApplyProperties(native, previous: null, afterAttach: false);
        Subscribe(native, previous: null);
        OnCreated(native);
        if (_slots is not null)
        {
            foreach (var entry in _slots)
            {
                entry.Resolved = Resolve(native, entry.Slot);
                int index = 0;
                foreach (var child in entry.Children)
                {
                    object? childNative = Reconciler.Mount(child, this, _root!);
                    if (childNative is null)
                        continue;
                    entry.Resolved.Insert(native, index++, childNative);
                    Reconciler.OnAttached(child);
                }
            }
        }
        OnChildrenMounted(native);
        return native;
    }

    internal void ApplyAfterAttach()
    {
        if (_native is null || _propertyOrder is null)
            return;
        foreach (var key in _propertyOrder)
        {
            if (key.AppliesAfterAttach)
                key.Apply(_native, _properties![key]);
        }
    }

    internal void Update(ElementNode previous)
    {
        object native = previous._native!;
        _native = native;
        _subscriptions = previous._subscriptions;
        previous._subscriptions = null;
        BeginUpdate(native);
        try
        {
            ApplyProperties(native, previous, afterAttach: true);
            Subscribe(native, previous);
            ReconcileSlots(native, previous);
        }
        finally
        {
            EndUpdate(native);
        }
    }

    internal void Unmount()
    {
        if (_slots is not null)
        {
            foreach (var entry in _slots)
            {
                foreach (var child in entry.Children)
                    Reconciler.Unmount(child);
            }
        }
        if (_subscriptions is not null)
        {
            foreach (var subscription in _subscriptions.Values)
                subscription.Handle.Dispose();
            _subscriptions = null;
        }
        if (_native is not null)
            DisposeNative(_native);
        _mounted = false;
    }

    /// <summary>A child's native control changed outside this node's own reconciliation (a component below re-rendered
    /// into another control): put the new one where the old one was.</summary>
    /// <returns>False while this node is reconciling its children: the reconciliation sees the change itself, and
    /// <paramref name="replaced"/> is unmounted when it ends.</returns>
    internal bool ReplaceChildNative(VisualNode child, object? oldNative, object? newNative, VisualNode? replaced)
    {
        if (_reconciling)
        {
            if (replaced is not null)
                (_deferredUnmounts ??= []).Add(replaced);
            return false;
        }
        if (_slots is null || _native is null)
            return true;
        foreach (var entry in _slots)
        {
            int index = 0;
            foreach (var sibling in entry.Children)
            {
                if (sibling == child)
                {
                    if (oldNative is not null)
                        entry.Resolved!.Remove(_native, index, oldNative);
                    if (newNative is not null)
                    {
                        entry.Resolved!.Insert(_native, index, newNative);
                        Reconciler.OnAttached(child);
                    }
                    return true;
                }
                if (sibling.NativeObject is not null)
                    index++;
            }
        }
        return true;
    }

    private ChildSlot Resolve(object native, ChildSlot? slot) =>
        slot ?? GetDefaultSlot(native)
        ?? throw new InvalidOperationException($"{native.GetType().Name} has no default slot for children; name one.");

    private void ApplyProperties(object native, ElementNode? previous, bool afterAttach)
    {
        if (previous?._propertyOrder is { } oldKeys)
        {
            foreach (var key in oldKeys)
            {
                if (_properties is null || !_properties.ContainsKey(key))
                    key.Reset(native);
            }
        }
        if (_propertyOrder is null)
            return;
        foreach (var key in _propertyOrder)
        {
            if (key.AppliesAfterAttach && !afterAttach)
                continue;
            object? value = _properties![key];
            if (previous?._properties is { } old && old.TryGetValue(key, out object? oldValue) && key.ValueEquals(oldValue, value))
                continue;
            key.Apply(native, value);
        }
    }

    private void Subscribe(object native, ElementNode? previous)
    {
        if (_subscriptions is not null)
        {
            List<EventKey>? gone = null;
            foreach (var (key, subscription) in _subscriptions)
            {
                if (_handlers is null || !_handlers.ContainsKey(key))
                {
                    subscription.Handle.Dispose();
                    (gone ??= []).Add(key);
                }
            }
            if (gone is not null)
            {
                foreach (var key in gone)
                    _subscriptions.Remove(key);
            }
        }
        if (_handlers is null)
            return;
        foreach (var (key, handler) in _handlers)
        {
            _subscriptions ??= [];
            if (_subscriptions.TryGetValue(key, out var existing))
            {
                existing.Sink.Handler = handler;
            }
            else
            {
                var sink = new EventSink { Handler = handler };
                _subscriptions[key] = new Subscription(key.Subscribe(native, sink), sink);
            }
        }
    }

    private void ReconcileSlots(object native, ElementNode previous)
    {
        var oldSlots = previous._slots;
        var newSlots = _slots;
        _reconciling = true;
        try
        {
            if (newSlots is not null)
            {
                foreach (var entry in newSlots)
                {
                    SlotChildren? old = Find(oldSlots, entry.Slot);
                    entry.Resolved = old?.Resolved ?? Resolve(native, entry.Slot);
                    ReconcileChildren(native, entry.Resolved, old?.Children ?? [], entry.Children);
                }
            }
            if (oldSlots is not null)
            {
                foreach (var old in oldSlots)
                {
                    if (Find(newSlots, old.Slot) is null)
                        ReconcileChildren(native, old.Resolved!, old.Children, []);
                }
            }
        }
        finally
        {
            _reconciling = false;
        }
        if (_deferredUnmounts is { } deferred)
        {
            _deferredUnmounts = null;
            foreach (var node in deferred)
                Reconciler.Unmount(node);
        }
    }

    private static SlotChildren? Find(List<SlotChildren>? slots, ChildSlot? slot)
    {
        if (slots is null)
            return null;
        foreach (var entry in slots)
        {
            if (entry.Slot == slot)
                return entry;
        }
        return null;
    }

    private void ReconcileChildren(object native, ChildSlot slot, List<VisualNode> oldChildren, List<VisualNode> newChildren)
    {
        // 1. Match each new child to an old one: by key when it has one, otherwise by position among the unkeyed.
        Dictionary<object, VisualNode>? keyed = null;
        List<VisualNode>? unkeyed = null;
        foreach (var old in oldChildren)
        {
            if (old.Key is not null)
                (keyed ??= [])[old.Key] = old;
            else
                (unkeyed ??= []).Add(old);
        }
        var matches = new VisualNode?[newChildren.Count];
        var used = new HashSet<VisualNode>(ReferenceEqualityComparer.Instance);
        int nextUnkeyed = 0;
        for (int i = 0; i < newChildren.Count; i++)
        {
            VisualNode child = newChildren[i];
            VisualNode? candidate = null;
            if (child.Key is not null)
            {
                keyed?.TryGetValue(child.Key, out candidate);
            }
            else if (unkeyed is not null && nextUnkeyed < unkeyed.Count)
            {
                candidate = unkeyed[nextUnkeyed++];
            }
            if (candidate is not null && !used.Contains(candidate) && child.CanTakeOver(candidate))
            {
                matches[i] = candidate;
                used.Add(candidate);
            }
        }

        // 2. The native children as they stand: the old children's, in order. Remove the unmatched ones.
        var current = new List<object>(oldChildren.Count);
        foreach (var old in oldChildren)
        {
            if (old.NativeObject is { } n)
                current.Add(n);
        }
        foreach (var old in oldChildren)
        {
            if (used.Contains(old))
                continue;
            if (old.NativeObject is { } n)
            {
                int index = IndexOf(current, n);
                slot.Remove(native, index, n);
                current.RemoveAt(index);
            }
            Reconciler.Unmount(old);
        }

        // 3. Walk the new children: update or mount each one, and move its native control into place.
        int target = 0;
        for (int i = 0; i < newChildren.Count; i++)
        {
            VisualNode child = newChildren[i];
            VisualNode? match = matches[i];
            if (match is not null)
            {
                object? before = match.NativeObject;
                Reconciler.Update(match, child, this);
                object? after = child.NativeObject;
                if (!ReferenceEquals(before, after))
                {
                    if (before is not null)
                    {
                        int index = IndexOf(current, before);
                        slot.Remove(native, index, before);
                        current.RemoveAt(index);
                    }
                    if (after is not null)
                    {
                        slot.Insert(native, target, after);
                        current.Insert(target, after);
                        Reconciler.OnAttached(child);
                        target++;
                    }
                }
                else if (after is not null)
                {
                    int index = IndexOf(current, after);
                    if (index != target)
                    {
                        slot.Move(native, index, target, after);
                        current.RemoveAt(index);
                        current.Insert(target, after);
                    }
                    target++;
                }
            }
            else
            {
                object? created = Reconciler.Mount(child, this, _root!);
                if (created is not null)
                {
                    slot.Insert(native, target, created);
                    current.Insert(target, created);
                    Reconciler.OnAttached(child);
                    target++;
                }
            }
        }
    }

    private static int IndexOf(List<object> list, object item)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], item))
                return i;
        }
        throw new InvalidOperationException("A native child is missing from its parent's list.");
    }

    private sealed class SlotChildren(ChildSlot? slot)
    {
        public ChildSlot? Slot { get; } = slot;
        public List<VisualNode> Children { get; } = [];
        public ChildSlot? Resolved { get; set; }
    }

    private readonly record struct Subscription(IDisposable Handle, EventSink Sink);
}
