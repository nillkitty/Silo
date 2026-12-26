using Telefrag.DI;

namespace Silo.Tools.FontTester;

/// <summary>
///     Font Tester: shows a sample text in any number of installed fonts side by side. Fonts are found by part of their name, ticked
///     on or off one by one, and can be sorted by when they were installed; right-click one to show its file in Explorer. Opens as a
///     document tab. See <see cref="FontTesterView" /> and <see cref="FontCatalog" />.
/// </summary>
[Singleton(typeof(ITool))]
public sealed class FontTesterTool : ToolBase
{
    public FontTesterTool() : base("fonttester")
    {
        DisplayName = "_Font Tester";
        GroupName   = "Text";
        Icon        = IconRef.FromKey("Icon245Text");
    }

    /// <inheritdoc />
    protected override bool UsesDocument => true;

    /// <inheritdoc />
    protected override UIElement OnBuildContent()
    {
        return new FontTesterView();
    }
}
