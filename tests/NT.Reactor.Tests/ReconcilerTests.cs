using NT.Reactor;
using Xunit;

namespace NT.Reactor.Tests;

public class ReconcilerTests
{
    static F N(string t) => new(t);

    [Fact]
    public void MountsTree()
    {
        var h = new TestHost();
        h.Root.Render(N("Panel").Kids(N("Label").Text("a"), N("Button").Text("b")));
        Assert.Equal("Panel()[Label(Text=a)[] Button(Text=b)[]]", h.Content!.ToString());
    }

    [Fact]
    public void UpdatesOnlyChangedPropertiesAndResetsRemovedOnes()
    {
        var h = new TestHost();
        h.Root.Render(N("Panel").Kids(N("Label").Text("a"), N("Button").Text("b")));
        var label = h.Content!.Children[0]; var button = h.Content.Children[1];
        h.Root.Render(N("Panel").Kids(N("Label").Text("a2"), N("Button")));
        Assert.Same(label, h.Content.Children[0]);
        Assert.Same(button, h.Content.Children[1]);
        Assert.Equal(["set Text=a", "set Text=a2"], label.Log);
        Assert.Equal(["set Text=b", "reset Text"], button.Log);
    }

    [Fact]
    public void SkipsSetWhenNativeAlreadyHasValue()
    {
        var h = new TestHost();
        h.Root.Render(N("Entry").Text("a"));
        h.Content!.Props["Text"] = "typed"; // the user typed
        h.Root.Render(N("Entry").Text("typed"));
        Assert.Equal(["set Text=a"], h.Content.Log);
    }

    [Fact]
    public void EventsArePointedAtTheNewestHandlerWithoutResubscribing()
    {
        var h = new TestHost();
        var calls = new List<int>();
        h.Root.Render(N("Button").OnClick(() => calls.Add(1)));
        var b = h.Content!;
        h.Root.Render(N("Button").OnClick(() => calls.Add(2)));
        Assert.Equal(1, b.ClickSubscribers);
        b.RaiseClick();
        Assert.Equal([2], calls);
        h.Root.Render(N("Button"));
        Assert.Equal(0, b.ClickSubscribers);
    }

    [Fact]
    public void KeyedChildrenKeepTheirControlsWhenReordered()
    {
        var h = new TestHost();
        h.Root.Render(N("List").Kids(N("I").Text("1").WithKey(1), N("I").Text("2").WithKey(2), N("I").Text("3").WithKey(3)));
        var c = h.Content!.Children.ToArray();
        h.Root.Render(N("List").Kids(N("I").Text("3").WithKey(3), N("I").Text("1").WithKey(1), N("I").Text("4").WithKey(4)));
        Assert.Equal("List()[I(Text=3)[] I(Text=1)[] I(Text=4)[]]", h.Content.ToString());
        Assert.Same(c[2], h.Content.Children[0]);
        Assert.Same(c[0], h.Content.Children[1]);
        Assert.True(c[1].Disposed);
    }

    [Fact]
    public void ChangedTypeReplacesControlInPlace()
    {
        var h = new TestHost();
        h.Root.Render(N("Panel").Kids(N("A"), N("B"), N("C")));
        h.Root.Render(N("Panel").Kids(N("A"), N("X"), N("C")));
        Assert.Equal("Panel()[A()[] X()[] C()[]]", h.Content!.ToString());
    }

    [Fact]
    public void NullChildrenAreSkipped()
    {
        var h = new TestHost();
        bool show = false;
        VisualNode Tree() => N("Panel").Kids(N("A"), show ? N("B") : null, N("C"));
        h.Root.Render(Tree());
        show = true;
        h.Root.Render(Tree());
        Assert.Equal("Panel()[A()[] B()[] C()[]]", h.Content!.ToString());
        show = false;
        h.Root.Render(Tree());
        Assert.Equal("Panel()[A()[] C()[]]", h.Content.ToString());
    }

    [Fact]
    public void AfterAttachPropertiesWaitForTheParent()
    {
        var h = new TestHost();
        h.Root.Render(N("Grid").Kids(N("A").Cell(2)));
        Assert.Equal(2, h.Content!.Children[0].Props["Cell"]);
        h.Root.Render(N("Grid").Kids(N("A").Cell(3), N("B").Cell(1)));
        Assert.Equal(3, h.Content.Children[0].Props["Cell"]);
        Assert.Equal(1, h.Content.Children[1].Props["Cell"]);
    }

    [Fact]
    public void RandomListEditsMatchTheExpectedOrder()
    {
        var rng = new Random(42);
        var h = new TestHost();
        var items = Enumerable.Range(0, 10).ToList();
        int next = 10;
        for (int round = 0; round < 300; round++)
        {
            h.Root.Render(N("List").Kids(items.Select(i => (VisualNode?)N("I").Text(i.ToString()).WithKey(i)).ToArray()));
            Assert.Equal(items.Select(i => i.ToString()), h.Content!.Children.Select(c => (string)c.Props["Text"]!));
            switch (rng.Next(4))
            {
                case 0: items.Insert(rng.Next(items.Count + 1), next++); break;
                case 1: if (items.Count > 0) items.RemoveAt(rng.Next(items.Count)); break;
                case 2: items = items.OrderBy(_ => rng.Next()).ToList(); break;
                case 3: if (items.Count > 1) { int a = rng.Next(items.Count); var x = items[a]; items.RemoveAt(a); items.Insert(rng.Next(items.Count + 1), x); } break;
            }
        }
    }
}
