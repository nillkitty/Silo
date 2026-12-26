using Silo.Contracts.ConnectorServices;
using Silo.Parsing;
using Silo.Providers.Reflection;

namespace Silo.Contracts.Core.Playground;

public interface IPlayground
{
    IPlaygroundConfig Configuration { get; }
}

[Flags]
public enum PlaygroundFlags
{
    None = 0
}

[Flags]
public enum PlaygroundAuthoring
{
    None            = 0,
    PreventEdit     = 1,
    PreventBackNav  = 2,
    HideObjects     = 4,
    HideProperties  = 8,
    HideCode        = 0x10,
    PreventDevTools = 0x20
}

public interface IPlaygroundConfig
{
    PlaygroundAuthoring   AuthorFlags { get; set; }
    IPlaygroundView       DefaultView { get; set; }
    PlaygroundFlags       Flags       { get; set; }
    List<IPlaygroundItem> Items       { get; }
    IFormat               Language    { get; set; }
}

public interface IPlaygroundItem : IDisplayName
{
    bool       ConfigRequired { get; }
    Exception? Error          { get; }
    bool       Invalid        { get; }
    uint       Revision       { get; }
    bool       Configure();
    object     GetSerializable();
}

public interface IPlaygroundData : IPlaygroundItem
{
    DateTime? LastSuccess { get; }

    IObservableDataSource GetSource();
}

public interface IPlaygroundView : IPlaygroundItem
{
    UIElement? GetContent();
}

public interface IPlaygroundProperty
{
    Arity                   Arity   { get; }
    PlaygroundPropertyFlags Flags   { get; }
    PropertyFormatter       Format  { get; }
    string                  Name    { get; }
    PropertyReader          Reads   { get; }
    PropertyStorage         Storage { get; }
    Type                    Type    { get; }
    PropertyWriter          Writes  { get; }
}

[Flags] public enum PlaygroundPropertyFlags
{
    None = 0
}

public interface IPlaygroundModel : IPlaygroundItem
{
    IEnumerable<IPlaygroundAction>   Actions    { get; }
    IEnumerable<IPlaygroundProperty> Properties { get; }
}

public interface IPlaygroundAction : IPlaygroundItem
{
    ActionRunner Runner { get; }
}

/// <summary>
///     Represents code which is compiled into the playground assembly
/// </summary>
public interface IPlaygroundCode : IPlaygroundItem
{
    string  Code   { get; }
    IFormat Format { get; }
}