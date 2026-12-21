// Licensed under the MIT license. See LICENSE in the repository root.

namespace NT.Reactor;

/// <summary>
/// A piece of user interface written as a function of its state: <see cref="Render"/> returns the nodes to show, and
/// changing the state renders it again. The reconciler keeps the controls a render did not change.
/// </summary>
/// <remarks>
/// A component that renders another is created anew on each render of its parent; the new instance takes over the
/// state (and the controls) of the one it replaces, matched by type and <see cref="VisualNode.Key"/>. Fields set by
/// fluent methods are therefore parameters, set again on each render, and the state is what survives.
/// </remarks>
public abstract class Component : VisualNode
{
    internal VisualNode? _child;
    internal bool _dirty;

    public override object? NativeObject => _child?.NativeObject;

    /// <summary>The nodes to show; null shows nothing.</summary>
    public abstract VisualNode? Render();

    /// <summary>Called once, after the first render is mounted.</summary>
    protected virtual void OnMounted() { }

    internal void RaiseMounted() => OnMounted();

    /// <summary>Called once, before the component and its controls are removed.</summary>
    protected virtual void OnWillUnmount() { }

    internal void RaiseWillUnmount() => OnWillUnmount();

    /// <summary>Called when a render of the parent gives this component new parameters, before it renders again.</summary>
    protected virtual void OnParametersChanged() { }

    internal void RaiseParametersChanged() => OnParametersChanged();

    /// <summary>Renders the component again (with the next batch of renders).</summary>
    protected void Invalidate()
    {
        if (_mounted)
            _root?.Schedule(this);
    }

    /// <summary>Takes over what survives a render from the instance this one replaces: the state.</summary>
    protected internal virtual void TakeStateFrom(Component previous) { }
}

/// <summary>A component with state.</summary>
/// <typeparam name="TState">The state: a class whose properties the component reads in <see cref="Component.Render"/>
/// and changes with <see cref="SetState(Action{TState})"/>.</typeparam>
public abstract class Component<TState> : Component where TState : class, new()
{
    private TState? _state;

    /// <summary>The state.</summary>
    public TState State => _state ??= new TState();

    /// <summary>Changes the state and renders the component again.</summary>
    protected void SetState(Action<TState> change)
    {
        change(State);
        Invalidate();
    }

    /// <summary>Replaces the state and renders the component again.</summary>
    protected void SetState(TState state)
    {
        _state = state;
        Invalidate();
    }

    protected internal override void TakeStateFrom(Component previous)
    {
        if (previous is Component<TState> typed)
            _state = typed._state;
    }
}

/// <summary>A component with state and properties given by its parent.</summary>
/// <typeparam name="TState">The state.</typeparam>
/// <typeparam name="TProps">The properties, set by the parent on each of its renders.</typeparam>
public abstract class Component<TState, TProps> : Component<TState>
    where TState : class, new()
    where TProps : class, new()
{
    private TProps? _props;

    /// <summary>The properties the parent gave: <c>new Details { Props = { Id = 3 } }</c>.</summary>
    public TProps Props
    {
        get => _props ??= new TProps();
        set => _props = value;
    }
}
