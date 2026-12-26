using System.Windows.Markup;

namespace Silo.DbModel;

/// <summary>
///     Describes a UI control for selecting one or more of the provided options.
/// </summary>
[DictionaryKeyProperty(nameof(Id))]
public class Picker : Element
{
    public object Id { get; set; }

    /// <summary>Whether more than one option can be picked.</summary>
    public bool MultiSelect { get; set; }
}