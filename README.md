<p align="center">
<a href="https://github.com/iceteagroup/Reactor-NT.Core#what-is-here"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/banner/banner-dark.svg"><img src="docs/images/banner/banner-light.svg" alt="Reactor-NT.Core: UI as C# components. One core for WinForms NT, WPF NT and MAUI NT." width="100%"></picture></a>
<br>
<a href="https://github.com/iceteagroup/WinForms-NT/blob/main/docs/REACTOR.md"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/banner/winforms-dark.svg"><img src="docs/images/banner/winforms-light.svg" alt="WinForms NT" width="33.33%"></picture></a><a href="https://github.com/iceteagroup/WPF-NT/blob/main/docs/REACTOR.md"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/banner/wpf-dark.svg"><img src="docs/images/banner/wpf-light.svg" alt="WPF NT" width="33.33%"></picture></a><a href="https://github.com/iceteagroup/MAUI-NT/blob/main/docs/REACTOR.md"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/banner/maui-dark.svg"><img src="docs/images/banner/maui-light.svg" alt="MAUI NT" width="33.33%"></picture></a>
</p>

# Reactor-NT.Core

NT Reactor lets you write a user interface as C# components with state. A component's `Render()` returns a tree of
nodes, and a reconciler turns that tree into real controls, updating only what changed when the state changes.

This repository holds the framework-neutral core. It is not published as a package of its own. Each stack repository
has it as a git submodule at `src/Reactor/core`, and the stack's adapter package carries `NT.Reactor.dll`, the same way
the PDF viewers carry PdfViewer-NT.Core:

| Package | Stack | Repository |
|---|---|---|
| `IceTeaGroup.WinForms-NT.Reactor` | WinForms NT | iceteagroup/WinForms-NT, `src/Reactor` |
| `IceTeaGroup.WPF-NT.Reactor` | WPF NT | iceteagroup/WPF-NT, `src/Reactor` |
| `IceTeaGroup.MAUI-NT.Reactor` | MAUI NT | iceteagroup/MAUI-NT, `src/Reactor` |

An application references only its stack's adapter package.

```csharp
using System.Windows.Controls.Reactor;   // WPF NT; System.Windows.Forms.Reactor or MauiNt.Reactor for the others

sealed class Counter : ReactorComponent<Counter.Model>
{
    public sealed class Model { public int Count; }

    public override VisualNode Render() =>
        StackPanel().Children(
            TextBlock().Text($"Clicked {State.Count} times"),
            Button().Content("Click me").OnClick(_ => SetState(s => s.Count++)));
}
```

## What is here

- `src/NT.Reactor`: nodes, components with state and props, property, event and child-slot keys, the keyed-children
  reconciler, batched renders (`ReactorRoot`) and hot reload (a `MetadataUpdateHandler` that re-renders every root).
- `src/NT.Reactor.Generator`: the source generator for `[assembly: ReactorWrapper(typeof(...))]`, which writes the same
  node methods for an application's own or third-party controls. The adapter packages carry it under
  `analyzers/dotnet/cs`.
- `tests/NT.Reactor.Tests`: the reconciler and component tests, run against fake controls.
- `tools/reactor-gen`: the generator that writes each adapter's property and event keys, fluent methods and factories
  from the public API of the stack's published package. See [docs/GENERATOR.md](docs/GENERATOR.md).

## Building

```
dotnet test tests/NT.Reactor.Tests
```

The stack adapters build this repository from their `src/Reactor/core` submodule
(`git submodule update --init src/Reactor/core`). To move a stack to a newer core, update the submodule there and
commit it.

## License

MIT. NT Reactor is an original implementation: it contains no code from MauiReactor, Comet or Microsoft.UI.Reactor.
