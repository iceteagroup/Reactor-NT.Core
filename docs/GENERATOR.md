# reactor-gen

`tools/reactor-gen` writes the generated half of each stack adapter: a `PropertyKey` and fluent method for every
settable property, an `EventKey` and `On...` method for every event, the attached properties, and a factory on
`ReactorComponent` for every control that can be created with `new()`.

It reads the stack's **published package** with `MetadataLoadContext`, so it never loads or runs the stack, and the
adapters never need the stack's own build.

## Running it

Each adapter has a script that restores the adapter (so the package is in the NuGet cache) and runs the generator on
the package's lib folder:

```
WPF-NT/src/Reactor/generate.sh
WinForms-NT/src/Reactor/generate.sh
MAUI-NT/src/Reactor/generate.sh
```

The scripts use the stack's `src/Reactor/core` submodule, or `NT_REACTOR=<folder>`. Run the
script after moving the adapter to a new package version, and commit the `Generated` folder.

Direct use:

```
dotnet run --project tools/reactor-gen -- --stack wpf|winforms|maui --lib <package lib folder> [--lib <more>] --out <folder>
```

## What gets generated

- Types: public, non-abstract types deriving from the stack's element base (`UIElement`, `Control`/`ToolStripItem`,
  `Element`) in the stack's assemblies and namespaces. Each gets one `{Type}Reactor` static class holding its keys
  and extension methods, constrained `where T : {Type}, new()` so they work on nodes of derived types too.
- Properties: public, settable, not hidden from the editor (`[EditorBrowsable(Never)]`, `[Browsable(false)]` on
  WinForms), not obsolete-as-error, and not already declared by a base type that was generated. Names that would
  clash with child slots or the factories are left out, as are properties whose type is a child control (these go
  through slots instead).
- Dependency and bindable properties are set and cleared through the property system (`SetValue`/`ClearValue`). CLR
  properties are reset, in order, through a public `Reset{Name}()` method, a `[DefaultValue]` literal, the
  `TypeDescriptor` property descriptor at run time, and finally the value on a fresh instance.
- Events: every public event whose delegate takes `(object sender, TArgs e)`. Handlers are given the typed control and
  the event args.

## Controls outside the stack

`reactor-gen` covers the stack's own controls. For an application's or a third-party library's controls, the source
generator in `src/NT.Reactor.Generator` writes the same members at compile time from
`[assembly: ReactorWrapper(typeof(...))]`, following the same rules. It finds the stack from the adapter the project
references, and leaves members that a stack base class already has to the adapter's generated methods. See
docs/REACTOR.md in each stack repository.
