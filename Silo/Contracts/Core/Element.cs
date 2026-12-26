using System.Windows.Markup;

namespace Silo.Contracts.Core;

// No [RuntimeNameProperty(Name)]: Name is a display name ("Batch Processing"), and that attribute would make XAML treat it
// as x:Name, which must be an identifier.
[ContentProperty(nameof(Items))]
public class Element
{
    public string       Description { get; set; } = string.Empty;
    public IconRef?     Icon        { get; set; }
    public List<object> Items       { get; set; } = [];
    public string       Name        { get; set; } = string.Empty;
}

public struct Gender
{
    public float Intensity { get; set; }
    public float Value     { get; set; }
}