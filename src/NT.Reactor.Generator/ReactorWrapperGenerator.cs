// Licensed under the MIT license. See LICENSE in the repository root.
//
// The NT Reactor source generator. For every [assembly: ReactorWrapper(typeof(X))] it writes, into the assembly's root
// namespace, the same members tools/reactor-gen writes for the stack's own controls:
//
//   - a property key and a fluent setter per public settable property:   Gauge().Value(42)
//   - an event key and two handlers per public event:                    .OnValueChanged(g => ...), ((g, e) => ...)
//   - a factory per creatable control, in ReactorWrappers:               Gauge()
//
// The stack comes from the adapter the project references (WpfKeys, WinFormsKeys or MauiKeys). Members a stack type
// already has are left to the adapter's generated methods; members of another wrapped type are left to its class.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace NT.Reactor.Generator;

[Generator(LanguageNames.CSharp)]
public sealed class ReactorWrapperGenerator : IIncrementalGenerator
{
    private const string AttributeName = "NT.Reactor.ReactorWrapperAttribute";

    private static readonly DiagnosticDescriptor NoAdapter = new(
        "NTR001", "No NT Reactor adapter", "[ReactorWrapper] needs a reference to an NT Reactor adapter (WinForms NT, WPF NT or MAUI NT)",
        "NT.Reactor", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NotAnElement = new(
        "NTR002", "Not a control of the stack", "{0} is not a {1} control: it cannot be wrapped",
        "NT.Reactor", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NotCreatable = new(
        "NTR003", "Control cannot be created", "{0} is sealed and has no public parameterless constructor: nodes create their control with new()",
        "NT.Reactor", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly string[] Reserved =
    [
        "Key", "WithKey", "SetProperty", "TryGetProperty", "SetHandler", "AddChildren", "GetChildren", "NativeObject",
        "IsMounted", "Root", "Children", "Equals", "GetHashCode", "GetType", "ToString", "Set",
    ];

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var rootNamespace = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            options.GlobalOptions.TryGetValue("build_property.RootNamespace", out string? value) && !string.IsNullOrWhiteSpace(value) ? value : null);
        var input = context.CompilationProvider.Combine(rootNamespace);
        context.RegisterSourceOutput(input, static (spc, pair) => Execute(spc, pair.Left, pair.Right));
    }

    private static void Execute(SourceProductionContext context, Compilation compilation, string? rootNamespace)
    {
        var requests = new List<(INamedTypeSymbol Type, Location? Location)>();
        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != AttributeName)
                continue;
            if (attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is INamedTypeSymbol type)
                requests.Add((type, attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()));
        }
        if (requests.Count == 0)
            return;

        var stack = Stack.Find(compilation);
        if (stack is null)
        {
            context.ReportDiagnostic(Diagnostic.Create(NoAdapter, requests[0].Location));
            return;
        }

        string ns = Identifier(rootNamespace ?? compilation.AssemblyName ?? "Generated");
        var wrapped = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var valid = new List<INamedTypeSymbol>();
        foreach (var (type, location) in requests)
        {
            if (!stack.IsElement(type))
            {
                context.ReportDiagnostic(Diagnostic.Create(NotAnElement, location, type.ToDisplayString(), stack.Product));
                continue;
            }
            if (type.IsSealed && !HasDefaultConstructor(type))
            {
                context.ReportDiagnostic(Diagnostic.Create(NotCreatable, location, type.ToDisplayString()));
                continue;
            }
            if (wrapped.Add(type))
                valid.Add(type);
        }
        if (valid.Count == 0)
            return;

        var classNames = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
        foreach (var group in valid.GroupBy(t => t.Name))
        {
            foreach (var type in group)
                classNames[type] = group.Count() == 1 ? type.Name : Identifier(type.ToDisplayString()).Replace(".", "");
        }

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated>");
        sb.AppendLine($"//   Generated by the NT Reactor source generator for the [ReactorWrapper] controls of this assembly ({stack.Product}).");
        sb.AppendLine("// </auto-generated>");
        sb.AppendLine();
        sb.AppendLine("#nullable disable");
        sb.AppendLine("#pragma warning disable CS0618, CS0612, CS0108, CS1591");
        sb.AppendLine();
        sb.AppendLine($"global using static {ns}.ReactorWrappers;");
        sb.AppendLine();
        sb.AppendLine($"namespace {ns}");
        sb.AppendLine("{");

        foreach (var type in valid)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            EmitType(sb, stack, type, classNames[type], wrapped, compilation);
        }

        string access = valid.All(t => IsPublic(t)) ? "public" : "internal";
        sb.AppendLine();
        sb.AppendLine("    /// <summary>The factories of this assembly's [ReactorWrapper] controls (generated).</summary>");
        sb.AppendLine($"    {access} static partial class ReactorWrappers");
        sb.AppendLine("    {");
        foreach (var type in valid.Where(t => !t.IsAbstract && HasDefaultConstructor(t)))
        {
            string decl = TypeName(type);
            string factoryAccess = IsPublic(type) ? "public" : "internal";
            sb.AppendLine($"        /// <summary>A node for a new <see cref=\"{Cref(type)}\"/>.</summary>");
            sb.AppendLine($"        {factoryAccess} static {stack.Node}<{decl}> {classNames[type]}() => new();");
            sb.AppendLine();
        }
        sb.AppendLine("    }");
        sb.AppendLine("}");
        context.AddSource("ReactorWrappers.g.cs", sb.ToString());
    }

    private static void EmitType(StringBuilder sb, Stack stack, INamedTypeSymbol type, string className, HashSet<INamedTypeSymbol> wrapped, Compilation compilation)
    {
        string decl = TypeName(type);
        bool creatable = !type.IsAbstract && HasDefaultConstructor(type);
        if (type.IsSealed && !creatable)
            return;
        string generic = type.IsSealed ? "" : "<T>";
        string self = type.IsSealed ? $"{stack.Node}<{decl}>" : $"{stack.Node}<T>";
        string constraint = type.IsSealed ? "" : $" where T : {decl}, new()";
        string selfType = type.IsSealed ? decl : "T";
        string access = IsPublic(type) ? "public" : "internal";

        // The types whose members this class covers: the wrapped type and its bases, up to the first type of the stack
        // or another wrapped type, which have methods of their own.
        var covered = new List<INamedTypeSymbol>();
        INamedTypeSymbol? stop = null;
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (stack.IsStackType(t) || (!SymbolEqualityComparer.Default.Equals(t, type) && wrapped.Contains(t)) || t.SpecialType == SpecialType.System_Object)
            {
                stop = t;
                break;
            }
            covered.Add(t);
        }

        var keys = new StringBuilder();
        var body = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var owner in covered)
        {
            foreach (var property in owner.GetMembers().OfType<IPropertySymbol>().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                if (property.IsStatic || property.IsIndexer || property.DeclaredAccessibility != Accessibility.Public || !char.IsUpper(property.Name[0]))
                    continue;
                if (Hidden(property) || Reserved.Contains(property.Name) || stack.SkippedProperties.Contains(property.Name) || !seen.Add(property.Name))
                    continue;
                if (property.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false })
                    continue;
                ITypeSymbol pt = property.Type;
                if (pt.TypeKind is TypeKind.Delegate or TypeKind.Pointer || pt.IsRefLikeType || property.RefKind != RefKind.None || stack.IsChild(pt))
                    continue;
                if (!IsAccessible(pt, compilation))
                    continue;
                if (BaseHasMember(stop, property.Name))
                    continue;

                string valueType = TypeName(pt);
                string keyName = $"s_{property.Name}Property";
                var backing = stack.PropertyField is null ? null : owner.GetMembers(property.Name + "Property").OfType<IFieldSymbol>()
                    .FirstOrDefault(f => f.IsStatic && f.DeclaredAccessibility == Accessibility.Public && SymbolEqualityComparer.Default.Equals(f.Type, stack.PropertyField));
                if (backing is not null)
                    keys.AppendLine($"        internal static readonly global::NT.Reactor.PropertyKey {keyName} = {stack.Keys}.Property<{decl}, {valueType}>({TypeName(owner)}.{backing.Name}, \"{property.Name}\");");
                else
                {
                    string getter = property.GetMethod is { DeclaredAccessibility: Accessibility.Public } ? $"static c => c.{property.Name}" : "null";
                    keys.AppendLine($"        internal static readonly global::NT.Reactor.PropertyKey {keyName} = {stack.Keys}.Clr<{decl}, {valueType}>(\"{property.Name}\", {getter}, static (c, v) => c.{property.Name} = v, {ResetExpression(owner, property)});");
                }
                string defaultValue = pt.SpecialType == SpecialType.System_Boolean ? " = true" : "";
                body.AppendLine($"        /// <summary>Sets <see cref=\"{Cref(owner)}.{property.Name}\"/>.</summary>");
                body.AppendLine($"        {access} static {self} {property.Name}{generic}(this {self} node, {valueType} value{defaultValue}){constraint}");
                body.AppendLine($"        {{ node.SetProperty({keyName}, value); return node; }}");
                body.AppendLine();
            }

            foreach (var ev in owner.GetMembers().OfType<IEventSymbol>().OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                if (ev.IsStatic || ev.DeclaredAccessibility != Accessibility.Public || Hidden(ev) || Reserved.Contains("On" + ev.Name) || !seen.Add("On" + ev.Name))
                    continue;
                if (ev.Type is not INamedTypeSymbol { DelegateInvokeMethod: { } invoke } handlerType || !IsAccessible(handlerType, compilation))
                    continue;
                if (!invoke.ReturnsVoid || invoke.Parameters.Length != 2 || invoke.Parameters[0].Type.SpecialType != SpecialType.System_Object
                    || invoke.Parameters.Any(p => p.RefKind != RefKind.None) || !IsAccessible(invoke.Parameters[1].Type, compilation))
                    continue;
                if (BaseHasMember(stop, ev.Name))
                    continue;
                string argsType = TypeName(invoke.Parameters[1].Type);
                string handler = TypeName(handlerType);
                string keyName = $"s_{ev.Name}Event";
                string action = $"global::System.Action<{decl}, {argsType}>";
                keys.AppendLine($"        internal static readonly global::NT.Reactor.EventKey {keyName} = new global::NT.Reactor.EventKey<{decl}, {handler}>(\"{ev.Name}\", static (c, h) => c.{ev.Name} += h, static (c, h) => c.{ev.Name} -= h, static (c, sink) => (_, e) => (({action})sink.Handler)?.Invoke(c, e));");
                body.AppendLine($"        /// <summary>Handles <see cref=\"{Cref(owner)}.{ev.Name}\"/>.</summary>");
                body.AppendLine($"        {access} static {self} On{ev.Name}{generic}(this {self} node, global::System.Action<{selfType}> handler){constraint}");
                body.AppendLine($"        {{ node.SetHandler({keyName}, ({action})((c, _) => handler(({selfType})c))); return node; }}");
                body.AppendLine();
                body.AppendLine($"        /// <summary>Handles <see cref=\"{Cref(owner)}.{ev.Name}\"/>.</summary>");
                body.AppendLine($"        {access} static {self} On{ev.Name}{generic}(this {self} node, global::System.Action<{selfType}, {argsType}> handler){constraint}");
                body.AppendLine($"        {{ node.SetHandler({keyName}, ({action})((c, e) => handler(({selfType})c, e))); return node; }}");
                body.AppendLine();
            }
        }

        if (body.Length == 0)
            return;
        sb.AppendLine($"    /// <summary>NT Reactor methods of <see cref=\"{Cref(type)}\"/> (generated).</summary>");
        sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"    {access} static class {className}Reactor");
        sb.AppendLine("    {");
        sb.Append(keys);
        sb.AppendLine();
        sb.AppendLine(body.ToString().TrimEnd());
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    // A member that the stopping type (a stack type or another wrapped type) or one of its bases already has: its own
    // generated method applies, and a second one would be ambiguous.
    private static bool BaseHasMember(INamedTypeSymbol? stop, string name)
    {
        for (var t = stop; t is not null; t = t.BaseType)
        {
            if (t.GetMembers(name).Any(m => !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && !Hidden(m)))
                return true;
        }
        return false;
    }

    // A CLR property's reset, without reflection at run time where possible: a public Reset{Name}() method, else a
    // constant [DefaultValue]; null leaves it to the adapter (TypeDescriptor, then the value of a new instance).
    private static string ResetExpression(INamedTypeSymbol owner, IPropertySymbol property)
    {
        for (var t = owner; t is not null; t = t.BaseType)
        {
            if (t.GetMembers("Reset" + property.Name).OfType<IMethodSymbol>().Any(m => !m.IsStatic && m.Parameters.Length == 0 && m.DeclaredAccessibility == Accessibility.Public))
                return $"static c => c.Reset{property.Name}()";
        }
        var attribute = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DefaultValueAttribute");
        if (attribute is not null && attribute.ConstructorArguments.Length == 1 && Literal(property.Type, attribute.ConstructorArguments[0]) is { } literal)
            return $"static c => c.{property.Name} = {literal}";
        return "null";
    }

    private static string? Literal(ITypeSymbol type, TypedConstant argument)
    {
        if (argument.Kind == TypedConstantKind.Array)
            return null;
        object? value = argument.Value;
        if (value is null)
            return type.IsValueType ? null : "null";
        if (type.TypeKind == TypeKind.Enum)
            return value is int or long or short or byte or uint or ulong or ushort or sbyte ? $"({TypeName(type)})({Convert.ToString(value, CultureInfo.InvariantCulture)})" : null;
        return (type.SpecialType, value) switch
        {
            (SpecialType.System_Boolean, bool b) => b ? "true" : "false",
            (SpecialType.System_String, string s) => SymbolDisplay.FormatLiteral(s, quote: true),
            (SpecialType.System_Int32, int i) => i.ToString(CultureInfo.InvariantCulture),
            (SpecialType.System_Int64, long l) => l.ToString(CultureInfo.InvariantCulture) + "L",
            (SpecialType.System_Double, double d) when !double.IsNaN(d) && !double.IsInfinity(d) => d.ToString("R", CultureInfo.InvariantCulture) + "d",
            (SpecialType.System_Single, float f) when !float.IsNaN(f) && !float.IsInfinity(f) => f.ToString("R", CultureInfo.InvariantCulture) + "f",
            (SpecialType.System_Char, char c) => SymbolDisplay.FormatLiteral(c, quote: true),
            _ => null,
        };
    }

    private static bool Hidden(ISymbol symbol)
    {
        foreach (var a in symbol.GetAttributes())
        {
            string? name = a.AttributeClass?.ToDisplayString();
            if (name == "System.ObsoleteAttribute")
                return true;
            if (name == "System.ComponentModel.EditorBrowsableAttribute" && a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is int state && state == 1 /* Never */)
                return true;
        }
        return false;
    }

    private static bool HasDefaultConstructor(INamedTypeSymbol type)
        => type.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);

    private static bool IsPublic(ITypeSymbol type)
    {
        for (ISymbol? s = type; s is ITypeSymbol; s = s.ContainingType)
        {
            if (s.DeclaredAccessibility != Accessibility.Public)
                return false;
        }
        return true;
    }

    private static bool IsAccessible(ITypeSymbol type, Compilation compilation) => compilation.IsSymbolAccessibleWithin(type, compilation.Assembly);

    private static string TypeName(ITypeSymbol type)
        => type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    private static string Cref(ITypeSymbol type) => TypeName(type).Replace('<', '{').Replace('>', '}');

    private static string Identifier(string name)
    {
        var parts = name.Split('.').Select(p =>
        {
            var chars = p.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
            string s = new(chars);
            return s.Length == 0 || char.IsDigit(s[0]) ? "_" + s : s;
        });
        return string.Join(".", parts);
    }

    private sealed class Stack
    {
        public string Product = "";
        public string Keys = "";
        public string Node = "";
        public INamedTypeSymbol[] ElementBases = [];
        public INamedTypeSymbol[] ChildBases = [];
        public INamedTypeSymbol? PropertyField;
        public string[] Assemblies = [];
        public string[] SkippedProperties = [];

        public bool IsElement(ITypeSymbol type) => ElementBases.Any(b => DerivesFrom(type, b));

        public bool IsChild(ITypeSymbol type) => ChildBases.Any(b => DerivesFrom(type, b));

        public bool IsStackType(INamedTypeSymbol type) => Assemblies.Contains(type.ContainingAssembly?.Name);

        private static bool DerivesFrom(ITypeSymbol type, INamedTypeSymbol @base)
        {
            for (ITypeSymbol? t = type; t is not null; t = t.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(t, @base))
                    return true;
            }
            return false;
        }

        public static Stack? Find(Compilation compilation)
        {
            INamedTypeSymbol? Get(string name) => compilation.GetTypeByMetadataName(name);
            if (Get("System.Windows.Controls.Reactor.WpfKeys") is not null && Get("System.Windows.UIElement") is { } uiElement)
            {
                return new Stack
                {
                    Product = "WPF NT", Keys = "global::System.Windows.Controls.Reactor.WpfKeys", Node = "global::System.Windows.Controls.Reactor.Node",
                    ElementBases = [uiElement], ChildBases = [uiElement], PropertyField = Get("System.Windows.DependencyProperty"),
                    Assemblies = ["PresentationFramework", "PresentationCore", "WindowsBase", "WpfNt.Modern"],
                };
            }
            if (Get("System.Windows.Forms.Reactor.WinFormsKeys") is not null && Get("System.Windows.Forms.Control") is { } control)
            {
                var bases = new[] { control, Get("System.Windows.Forms.ToolStripItem") }.Where(b => b is not null).Cast<INamedTypeSymbol>().ToArray();
                return new Stack
                {
                    Product = "WinForms NT", Keys = "global::System.Windows.Forms.Reactor.WinFormsKeys", Node = "global::System.Windows.Forms.Reactor.Node",
                    ElementBases = bases, ChildBases = bases, Assemblies = ["System.Windows.Forms", "System.Windows.Forms.Primitives"],
                    SkippedProperties = ["Site", "Capture", "BindingContext", "WindowTarget", "IsAccessible", "Owner", "OwnerItem"],
                };
            }
            if (Get("MauiNt.Reactor.MauiKeys") is not null && Get("Microsoft.Maui.Controls.Element") is { } element)
            {
                return new Stack
                {
                    Product = "MAUI NT", Keys = "global::MauiNt.Reactor.MauiKeys", Node = "global::MauiNt.Reactor.Node",
                    ElementBases = [element], ChildBases = Get("Microsoft.Maui.Controls.VisualElement") is { } ve ? [ve] : [],
                    PropertyField = Get("Microsoft.Maui.Controls.BindableProperty"),
                    Assemblies = ["Microsoft.Maui.Controls", "Microsoft.Maui", "MauiNt.Modern"],
                    SkippedProperties = ["Parent", "RealParent"],
                };
            }
            return null;
        }
    }
}
