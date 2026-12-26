using System.Reflection;
using Silo.Contracts.Core.Data;

namespace Silo.Contracts.Core.Playground;

/// <summary>
///     Base class of types which are used to store the value of a property
/// </summary>
public abstract class PropertyStorage
{
    public abstract object Read();
}

/// <summary>
///     Base class of types which are used to read the value of a property
/// </summary>
public abstract class PropertyReader
{
    public abstract object? Read();

    /// <summary>
    ///     Reads property values from a literal compile-time constant
    /// </summary>
    /// <param name="value">The value to provide</param>
    public class Literal(object value) : PropertyReader
    {
        public override object? Read()
        {
            return value;
        }
    }

    /// <summary>
    ///     Reads property values from the result of a delegate call
    /// </summary>
    /// <typeparam name="TReturn">The type the delegate returns</typeparam>
    /// <param name="getter">The object the delegate returns</param>
    public class Delegate<TReturn>(Func<TReturn> getter) : PropertyReader
    {
        public Func<TReturn> Getter { get; } = getter.Required();

        public override object? Read()
        {
            return Getter.Invoke();
        }
    }

    /// <summary>
    ///     Reads property values from the runtime property values of a surrogate object instance.
    /// </summary>
    /// <param name="instance">The instance to read values from</param>
    /// <param name="property">The property to read</param>
    public class ProxiedProperty(object instance, PropertyInfo property) : PropertyReader
    {
        public object       Instance { get; } = instance.Required();
        public PropertyInfo Property { get; } = property.Required();

        public override object? Read()
        {
            if (Property?.CanRead is true)
                return Property.GetValue(Instance);
            return null;
        }
    }

    /// <summary>
    ///     Reads property values from the result of a query
    /// </summary>
    /// <param name="query"></param>
    public class DataQuery(IDataQuery query) : PropertyReader
    {
        public IDataQuery Query { get; } = query.Required();

        public override object? Read()
        {
            return Query?.Execute()?.GetAwaiter().GetResult();
        }
    }
}

/// <summary>
///     Base class of types which are used to format the value of a property
/// </summary>
public abstract class PropertyFormatter
{
    public abstract object Read();
}

/// <summary>
///     Base class of types which are used to write the value of a property
/// </summary>
public abstract class PropertyWriter
{
    /// <summary>
    ///     Writes to the bound property value
    /// </summary>
    public abstract object Write(object value);
}

/// <summary>
///     Base class of types which are used to run actions
/// </summary>
public abstract class ActionRunner
{
    /// <summary>
    ///     Runs the specified action using the runner.
    /// </summary>
    public abstract ActionRunOutcome Run(IPlaygroundAction action, params IEnumerable<object> args);
}

/// <summary>
///     Record of the result at the conclusion of running an action.
/// </summary>
/// <param name="Success">Did the action complete successfully?</param>
/// <param name="NewView">Optional replacement view to show results</param>
/// <param name="Args">Arguments to pass to the new view</param>
public record ActionRunOutcome(bool Success, IPlaygroundView? NewView, object?[] Args);