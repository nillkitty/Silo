using AvalonDock.Layout;
using Silo.Projects;
using Silo.Servers;
using Silo.Tasks;
using Silo.Tools;
using Silo.Ui.Panes;

namespace Silo;

// The main window's side of project modes (Contracts/Eng.cs, Projects/ProjectModes.cs): putting each panel where a mode says.
public partial class MainWindow
{
    /// <summary>
    ///     Arranges the window as <paramref name="mode" /> says: each pane shown or hidden and, when shown, docked to the mode's side
    ///     (moved there if it is on another); the preview tab closed when the mode does not preview; the dashboard opened or closed;
    ///     and the mode's home document opened. The person's own arrangement after that is theirs (the window remembers it).
    /// </summary>
    public void ApplyProjectMode(SiloProjectMode mode)
    {
        Place(ExplorerPane,   mode.RoleOf(CommonPanel.Explorer));
        Place(ToolboxPane,    mode.RoleOf(CommonPanel.Toolbox));
        Place(PropertiesPane, mode.RoleOf(CommonPanel.Properties));

        PlaceTool(TasksTool.Current,                      mode.RoleOf(CommonPanel.Tasks));
        PlaceTool(ProblemsTool.Current,                   mode.RoleOf(CommonPanel.Problems));
        PlaceTool(PaneTool<ServersTool>(),                mode.RoleOf(CommonPanel.Servers));
        PlaceTool(Ui.TerminalTool.Current,                mode.RoleOf(CommonPanel.Terminal));

        if (!mode.RoleOf(CommonPanel.Current).IsShown()) Documents.ClosePreview();

        if (mode.RoleOf(CommonPanel.Dashboard).IsShown()) DashboardView.Open();
        else DashboardView.Close();

        ProjectModes.OpenHome(mode);
    }

    /// <summary>Whether selecting in the Explorer previews the selection, in the active Silo's mode.</summary>
    private static bool PreviewsSelection => ProjectModes.Active.RoleOf(CommonPanel.Current).IsShown();

    /// <summary>The pane tool of type <typeparamref name="T" /> that the app made (or a new one).</summary>
    private static T? PaneTool<T>() where T : ToolBase =>
        ToolBase.PaneTools().OfType<T>().FirstOrDefault() ?? App.Resolve<IEnumerable<ITool>>()?.OfType<T>().FirstOrDefault();

    private void PlaceTool(ToolBase? tool, PanelRole role)
    {
        if (tool is null) return;

        if (!role.IsShown())
        {
            if (tool.IsChecked) tool.Toggle();
            return;
        }

        if (tool.GetPane() is { } pane) Place(pane, role, 260);
    }

    /// <summary>Shows or hides <paramref name="pane" />; a shown one is docked to the role's side (moved there from another), or floated.</summary>
    private void Place(LayoutAnchorable pane, PanelRole role, double bottomHeight = 0)
    {
        if (!role.IsShown())
        {
            if (IsOpen(pane)) pane.Hide();
            return;
        }

        if (role.HasFlag(PanelRole.Float))
        {
            if (pane.Root is null) pane.AddToLayout(DockHost, AnchorableShowStrategy.Right);
            else if (!pane.IsVisible) pane.Show();
            if (!pane.IsFloating) pane.Float();
            return;
        }

        var side = role.DockSide() ?? PanelRole.DockRight;
        if (pane.Root is not null && !pane.IsVisible) pane.Show();

        if (pane.Root is null || pane.IsFloating || SideOf(pane) != side)
        {
            // out of wherever it is, and in again on its side
            if (pane.Parent is ILayoutContainer container) container.RemoveChild(pane);
            pane.AddToLayout(DockHost, side switch
                                       {
                                           PanelRole.DockLeft   => AnchorableShowStrategy.Left,
                                           PanelRole.DockBottom => AnchorableShowStrategy.Bottom,
                                           _                    => AnchorableShowStrategy.Right
                                       });
            if (side == PanelRole.DockBottom && bottomHeight > 0 && pane.Parent is LayoutAnchorablePane group)
                group.DockHeight = new GridLength(bottomHeight);
        }
    }

    /// <summary>
    ///     Which side of the documents a docked pane is on: the panel that holds both it and the documents decides (side by side:
    ///     left or right; one over the other: below is the bottom). Null when that cannot be told (it is above them, say).
    /// </summary>
    private PanelRole? SideOf(LayoutAnchorable pane)
    {
        if (pane.Parent is null) return null;

        // auto-hidden at a side of the window
        for (ILayoutElement? e = pane.Parent; e is not null; e = e.Parent)
            if (e is LayoutAnchorSide anchorSide)
                return anchorSide.Side switch
                       {
                           AnchorSide.Left   => PanelRole.DockLeft,
                           AnchorSide.Right  => PanelRole.DockRight,
                           AnchorSide.Bottom => PanelRole.DockBottom,
                           _                 => null
                       };

        var documents = DockHost.Layout?.Descendents().OfType<LayoutDocumentPane>().FirstOrDefault();
        if (documents is null) return null;

        var paneChain = Ancestors(pane).ToList();
        var docChain  = Ancestors(documents).ToList();
        foreach (var (panel, paneChild) in paneChain)
        {
            if (panel is not LayoutPanel layout) continue;

            int docIndex = docChain.FindIndex(d => ReferenceEquals(d.Parent, panel));
            if (docIndex < 0) continue;

            int pi = layout.Children.IndexOf((ILayoutPanelElement)paneChild);
            int di = layout.Children.IndexOf((ILayoutPanelElement)docChain[docIndex].Child);
            if (pi < 0 || di < 0) return null;

            return layout.Orientation == System.Windows.Controls.Orientation.Horizontal
                       ? pi < di ? PanelRole.DockLeft : PanelRole.DockRight
                       : pi > di ? PanelRole.DockBottom : null;
        }

        return null;
    }

    /// <summary>Each container up the tree, with the child of it the walk came from.</summary>
    private static IEnumerable<(ILayoutElement Parent, ILayoutElement Child)> Ancestors(ILayoutElement element)
    {
        for (var child = element; child.Parent is { } parent; child = parent)
            yield return (parent, child);
    }
}
