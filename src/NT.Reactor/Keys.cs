// Licensed under the MIT license. See LICENSE in the repository root.

namespace NT.Reactor;

/// <summary>
/// A property a node can set on its native control. The stack adapters supply the implementations: a dependency
/// property (WPF NT), a bindable property (MAUI NT) or a typed setter with a <see cref="System.ComponentModel.PropertyDescriptor"/>
/// reset (WinForms NT). One instance per property, shared by every node that sets it: the reconciler compares the
/// values a node set on its last render with the values it sets now and only applies the difference.
/// </summary>
public abstract class PropertyKey
{
    protected PropertyKey(string name) => Name = name;

    /// <summary>The property's name, for diagnostics and the debugger.</summary>
    public string Name { get; }

    /// <summary>
    /// True for a property that belongs to the parent (a cell of a table layout, a dock edge) and can only be applied
    /// once the native control is in its parent. The reconciler applies it right after inserting the control.
    /// </summary>
    public virtual bool AppliesAfterAttach => false;

    /// <summary>Sets the property on <paramref name="native"/>.</summary>
    public abstract void Apply(object native, object? value);

    /// <summary>
    /// Puts the property back to what <paramref name="native"/> would have without the node: its default, or what a
    /// style, a template or the parent gives it. Called when a render no longer sets a property the previous one set.
    /// </summary>
    public abstract void Reset(object native);

    /// <summary>Whether two values set by successive renders are the same (and need not be applied again).</summary>
    public virtual bool ValueEquals(object? a, object? b) => Equals(a, b);

    public override string ToString() => Name;
}

/// <summary>A property set through typed delegates.</summary>
/// <typeparam name="TNative">The type that declares the property.</typeparam>
/// <typeparam name="TValue">The property's type.</typeparam>
public class PropertyKey<TNative, TValue> : PropertyKey
{
    private readonly Func<TNative, TValue>? _get;
    private readonly Action<TNative, TValue> _set;
    private readonly Action<TNative>? _reset;
    private readonly bool _afterAttach;

    /// <param name="name">The property's name.</param>
    /// <param name="get">Reads the current value; a set is skipped when the control already has the value (so that a
    /// controlled property does not move the caret of the text the user is typing). Null to always set.</param>
    /// <param name="set">Sets the value.</param>
    /// <param name="reset">Puts the property back to its default. Null: the default of <typeparamref name="TValue"/>
    /// is set.</param>
    /// <param name="appliesAfterAttach">See <see cref="PropertyKey.AppliesAfterAttach"/>.</param>
    public PropertyKey(string name, Func<TNative, TValue>? get, Action<TNative, TValue> set, Action<TNative>? reset = null,
        bool appliesAfterAttach = false)
        : base(name)
    {
        _get = get;
        _set = set;
        _reset = reset;
        _afterAttach = appliesAfterAttach;
    }

    public override bool AppliesAfterAttach => _afterAttach;

    public override void Apply(object native, object? value)
    {
        var target = (TNative)native;
        var typed = (TValue)value!;
        if (_get is not null && EqualityComparer<TValue>.Default.Equals(_get(target), typed))
            return;
        _set(target, typed);
    }

    public override void Reset(object native)
    {
        if (_reset is not null)
            _reset((TNative)native);
        else
            _set((TNative)native, default!);
    }
}

/// <summary>
/// An event a node can handle on its native control. The reconciler subscribes once per control and event, and points
/// the subscription at the newest handler on each render, so a lambda that captures the render's state is never stale
/// and the native event is not detached and attached again.
/// </summary>
public abstract class EventKey
{
    protected EventKey(string name) => Name = name;

    /// <summary>The event's name, for diagnostics.</summary>
    public string Name { get; }

    /// <summary>Subscribes to the event on <paramref name="native"/>; the subscription calls <see cref="EventSink.Handler"/>.</summary>
    /// <returns>Disposing it unsubscribes.</returns>
    public abstract IDisposable Subscribe(object native, EventSink sink);

    public override string ToString() => Name;
}

/// <summary>Holds the handler a native event subscription calls: the one the latest render gave.</summary>
public sealed class EventSink
{
    /// <summary>The handler, a delegate of the type the event's key expects.</summary>
    public Delegate? Handler { get; set; }
}

/// <summary>An event subscribed through typed delegates.</summary>
/// <typeparam name="TNative">The type that declares the event.</typeparam>
/// <typeparam name="THandler">The event's delegate type.</typeparam>
public sealed class EventKey<TNative, THandler> : EventKey where THandler : Delegate
{
    private readonly Action<TNative, THandler> _add;
    private readonly Action<TNative, THandler> _remove;
    private readonly Func<TNative, EventSink, THandler> _trampoline;

    /// <param name="name">The event's name.</param>
    /// <param name="add">Adds a handler: <c>(c, h) => c.Click += h</c>.</param>
    /// <param name="remove">Removes it: <c>(c, h) => c.Click -= h</c>.</param>
    /// <param name="trampoline">Makes the native handler that calls the sink's handler:
    /// <c>(c, sink) => (s, e) => ((Action&lt;Control, EventArgs&gt;?)sink.Handler)?.Invoke(c, e)</c>.</param>
    public EventKey(string name, Action<TNative, THandler> add, Action<TNative, THandler> remove,
        Func<TNative, EventSink, THandler> trampoline)
        : base(name)
    {
        _add = add;
        _remove = remove;
        _trampoline = trampoline;
    }

    public override IDisposable Subscribe(object native, EventSink sink)
    {
        var target = (TNative)native;
        THandler handler = _trampoline(target, sink);
        _add(target, handler);
        return new Subscription(() => _remove(target, handler));
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose()
        {
            _dispose?.Invoke();
            _dispose = null;
        }
    }
}

/// <summary>
/// Where a parent holds its child controls: a panel's children, a content property, the controls of a container. The
/// stack adapters supply the implementations. Indices count the native children this slot holds, in order.
/// </summary>
public abstract class ChildSlot
{
    protected ChildSlot(string name) => Name = name;

    /// <summary>The slot's name, for diagnostics.</summary>
    public string Name { get; }

    /// <summary>True for a slot that holds one child (a content property).</summary>
    public virtual bool IsSingle => false;

    /// <summary>Inserts <paramref name="child"/> at <paramref name="index"/>.</summary>
    public abstract void Insert(object parent, int index, object child);

    /// <summary>Removes <paramref name="child"/>, which is at <paramref name="index"/>.</summary>
    public abstract void Remove(object parent, int index, object child);

    /// <summary>Moves <paramref name="child"/> from <paramref name="from"/> to <paramref name="to"/> (an index after the
    /// removal). The default removes and inserts it.</summary>
    public virtual void Move(object parent, int from, int to, object child)
    {
        Remove(parent, from, child);
        Insert(parent, to, child);
    }

    public override string ToString() => Name;
}

/// <summary>A slot over a list the parent owns (<c>panel.Children</c>, <c>items.Items</c>).</summary>
public sealed class ListSlot<TParent>(string name, Func<TParent, System.Collections.IList> list) : ChildSlot(name)
{
    public override void Insert(object parent, int index, object child) => list((TParent)parent).Insert(index, child);

    public override void Remove(object parent, int index, object child) => list((TParent)parent).RemoveAt(index);
}

/// <summary>A slot over a property that holds one child (<c>Content</c>, <c>Child</c>).</summary>
public sealed class SingleSlot<TParent, TChild>(string name, Action<TParent, TChild?> set) : ChildSlot(name)
    where TChild : class
{
    public override bool IsSingle => true;

    public override void Insert(object parent, int index, object child) => set((TParent)parent, (TChild)child);

    public override void Remove(object parent, int index, object child) => set((TParent)parent, null);
}

/// <summary>Keys for plain CLR properties, shared by the stack adapters.</summary>
public static class PropertyKeys
{
    /// <summary>
    /// A key for a CLR property (no dependency or bindable property behind it). <paramref name="reset"/> null: the
    /// property is reset through its <see cref="System.ComponentModel.PropertyDescriptor"/> (its Reset method or
    /// <see cref="System.ComponentModel.DefaultValueAttribute"/>), else to the value a new instance has.
    /// </summary>
    public static PropertyKey<TNative, TValue> Clr<TNative, TValue>(string name, Func<TNative, TValue>? get, Action<TNative, TValue> set,
        Action<TNative>? reset)
        where TNative : class
        => new(name, get, set, reset ?? DescriptorReset(name, get, set));

    private static Action<TNative> DescriptorReset<TNative, TValue>(string name, Func<TNative, TValue>? get, Action<TNative, TValue> set)
        where TNative : class
    {
        System.ComponentModel.PropertyDescriptor? descriptor = null;
        bool looked = false;
        bool prototypeRead = false;
        TValue? prototypeValue = default;
        return target =>
        {
            if (!looked)
            {
                descriptor = Describe(target.GetType(), name);
                looked = true;
            }
            if (descriptor is not null && descriptor.CanResetValue(target))
            {
                descriptor.ResetValue(target);
                return;
            }
            if (!prototypeRead)
            {
                prototypeRead = true;
                prototypeValue = get is not null && Prototype(target.GetType()) is TNative prototype ? get(prototype) : default;
            }
            set(target, prototypeValue!);
        };
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode",
        Justification = "A trimmed application without the descriptor falls back to the value a new instance has.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2072",
        Justification = "As above.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2067",
        Justification = "As above.")]
    private static System.ComponentModel.PropertyDescriptor? Describe(Type type, string name) =>
        System.ComponentModel.TypeDescriptor.GetProperties(type)[name];

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2072",
        Justification = "The type is the target's own, which has been created, so its constructor is kept.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2067",
        Justification = "As above.")]
    private static object? Prototype(Type type)
    {
        try
        {
            return Activator.CreateInstance(type);
        }
        catch (MissingMethodException)
        {
            return null;
        }
    }
}
