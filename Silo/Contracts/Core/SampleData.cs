namespace Silo.Contracts.Core;

/// <summary>
///     Sample data a template offers as a placeholder's content: <c>&lt;SampleData Include="Contoso" /&gt;</c> names the
///     sample set to include.
/// </summary>
public class SampleData : Element
{
    /// <summary>The name of the sample set to include ("Contoso", "TailspinToys").</summary>
    public string Include { get; set; } = string.Empty;
}
