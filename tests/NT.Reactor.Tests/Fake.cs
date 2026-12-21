using NT.Reactor;

namespace NT.Reactor.Tests;

/// <summary>A native control for the tests: a type name, properties, children and one event.</summary>
public sealed class FakeControl(string type)
{
    public static int Created;
    public string Type { get; } = type;
    public Dictionary<string, object?> Props { get; } = [];
    public List<FakeControl> Children { get; } = [];
    public FakeControl? Parent { get; set; }
    public bool Disposed { get; set; }
    public List<string> Log { get; } = [];
    public event EventHandler? Click;
    public int ClickSubscribers => Click?.GetInvocationList().Length ?? 0;
    public void RaiseClick() => Click?.Invoke(this, EventArgs.Empty);
    public override string ToString() => $"{Type}({string.Join(",", Props.Select(p => $"{p.Key}={p.Value}"))})[{string.Join(" ", Children)}]";
}

public static class FakeKeys
{
    public static readonly PropertyKey<FakeControl, string?> Text = new("Text", c => c.Props.GetValueOrDefault("Text") as string,
        (c, v) => { c.Props["Text"] = v; c.Log.Add($"set Text={v}"); }, c => { c.Props.Remove("Text"); c.Log.Add("reset Text"); });

    public static readonly PropertyKey<FakeControl, int> Cell = new("Cell", null,
        (c, v) => c.Props["Cell"] = c.Parent is null ? throw new InvalidOperationException("not attached") : v,
        c => c.Props.Remove("Cell"), appliesAfterAttach: true);

    public static readonly EventKey<FakeControl, EventHandler> Click = new("Click", (c, h) => c.Click += h, (c, h) => c.Click -= h,
        (c, sink) => (_, _) => ((Action?)sink.Handler)?.Invoke());

    public static readonly ChildSlot Children = new FakeSlot();

    private sealed class FakeSlot() : ChildSlot("Children")
    {
        public override void Insert(object parent, int index, object child)
        {
            var p = (FakeControl)parent; var c = (FakeControl)child;
            p.Children.Insert(index, c); c.Parent = p; p.Log.Add($"insert {c.Type}@{index}");
        }
        public override void Remove(object parent, int index, object child)
        {
            var p = (FakeControl)parent; var c = (FakeControl)child;
            if (!ReferenceEquals(p.Children[index], c)) throw new InvalidOperationException($"index {index} is not {c.Type}");
            p.Children.RemoveAt(index); c.Parent = null; p.Log.Add($"remove {c.Type}@{index}");
        }
    }
}

public sealed class F(string type) : ElementNode
{
    protected override object CreateNative() { FakeControl.Created++; return new FakeControl(type); }
    protected override ChildSlot? GetDefaultSlot(object native) => FakeKeys.Children;
    protected override void DisposeNative(object native) => ((FakeControl)native).Disposed = true;
    protected override bool CanUpdate(VisualNode previous) => base.CanUpdate(previous) && ((F)previous).Type == Type;
    public string Type { get; } = type;
    public F Text(string? v) { SetProperty(FakeKeys.Text, v); return this; }
    public F Cell(int v) { SetProperty(FakeKeys.Cell, v); return this; }
    public F OnClick(Action a) { SetHandler(FakeKeys.Click, a); return this; }
    public F Kids(params VisualNode?[] c) { AddChildren(null, c); return this; }
}

/// <summary>A root whose posts run when <see cref="Pump"/> is called.</summary>
public sealed class TestHost
{
    private readonly Queue<Action> _queue = new();
    public FakeControl? Content;
    public ReactorRoot Root { get; }
    public TestHost() => Root = new ReactorRoot(_queue.Enqueue, n => Content = (FakeControl?)n);
    public void Pump() { while (_queue.Count > 0) _queue.Dequeue()(); }
}
