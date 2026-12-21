// Licensed under the MIT license. See LICENSE in the repository root.

namespace NT.Reactor;

/// <summary>
/// Asks the NT Reactor source generator for the node methods of a control that is not part of the stack: an
/// application's own control or a third-party one. <c>[assembly: ReactorWrapper(typeof(Gauge))]</c> gives a
/// <c>Gauge()</c> factory, a fluent setter per settable property (<c>.Value(42)</c>) and handlers per event
/// (<c>.OnValueChanged(g => ...)</c>), the same members the stack's own controls have.
/// </summary>
/// <remarks>
/// The generated code goes into the assembly's root namespace: the members are in a <c>{Type}Reactor</c> class and the
/// factories in <c>ReactorWrappers</c>, which a global <c>using static</c> brings into every file of the assembly.
/// Another assembly uses them with <c>using static {RootNamespace}.ReactorWrappers;</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class ReactorWrapperAttribute(Type type) : Attribute
{
    /// <summary>The control to wrap.</summary>
    public Type Type { get; } = type;
}
