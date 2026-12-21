using NT.Reactor;
using Xunit;

namespace NT.Reactor.Tests;

public class CounterState { public int Count { get; set; } }

public class Counter : Component<CounterState>
{
    public string Label = "";
    public static Counter? Last;
    public int Mounted, Unmounted;
    public void Increment() => SetState(s => s.Count++);
    public override VisualNode? Render() { Last = this; return new F("Label").Text($"{Label}:{State.Count}"); }
    protected override void OnMounted() => Mounted++;
    protected override void OnWillUnmount() => Unmounted++;
}

public class SwitchState { public bool On { get; set; } }

public class Switcher : Component<SwitchState>
{
    public static Switcher? Last;
    public void Toggle() => SetState(s => s.On = !s.On);
    public override VisualNode? Render() { Last = this; return State.On ? new F("On") : new F("Off"); }
}

public class Nothing : Component<SwitchState>
{
    public static Nothing? Last;
    public void Toggle() => SetState(s => s.On = !s.On);
    public override VisualNode? Render() { Last = this; return State.On ? new F("Shown") : null; }
}

public class ComponentTests
{
    [Fact]
    public void SetStateRendersOnFlush()
    {
        var h = new TestHost();
        h.Root.Render(new Counter { Label = "c" });
        Assert.Equal("Label(Text=c:0)[]", h.Content!.ToString());
        var label = h.Content;
        Counter.Last!.Increment();
        Counter.Last!.Increment();
        Assert.Equal("Label(Text=c:0)[]", h.Content.ToString()); // batched until the flush
        h.Pump();
        Assert.Same(label, h.Content);
        Assert.Equal("Label(Text=c:2)[]", h.Content.ToString());
    }

    [Fact]
    public void StateSurvivesParentRenders()
    {
        var h = new TestHost();
        h.Root.Render(new F("Panel").Kids(new Counter { Label = "a" }));
        var first = Counter.Last!;
        first.Increment(); h.Pump();
        h.Root.Render(new F("Panel").Kids(new Counter { Label = "b" }));
        Assert.Equal("Panel()[Label(Text=b:1)[]]", h.Content!.ToString());
        Assert.NotSame(first, Counter.Last);
        Assert.False(first.IsMounted);
        // The old instance's SetState no longer renders; the new one does.
        Counter.Last!.Increment(); h.Pump();
        Assert.Equal("Panel()[Label(Text=b:2)[]]", h.Content.ToString());
    }

    [Fact]
    public void KeyedComponentsKeepStateWhenReordered()
    {
        var h = new TestHost();
        var counters = new Dictionary<string, Counter>();
        VisualNode Tree(params string[] keys) => new F("List").Kids(keys.Select(k => (VisualNode?)new Counter { Label = k }.WithKey(k)).ToArray());
        h.Root.Render(Tree("a", "b"));
        // Increment b: find it by rendering order
        h.Root.Render(Tree("a", "b"));
        var b = Counter.Last!; b.Increment(); h.Pump();
        h.Root.Render(Tree("b", "a"));
        Assert.Equal("List()[Label(Text=b:1)[] Label(Text=a:0)[]]", h.Content!.ToString());
    }

    [Fact]
    public void ComponentThatChangesControlTypeIsSwappedInItsParent()
    {
        var h = new TestHost();
        h.Root.Render(new F("Panel").Kids(new F("A"), new Switcher(), new F("C")));
        Switcher.Last!.Toggle(); h.Pump();
        Assert.Equal("Panel()[A()[] On()[] C()[]]", h.Content!.ToString());
        Switcher.Last!.Toggle(); h.Pump();
        Assert.Equal("Panel()[A()[] Off()[] C()[]]", h.Content.ToString());
    }

    [Fact]
    public void ComponentSwapDuringParentReconciliation()
    {
        var h = new TestHost();
        h.Root.Render(new F("Panel").Kids(new F("A"), new Switcher(), new F("C")));
        var off = h.Content!.Children[1];
        Switcher.Last!.State.On = true; // changed without a flush: the parent's render picks it up
        h.Root.Render(new F("Panel").Kids(new F("A").Text("x"), new Switcher(), new F("C")));
        Assert.Equal("Panel()[A(Text=x)[] On()[] C()[]]", h.Content.ToString());
        Assert.True(off.Disposed);
    }

    [Fact]
    public void ComponentRenderingNothingTakesNoPlace()
    {
        var h = new TestHost();
        h.Root.Render(new F("Panel").Kids(new F("A"), new Nothing(), new F("C")));
        Assert.Equal("Panel()[A()[] C()[]]", h.Content!.ToString());
        Nothing.Last!.Toggle(); h.Pump();
        Assert.Equal("Panel()[A()[] Shown()[] C()[]]", h.Content.ToString());
        h.Root.Render(new F("Panel").Kids(new F("Z"), new Nothing(), new F("C")));
        Assert.Equal("Panel()[Z()[] Shown()[] C()[]]", h.Content.ToString());
        Nothing.Last!.Toggle(); h.Pump();
        Assert.Equal("Panel()[Z()[] C()[]]", h.Content.ToString());
    }

    [Fact]
    public void LifecycleRunsOnce()
    {
        var h = new TestHost();
        h.Root.Render(new F("Panel").Kids(new Counter()));
        var c = Counter.Last!;
        Assert.Equal(1, c.Mounted);
        h.Root.Render(new F("Panel"));
        Assert.Equal(1, c.Unmounted);
    }

    [Fact]
    public void RootComponentSwapsRootControl()
    {
        var h = new TestHost();
        h.Root.Render(new Switcher());
        Assert.Equal("Off", h.Content!.Type);
        Switcher.Last!.Toggle(); h.Pump();
        Assert.Equal("On", h.Content!.Type);
    }

    [Fact]
    public void HotReloadRendersEveryComponentAndKeepsState()
    {
        var h = new TestHost();
        h.Root.Render(new F("Panel").Kids(new Counter { Label = "x" }));
        Counter.Last!.Increment(); h.Pump();
        var before = Counter.Last;
        h.Root.RenderAll(); h.Pump();
        Assert.Same(before, Counter.Last); // rendered again, same instance
        Assert.Equal("Panel()[Label(Text=x:1)[]]", h.Content!.ToString());
    }
}
