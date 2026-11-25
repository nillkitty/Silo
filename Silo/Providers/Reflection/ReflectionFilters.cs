using System.Reflection;
using System.Runtime.CompilerServices;
using Telefrag.DI;

namespace Silo.Providers.Reflection;

/// <summary>
///     What the compiler writes that nobody wrote: closures and lambdas' display classes (<c>&lt;&gt;c__DisplayClass0_0</c>),
///     async and iterator state machines, anonymous types, auto-property backing fields (<c>&lt;Name&gt;k__BackingField</c>),
///     local functions, and the XAML compiler's helper types. The registered filters below ignore it, so a type picker or a
///     member list shows what a person can recognise.
/// </summary>
public static class CompilerGenerated
{
    /// <summary>Whether <paramref name="member" /> (a type or a member) was made by a compiler rather than written.</summary>
    public static bool Is(MemberInfo member)
    {
        try
        {
            if (member.Name.Contains('<')) return true; // no written name has one: the compiler's mangled names all do
            if (member.IsDefined(typeof(CompilerGeneratedAttribute), false)) return true;
            if (member is Type { Namespace: "XamlGeneratedNamespace" }) return true;

            // a member of a compiler-made type (a state machine's fields, a display class's methods)
            return member is not Type && member.DeclaringType is { } declaring && Is(declaring);
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or FileLoadException)
        {
            return false; // a type that cannot be read is not judged here
        }
    }
}

/// <summary>Ignores compiler-generated types (see <see cref="CompilerGenerated" />).</summary>
[Singleton(typeof(ITypeFilter))]
public sealed class CompilerGeneratedTypeFilter : ITypeFilter
{
    public bool IsIgnore(object o) => o is Type t && CompilerGenerated.Is(t);
}

/// <summary>Ignores compiler-generated properties (see <see cref="CompilerGenerated" />).</summary>
[Singleton(typeof(IPropertyFilter))]
public sealed class CompilerGeneratedPropertyFilter : IPropertyFilter
{
    public bool IsIgnore(object o) => o is PropertyInfo p && CompilerGenerated.Is(p);
}

/// <summary>Ignores compiler-generated events (see <see cref="CompilerGenerated" />).</summary>
[Singleton(typeof(IEventFilter))]
public sealed class CompilerGeneratedEventFilter : IEventFilter
{
    public bool IsIgnore(object o) => o is EventInfo e && CompilerGenerated.Is(e);
}

/// <summary>
///     Ignores compiler-generated methods (see <see cref="CompilerGenerated" />) and the accessors of properties and events
///     (<c>get_Name</c>, <c>add_Changed</c>): those are listed as the property or the event they belong to.
/// </summary>
[Singleton(typeof(IMethodFilter))]
public sealed class CompilerGeneratedMethodFilter : IMethodFilter
{
    public bool IsIgnore(object o) => o is MethodInfo m && (CompilerGenerated.Is(m) || IsAccessor(m));

    private static bool IsAccessor(MethodInfo m) =>
        m.IsSpecialName && (m.Name.StartsWith("get_", StringComparison.Ordinal) || m.Name.StartsWith("set_", StringComparison.Ordinal) ||
                            m.Name.StartsWith("add_", StringComparison.Ordinal) || m.Name.StartsWith("remove_", StringComparison.Ordinal) ||
                            m.Name.StartsWith("raise_", StringComparison.Ordinal));
}

/// <summary>Ignores the constructors of compiler-generated types (see <see cref="CompilerGenerated" />).</summary>
[Singleton(typeof(IConstructorFilter))]
public sealed class CompilerGeneratedConstructorFilter : IConstructorFilter
{
    public bool IsIgnore(object o) => o is ConstructorInfo c && CompilerGenerated.Is(c);
}

/// <summary>Ignores compiler-generated fields: auto-property backing fields, a state machine's (see <see cref="CompilerGenerated" />).</summary>
[Singleton(typeof(IFieldFilter))]
public sealed class CompilerGeneratedFieldFilter : IFieldFilter
{
    public bool IsIgnore(object o) => o is FieldInfo f && CompilerGenerated.Is(f);
}

/// <summary>
///     An assembly to load (<see cref="IReflectionProvider.Load" />), by any of the things the provider can resolve one from:
///     a file path, a <c>file:</c> URI, a <see cref="FileInfo" />, an <see cref="AssemblyName" /> or display name, a loaded
///     <see cref="System.Reflection.Assembly" />, or the Silo's own record of one.
/// </summary>
public sealed record AssemblyReference : IAssemblyReference
{
    private readonly object _target;

    private AssemblyReference(object target) => _target = target;

    /// <summary>The assembly in the file at <paramref name="path" />.</summary>
    public static AssemblyReference FromPath(string path) => new(new FileInfo(path.Required()));

    /// <summary>The assembly with this name (<c>System.Text.Json</c>, or a full display name with version and key).</summary>
    public static AssemblyReference FromName(string name) => new(new AssemblyName(name.Required()));

    /// <summary>An assembly already loaded.</summary>
    public static AssemblyReference From(System.Reflection.Assembly assembly) => new(assembly.Required());

    /// <summary>The assembly the Silo has a record of (loaded from where it was found, else by name).</summary>
    public static AssemblyReference From(Silo.DbModel.Global.Assembly entity) => new(entity.Required());

    public object GetAssembly() => _target;

    public override string ToString() => _target switch
                                         {
                                             FileInfo f                       => f.FullName,
                                             System.Reflection.Assembly a      => a.FullName ?? a.ToString(),
                                             Silo.DbModel.Global.Assembly e    => e.AssemblyName,
                                             _                                 => _target.ToString() ?? string.Empty
                                         };
}
