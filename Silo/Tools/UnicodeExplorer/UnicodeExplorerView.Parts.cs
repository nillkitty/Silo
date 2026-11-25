namespace Silo.Tools.UnicodeExplorer;

/// <summary>The panes of the Unicode Lab the browser asks the window to show (the Lab's inspectors have these ids).</summary>
public sealed partial class UnicodeExplorerView
{
    internal const string DetailsPaneKey    = "details";
    internal const string CollectionPaneKey = "collection";
    internal const string GeneratePaneKey   = "generators";
    internal const string LibraryPaneKey    = "library";

    /// <summary>Shows one of the window's panes, bringing it forward.</summary>
    private void BringForward(string key) => ShowPane?.Invoke(key);
}
