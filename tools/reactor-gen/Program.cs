// Licensed under the MIT license. See LICENSE in the repository root.
//
// reactor-gen: writes the generated part of an NT Reactor stack adapter from the stack's public API.
//
//   dotnet run --project tools/reactor-gen -- --stack wpf --lib <WPF NT lib folder> --out <adapter>/Generated
//
// For every public element type of the stack (a UIElement on WPF NT, a Control on WinForms NT, an Element on MAUI NT)
// it writes, in the adapter's namespace:
//
//   - a property key and a fluent setter per public settable property:   Button().Content("OK").IsEnabled(false)
//   - an event key and two handlers per public event:                    .OnClick(b => ...), .OnClick((b, e) => ...)
//   - a setter per attached property (WPF NT, MAUI NT):                  .GridRow(1), .DockPanelDock(Dock.Top)
//   - a factory method per creatable element, on ReactorComponent:       Button(), TextBox(), Grid()
//
// The members it surfaces follow the stacks' fluent markup generators (markup-gen): obsolete and editor-hidden members
// are left out, and an override or a "new" member gets no method when a base type already has one. Properties whose
// type is an element (Border.Child, a ContentPage's Content) are left out: children are nodes, added through the
// adapter's hand-written slot methods.

using System.Reflection;
using System.Text;

var options = ParseArgs(args);
var stack = Stack.Get(options.Stack);

var resolverPaths = new List<string>();
foreach (var lib in options.Libs)
    resolverPaths.AddRange(Directory.GetFiles(lib, "*.dll"));
resolverPaths.AddRange(Directory.GetFiles(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "*.dll")
    .Where(p => !options.Libs.Any(l => File.Exists(Path.Combine(l, Path.GetFileName(p))))));
using var context = new MetadataLoadContext(new PathAssemblyResolver(resolverPaths), "System.Private.CoreLib");

Assembly LoadStack(string name) => context.LoadFromAssemblyPath(options.Libs.Select(l => Path.Combine(l, name + ".dll")).First(File.Exists));

var scanned = stack.Assemblies.Select(LoadStack).ToList();
foreach (var lib in options.Libs)
{
    foreach (var dll in Directory.GetFiles(lib, "*.dll"))
    {
        try { context.LoadFromAssemblyPath(dll); }
        catch (Exception e) when (e is BadImageFormatException or FileLoadException) { } // native or duplicate
    }
}
Type Find(string fullName) =>
    scanned.Select(a => a.GetType(fullName)).FirstOrDefault(t => t is not null)
    ?? context.GetAssemblies().Select(a => a.GetType(fullName)).FirstOrDefault(t => t is not null)
    ?? throw new InvalidOperationException($"{fullName} not found");

Type[] elementBases = stack.ElementBases.Select(Find).ToArray();
bool IsElement(Type t) => elementBases.Any(b => b.IsAssignableFrom(t));
Type[] childBases = stack.ChildBases.Select(Find).ToArray();
// A property whose value is a child element (Border.Child, ContentPage.Content) is a slot, not a setter.
bool IsChild(Type t) => childBases.Any(b => b.IsAssignableFrom(t));
Type? fieldType = stack.PropertyFieldType is null ? null : Find(stack.PropertyFieldType);
Type? attachedTarget = stack.AttachedTargetBase is null ? null : Find(stack.AttachedTargetBase);
Type delegateType = context.CoreAssembly!.GetType("System.Delegate")!;
Type objectType = context.CoreAssembly!.GetType("System.Object")!;
Type enumerableType = context.CoreAssembly!.GetType("System.Collections.IEnumerable")!;

var types = scanned.SelectMany(a => a.GetExportedTypes())
    .Where(IsTarget)
    .OrderBy(t => t.Namespace, StringComparer.Ordinal)
    .ThenBy(t => t.FullName, StringComparer.Ordinal)
    .ToList();
var targetSet = new HashSet<Type>(types);

var classNames = new Dictionary<Type, string>();
foreach (var group in types.GroupBy(t => t.Name))
{
    foreach (var type in group)
        classNames[type] = group.Count() == 1 ? ClassName(type) : ClassName(type, qualified: true);
}

Directory.CreateDirectory(options.Out);
foreach (string old in Directory.GetFiles(options.Out, "*.g.cs"))
    File.Delete(old);

string[] reserved = ["Key", "WithKey", "SetProperty", "TryGetProperty", "SetHandler", "AddChildren", "GetChildren", "NativeObject",
    "IsMounted", "Root", "Children", "Equals", "GetHashCode", "GetType", "ToString", "Set"];

int properties = 0, events = 0, attached = 0, factories = 0;
foreach (var byNamespace in types.GroupBy(t => t.Namespace!))
{
    var sb = Header();
    foreach (var type in byNamespace)
    {
        var keys = new StringBuilder();
        var body = new StringBuilder();
        string decl = TypeName(type);
        bool creatable = HasDefaultConstructor(type);
        // A sealed type cannot be a constraint: its methods take Node<TheType>, and only when it can be created.
        if (type.IsSealed && !creatable)
            continue;
        string generic = type.IsSealed ? "" : "<T>";
        string self = type.IsSealed ? $"Node<{decl}>" : "Node<T>";
        string constraint = type.IsSealed ? "" : $" where T : {decl}, new()";
        string selfType = type.IsSealed ? decl : "T";

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                     .OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (property.GetIndexParameters().Length > 0 || !char.IsUpper(property.Name[0]) || Hidden(property) || !property.PropertyType.IsVisible || reserved.Contains(property.Name))
                continue;
            Type pt = property.PropertyType;
            if (delegateType.IsAssignableFrom(pt) || pt.IsPointer || pt.IsByRef || pt.IsByRefLike || IsChild(pt) || stack.SkippedProperties.Contains(property.Name))
                continue;
            MethodInfo? setter = property.GetSetMethod();
            if (setter is null || setter.ReturnParameter.GetRequiredCustomModifiers().Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit"))
                continue;
            if (AncestorHasMember(type, property.Name))
                continue;
            MethodInfo? getter = property.GetGetMethod();
            string valueType = TypeName(pt);
            string keyName = $"s_{property.Name}Property";
            FieldInfo? backing = fieldType is null ? null : FindBackingField(type, property.Name);
            if (backing is not null)
                keys.AppendLine($"    internal static readonly global::NT.Reactor.PropertyKey {keyName} = {stack.KeysClass}.Property<{decl}, {valueType}>({TypeName(backing.DeclaringType!)}.{backing.Name}, \"{property.Name}\");");
            else
                keys.AppendLine($"    internal static readonly global::NT.Reactor.PropertyKey {keyName} = {stack.KeysClass}.Clr<{decl}, {valueType}>(\"{property.Name}\", {(getter is null ? "null" : $"static c => c.{property.Name}")}, static (c, v) => c.{property.Name} = v, {ResetExpression(type, property)});");
            string defaultValue = pt.FullName == "System.Boolean" ? " = true" : "";
            body.AppendLine($"    /// <summary>Sets <see cref=\"{Cref(type)}.{property.Name}\"/>.</summary>");
            body.AppendLine($"    public static {self} {property.Name}{generic}(this {self} node, {valueType} value{defaultValue}){constraint}");
            body.AppendLine($"    {{ node.SetProperty({keyName}, value); return node; }}");
            body.AppendLine();
            properties++;
        }

        foreach (var ev in type.GetEvents(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                     .OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            if (Hidden(ev) || ev.EventHandlerType is not { IsVisible: true } handlerType || ev.GetAddMethod() is null || ev.GetRemoveMethod() is null)
                continue;
            if (AncestorHasMember(type, ev.Name) || reserved.Contains("On" + ev.Name))
                continue;
            ParameterInfo[] parameters = handlerType.GetMethod("Invoke")!.GetParameters();
            if (parameters.Length != 2 || parameters[0].ParameterType != objectType || !parameters[1].ParameterType.IsVisible)
                continue;
            string argsType = TypeName(parameters[1].ParameterType);
            string handler = TypeName(handlerType);
            string keyName = $"s_{ev.Name}Event";
            string action = $"global::System.Action<{decl}, {argsType}>";
            keys.AppendLine($"    internal static readonly global::NT.Reactor.EventKey {keyName} = new global::NT.Reactor.EventKey<{decl}, {handler}>(\"{ev.Name}\", static (c, h) => c.{ev.Name} += h, static (c, h) => c.{ev.Name} -= h, static (c, sink) => (_, e) => (({action}?)sink.Handler)?.Invoke(c, e));");
            body.AppendLine($"    /// <summary>Handles <see cref=\"{Cref(type)}.{ev.Name}\"/>.</summary>");
            body.AppendLine($"    public static {self} On{ev.Name}{generic}(this {self} node, global::System.Action<{selfType}> handler){constraint}");
            body.AppendLine($"    {{ node.SetHandler({keyName}, ({action})((c, _) => handler(({selfType})c))); return node; }}");
            body.AppendLine();
            body.AppendLine($"    /// <summary>Handles <see cref=\"{Cref(type)}.{ev.Name}\"/>.</summary>");
            body.AppendLine($"    public static {self} On{ev.Name}{generic}(this {self} node, global::System.Action<{selfType}, {argsType}> handler){constraint}");
            body.AppendLine($"    {{ node.SetHandler({keyName}, ({action})((c, e) => handler(({selfType})c, e))); return node; }}");
            body.AppendLine();
            events++;
        }

        if (attachedTarget is not null && fieldType is not null)
        {
            foreach (var set in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                         .Where(m => m.Name.StartsWith("Set", StringComparison.Ordinal) && m.Name.Length > 3 && m.GetParameters().Length == 2)
                         .OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                string name = set.Name[3..];
                if (Hidden(set))
                    continue;
                var ps = set.GetParameters();
                Type target = ps[0].ParameterType, value = ps[1].ParameterType;
                if (!attachedTarget.IsAssignableFrom(target) || !target.IsVisible || !value.IsVisible || value.IsByRef || value.IsPointer)
                    continue;
                if (type.GetField(name + "Property", BindingFlags.Public | BindingFlags.Static) is not { } field || field.FieldType != fieldType)
                    continue;
                string method = ClassName(type) + name;
                if (target.IsSealed || target.ContainsGenericParameters)
                    continue;
                string keyName = $"s_{name}Attached";
                keys.AppendLine($"    internal static readonly global::NT.Reactor.PropertyKey {keyName} = {stack.KeysClass}.Attached<{TypeName(value)}>({decl}.{field.Name}, \"{type.Name}.{name}\");");
                body.AppendLine($"    /// <summary>Sets the attached property <see cref=\"{Cref(type)}.{field.Name}\"/> on the node's element.</summary>");
                body.AppendLine($"    public static Node<T> {method}<T>(this Node<T> node, {TypeName(value)} value) where T : {TypeName(target)}, new()");
                body.AppendLine($"    {{ node.SetProperty({keyName}, value); return node; }}");
                body.AppendLine();
                attached++;
            }
        }

        if (body.Length == 0)
            continue;
        sb.AppendLine();
        sb.AppendLine($"/// <summary>NT Reactor methods of <see cref=\"{Cref(type)}\"/> (generated).</summary>");
        sb.AppendLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"public static class {classNames[type]}Reactor");
        sb.AppendLine("{");
        sb.Append(keys);
        sb.AppendLine();
        sb.Append(body.ToString().TrimEnd());
        sb.AppendLine();
        sb.AppendLine("}");
    }
    File.WriteAllText(Path.Combine(options.Out, byNamespace.Key + ".g.cs"), sb.ToString().Replace("\r\n", "\n"));
}

// The factories: one per creatable element, on ReactorComponent, so that a component's Render can write Button()
// (a member of the class wins over a type of the same name that a using brings in).
{
    var sb = Header();
    sb.AppendLine();
    sb.AppendLine("public abstract partial class ReactorComponent");
    sb.AppendLine("{");
    foreach (var type in types.Where(t => !t.IsAbstract && HasDefaultConstructor(t) && IsElement(t)))
    {
        string name = classNames[type];
        if (reserved.Contains(name) || stack.ReservedFactories.Contains(name))
            continue;
        sb.AppendLine($"    /// <summary>A node for a new <see cref=\"{Cref(type)}\"/>.</summary>");
        sb.AppendLine($"    public static Node<{TypeName(type)}> {name}() => new();");
        sb.AppendLine();
        factories++;
    }
    sb.AppendLine("}");
    File.WriteAllText(Path.Combine(options.Out, "ReactorComponent.Factories.g.cs"), sb.ToString().Replace("\r\n", "\n"));
}

Console.WriteLine($"{options.Stack}: {types.Count} types: {properties} properties, {events} events, {attached} attached properties, {factories} factories -> {options.Out}");
return 0;

StringBuilder Header()
{
    var sb = new StringBuilder();
    sb.AppendLine("// <auto-generated>");
    sb.AppendLine($"//   Generated by Reactor-NT.Core tools/reactor-gen from the public API of {stack.Product}. Do not edit:");
    sb.AppendLine("//   run src/Reactor/generate.sh instead (core/docs/GENERATOR.md).");
    sb.AppendLine("// </auto-generated>");
    sb.AppendLine();
    sb.AppendLine("#nullable disable");
    sb.AppendLine($"#pragma warning disable CS0618, CS0612, CS0108, {stack.ExtraWarnings}");
    sb.AppendLine();
    sb.AppendLine($"namespace {stack.Namespace};");
    return sb;
}

bool IsTarget(Type t)
{
    if (!t.IsClass || !t.IsPublic && !t.IsNestedPublic || t.IsGenericTypeDefinition || t.ContainsGenericParameters || (t.IsAbstract && t.IsSealed))
        return false;
    if (t.IsNested || !stack.Namespaces.Any(n => t.Namespace == n || (n.EndsWith('*') && t.Namespace?.StartsWith(n[..^1], StringComparison.Ordinal) == true)))
        return false;
    if (Hidden(t))
        return false;
    return IsElement(t);
}

bool Hidden(MemberInfo member)
{
    foreach (var a in member.CustomAttributes)
    {
        string? name = a.AttributeType.FullName;
        if (name == "System.ObsoleteAttribute")
            return true;
        if (name == "System.ComponentModel.EditorBrowsableAttribute" && a.ConstructorArguments.Count == 1
            && a.ConstructorArguments[0].Value is int state && state == 1 /* Never */)
            return true;
    }
    return false;
}

// An override, or a member re-declared with "new", gets no method of its own when a base type already has one: both
// would apply and neither would be better. It does when the base member is hidden from the editor.
bool AncestorHasMember(Type type, string name)
{
    for (Type? b = type.BaseType; b is not null; b = b.BaseType)
    {
        if (targetSet.Contains(b) && b.GetMember(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Any(m => !Hidden(m)))
            return true;
    }
    return false;
}

FieldInfo? FindBackingField(Type type, string name)
{
    // Owner-added dependency properties are re-declared on the type (TextElement.FontSize on Control); otherwise the
    // field is on the type itself.
    var field = type.GetField(name + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
    return field is not null && field.FieldType == fieldType ? field : null;
}

// How a CLR property (no dependency or bindable property behind it) goes back to its default, without reflection at run
// time where possible: its public Reset method (Control.ResetBackColor), else its [DefaultValue] when that is a constant
// of its type; null leaves it to the adapter (TypeDescriptor's ResetValue, then the default of a new instance).
string ResetExpression(Type type, PropertyInfo property)
{
    for (Type? t = type; t is not null; t = t.BaseType)
    {
        // Editor-hidden Reset methods count: they are there for the designer and TypeDescriptor, which is what is wanted.
        if (t.GetMethod("Reset" + property.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, Type.EmptyTypes) is not null)
            return $"static c => c.Reset{property.Name}()";
    }
    var attribute = property.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.ComponentModel.DefaultValueAttribute");
    if (attribute is { ConstructorArguments: [var argument] } && Literal(property.PropertyType, argument) is { } literal)
        return $"static c => c.{property.Name} = {literal}";
    return "null";
}

static string? Literal(Type type, CustomAttributeTypedArgument argument)
{
    object? value = argument.Value;
    if (value is null)
        return type.IsValueType ? null : "null";
    if (type.IsEnum)
        return value is int or long or short or byte or uint or ulong or ushort or sbyte ? $"({TypeName(type)})({value})" : null;
    return (type.FullName, value) switch
    {
        ("System.Boolean", bool b) => b ? "true" : "false",
        ("System.String", string str) => "\"" + str.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r") + "\"",
        ("System.Int32", int i) => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ("System.Int64", long l) => l.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L",
        ("System.Double", double d) when double.IsFinite(d) => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "d",
        ("System.Single", float f) when float.IsFinite(f) => f.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f",
        ("System.Char", char c) when !char.IsControl(c) && c != '\'' && c != '\\' => $"'{c}'",
        _ => null,
    };
}

bool HasDefaultConstructor(Type t) => !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) is { IsPublic: true };

string ClassName(Type t, bool qualified = false)
{
    string name = t.IsNested ? ClassName(t.DeclaringType!) + t.Name : t.Name;
    int tick = name.IndexOf('`');
    if (tick >= 0)
        name = name[..tick];
    if (qualified && t.Namespace is { } ns)
    {
        string prefix = stack.Namespaces.Select(n => n.TrimEnd('*').TrimEnd('.')).Where(n => ns.StartsWith(n, StringComparison.Ordinal)).OrderByDescending(n => n.Length).FirstOrDefault() ?? "";
        string rest = ns.Length > prefix.Length ? ns[prefix.Length..].TrimStart('.') : "";
        name = rest.Replace(".", "") + name;
    }
    return name;
}

static string Cref(Type t) => TypeName(t).Replace('<', '{').Replace('>', '}');

static string TypeName(Type t)
{
    if (t.IsArray)
        return TypeName(t.GetElementType()!) + "[" + new string(',', t.GetArrayRank() - 1) + "]";
    if (t.IsGenericType && t.GetGenericTypeDefinition().FullName == "System.Nullable`1")
        return TypeName(t.GetGenericArguments()[0]) + "?";
    string? keyword = t.FullName switch
    {
        "System.Boolean" => "bool", "System.Byte" => "byte", "System.SByte" => "sbyte", "System.Char" => "char",
        "System.Int16" => "short", "System.UInt16" => "ushort", "System.Int32" => "int", "System.UInt32" => "uint",
        "System.Int64" => "long", "System.UInt64" => "ulong", "System.Single" => "float", "System.Double" => "double",
        "System.Decimal" => "decimal", "System.String" => "string", "System.Object" => "object", _ => null,
    };
    if (keyword is not null)
        return keyword;
    string name = t.Name;
    int tick = name.IndexOf('`');
    if (tick >= 0)
        name = name[..tick];
    string prefix = t.IsNested ? TypeName(t.DeclaringType!) + "." : "global::" + t.Namespace + ".";
    if (t.IsGenericType)
    {
        var typeArgs = t.GetGenericArguments();
        if (t.IsNested)
            typeArgs = typeArgs.Skip(t.DeclaringType!.GetGenericArguments().Length).ToArray();
        if (typeArgs.Length > 0)
            name += "<" + string.Join(", ", typeArgs.Select(TypeName)) + ">";
    }
    return prefix + name;
}

static Options ParseArgs(string[] args)
{
    string? stackName = null, output = null;
    var libs = new List<string>();
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--stack": stackName = args[++i]; break;
            case "--lib": libs.Add(args[++i]); break;
            case "--out": output = args[++i]; break;
            default: throw new ArgumentException($"unknown argument {args[i]}");
        }
    }
    if (stackName is null || output is null || libs.Count == 0)
        throw new ArgumentException("usage: reactor-gen --stack wpf|winforms|maui --lib <folder> [--lib <folder>] --out <folder>");
    return new Options(stackName, libs, Path.GetFullPath(output));
}

sealed record Options(string Stack, List<string> Libs, string Out);

sealed record Stack(
    string Name,
    string Product,
    string[] Assemblies,
    string[] Namespaces,
    string[] ElementBases,
    string[] ChildBases,
    string? PropertyFieldType,
    string? AttachedTargetBase,
    string Namespace,
    string KeysClass,
    string[] ReservedFactories,
    string[] SkippedProperties,
    string ExtraWarnings)
{
    public static Stack Get(string name) => name switch
    {
        "wpf" => new("wpf", "WPF NT",
            ["PresentationFramework", "PresentationCore", "WpfNt.Modern"],
            ["System.Windows", "System.Windows.Controls", "System.Windows.Controls.Primitives", "System.Windows.Documents",
             "System.Windows.Shapes", "WpfNt.Modern*", "System.Windows.Controls.Modern*"],
            ["System.Windows.UIElement"], ["System.Windows.UIElement"], "System.Windows.DependencyProperty", "System.Windows.DependencyObject",
            "System.Windows.Controls.Reactor", "WpfKeys", ["Window", "NavigationWindow"], [], "WPF0001"),
        "winforms" => new("winforms", "WinForms NT",
            ["System.Windows.Forms"],
            ["System.Windows.Forms"],
            ["System.Windows.Forms.Control", "System.Windows.Forms.ToolStripItem"], ["System.Windows.Forms.Control", "System.Windows.Forms.ToolStripItem"], null, null,
            "System.Windows.Forms.Reactor", "WinFormsKeys", ["Form"],
            ["Site", "Capture", "BindingContext", "WindowTarget", "IsAccessible", "Owner", "OwnerItem"],
            "WFNT0001, WFO5001, WFDEV004, WFDEV006"),
        "maui" => new("maui", "MAUI NT",
            ["Microsoft.Maui.Controls", "MauiNt.Modern"],
            ["Microsoft.Maui.Controls", "Microsoft.Maui.Controls.Shapes", "MauiNt.Modern*"],
            ["Microsoft.Maui.Controls.Element"], ["Microsoft.Maui.Controls.VisualElement"], "Microsoft.Maui.Controls.BindableProperty", "Microsoft.Maui.Controls.BindableObject",
            "MauiNt.Reactor", "MauiKeys", ["Application", "Window"], ["Parent", "RealParent"], "CS0067"),
        _ => throw new ArgumentException($"unknown stack {name}"),
    };
}
