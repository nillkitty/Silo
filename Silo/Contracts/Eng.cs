namespace Silo.Contracts;

public enum SiloExplorerRole
{
    Default
}

public enum CommonPanel
{
    /// <summary>
    ///     The explorer tree panel
    /// </summary>
    Explorer,

    /// <summary>
    ///     The tasks/progress list
    /// </summary>
    Tasks,

    /// <summary>
    ///     The preview of the current selected node
    /// </summary>
    Current,

    /// <summary>
    ///     The Toolbox pane
    /// </summary>
    Toolbox,

    /// <summary>
    ///     The Properties pane
    /// </summary>
    Properties,

    /// <summary>
    ///     The expanded Terminal pane
    /// </summary>
    Terminal,

    /// <summary>
    ///     The Settings (Silo/App) pane
    /// </summary>
    Settings,

    /// <summary>
    ///     The Problems pane
    /// </summary>
    Problems,

    /// <summary>
    ///     The Servers pane
    /// </summary>
    Servers,

    /// <summary>
    ///     The Diagram (draw.io) canvas
    /// </summary>
    DiagramCanvas,

    /// <summary>
    ///     The Silo's home page: its notebooks, playgrounds and project mode (see <c>Projects/DashboardView.cs</c>).
    /// </summary>
    Dashboard
}

[Flags]
public enum PanelRole
{
    /// <summary>
    ///     The panel is hidden by default
    /// </summary>
    Hidden = 0,

    /// <summary>
    ///     The panel is visible by default
    /// </summary>
    Visible = 1,

    /// <summary>
    ///     The panel is docked bottom by default
    /// </summary>
    DockBottom = 2,

    /// <summary>
    ///     The panel is docked left by default
    /// </summary>
    DockLeft = 4,

    /// <summary>
    ///     The panel is docked right by default
    /// </summary>
    DockRight = 8,

    /// <summary>
    ///     The panel is opens as a document pane by default
    /// </summary>
    DocumentPane = 0x10,

    /// <summary>
    ///     The panel defaults to floating
    /// </summary>
    Float = 0x20,

    /// <summary>
    ///     The panel is disabled in this ProjectMode
    /// </summary>
    Disabled = 0x40,

    /// <summary>
    ///     The panel opens in a window of its own
    /// </summary>
    NewWindow = 0x80
}

/// <summary>Reading a <see cref="PanelRole" />.</summary>
public static class PanelRoles
{
    /// <summary>Whether the panel is shown: visible, and not disabled.</summary>
    public static bool IsShown(this PanelRole role) => role.HasFlag(PanelRole.Visible) && !role.HasFlag(PanelRole.Disabled);

    /// <summary>Whether the panel cannot be opened in the mode at all (its View menu entry is greyed out).</summary>
    public static bool IsDisabled(this PanelRole role) => role.HasFlag(PanelRole.Disabled);

    /// <summary>The side the panel docks to: left, right or bottom; null for a document, a floating panel or one in a window of its own.</summary>
    public static PanelRole? DockSide(this PanelRole role) =>
        role.HasFlag(PanelRole.DockLeft) ? PanelRole.DockLeft :
        role.HasFlag(PanelRole.DockRight) ? PanelRole.DockRight :
        role.HasFlag(PanelRole.DockBottom) ? PanelRole.DockBottom : null;
}

/// <summary>What a mode opens in the middle of the window when it is put on a Silo: its home document.</summary>
public enum ModeHome
{
    /// <summary>Nothing in particular: the Explorer leads.</summary>
    None,

    /// <summary>The Silo's dashboard (<see cref="CommonPanel.Dashboard" />).</summary>
    Dashboard,

    /// <summary>The Silo's most recent notebook (a new one when it has none).</summary>
    Notebook,

    /// <summary>The Silo's most recent playground (a new one when it has none).</summary>
    Playground
}

/// <summary>
///     Defines the way a Silo presents itself to its user.
///     See the built-in modes, accessible as static properties.
/// </summary>
/// <remarks>
///     A Silo keeps the key of its mode (<c>Projects/ProjectModes.cs</c>). Choosing a mode arranges the panels as
///     <see cref="Panels" /> says -- each shown or hidden, docked to its side -- and opens the mode's <see cref="Home" />; after that
///     the person can move things about as they like, and the window remembers it. A panel the table does not name is hidden.
///     <see cref="CommonPanel.Current" /> hidden means selecting something in the Explorer does not preview it (it opens on a
///     double-click); a <see cref="PanelRole.Disabled" /> panel cannot be opened from the View menu while the mode is on.
/// </remarks>
public class SiloProjectMode
{
    public static SiloProjectMode Default { get; } = new()
                                                     {
                                                         Key         = "default",
                                                         Name        = "Default",
                                                         Description = "The Explorer, a preview of what is selected, and the Toolbox and Properties beside it.",
                                                         Home        = ModeHome.None,
                                                         Explorer    = SiloExplorerRole.Default,
                                                         Panels =
                                                         {
                                                             [CommonPanel.Current]       = PanelRole.Visible | PanelRole.DocumentPane,
                                                             [CommonPanel.Explorer]      = PanelRole.Visible | PanelRole.DockLeft,
                                                             [CommonPanel.Toolbox]       = PanelRole.Visible | PanelRole.DockRight,
                                                             [CommonPanel.Properties]    = PanelRole.Visible | PanelRole.DockRight,
                                                             [CommonPanel.Tasks]         = PanelRole.Visible | PanelRole.DockBottom,
                                                             [CommonPanel.Problems]      = PanelRole.Visible | PanelRole.DockBottom,
                                                             [CommonPanel.Terminal]      = PanelRole.Hidden  | PanelRole.DockBottom,
                                                             [CommonPanel.Dashboard]     = PanelRole.Hidden  | PanelRole.DocumentPane,
                                                             [CommonPanel.DiagramCanvas] = PanelRole.NewWindow,
                                                             [CommonPanel.Servers]       = PanelRole.Hidden | PanelRole.DockRight,
                                                             [CommonPanel.Settings]      = PanelRole.Hidden | PanelRole.DocumentPane
                                                         }
                                                     };

    /// <summary>Writing and running notebooks: the notebook in the middle, nothing previewing over it.</summary>
    public static SiloProjectMode Notebook { get; } = new()
                                                      {
                                                          Key         = "notebook",
                                                          Name        = "Notebook",
                                                          Description = "A notebook of text and code cells in the middle; selecting in the Explorer does not take it away.",
                                                          Home        = ModeHome.Notebook,
                                                          Explorer    = SiloExplorerRole.Default,
                                                          Panels =
                                                          {
                                                              [CommonPanel.Current]       = PanelRole.Hidden  | PanelRole.DocumentPane,
                                                              [CommonPanel.Explorer]      = PanelRole.Visible | PanelRole.DockLeft,
                                                              [CommonPanel.Toolbox]       = PanelRole.Visible | PanelRole.DockRight,
                                                              [CommonPanel.Properties]    = PanelRole.Visible | PanelRole.DockRight,
                                                              [CommonPanel.Tasks]         = PanelRole.Hidden  | PanelRole.DockBottom,
                                                              [CommonPanel.Problems]      = PanelRole.Hidden  | PanelRole.DockBottom,
                                                              [CommonPanel.Terminal]      = PanelRole.Hidden  | PanelRole.DockBottom,
                                                              [CommonPanel.Dashboard]     = PanelRole.Hidden  | PanelRole.DocumentPane,
                                                              [CommonPanel.DiagramCanvas] = PanelRole.NewWindow,
                                                              [CommonPanel.Servers]       = PanelRole.Hidden | PanelRole.DockRight,
                                                              [CommonPanel.Settings]      = PanelRole.Hidden | PanelRole.DocumentPane
                                                          }
                                                      };

    /// <summary>Trying things out: a playground and the dashboard, the rest out of the way.</summary>
    public static SiloProjectMode Playground { get; } = new()
                                                        {
                                                            Key         = "playground",
                                                            Name        = "Playground",
                                                            Description = "A scratch editor that runs as you type, with the dashboard beside it; the rest is out of the way.",
                                                            Home        = ModeHome.Playground,
                                                            Explorer    = SiloExplorerRole.Default,
                                                            Panels =
                                                            {
                                                                [CommonPanel.Current]       = PanelRole.Hidden  | PanelRole.DocumentPane,
                                                                [CommonPanel.Explorer]      = PanelRole.Visible | PanelRole.DockLeft,
                                                                [CommonPanel.Toolbox]       = PanelRole.Visible | PanelRole.DockLeft,
                                                                [CommonPanel.Properties]    = PanelRole.Hidden  | PanelRole.DockRight,
                                                                [CommonPanel.Tasks]         = PanelRole.Hidden  | PanelRole.DockBottom,
                                                                [CommonPanel.Problems]      = PanelRole.Hidden  | PanelRole.DockBottom,
                                                                [CommonPanel.Terminal]      = PanelRole.Hidden  | PanelRole.DockBottom,
                                                                [CommonPanel.Dashboard]     = PanelRole.Visible | PanelRole.DocumentPane,
                                                                [CommonPanel.DiagramCanvas] = PanelRole.NewWindow,
                                                                [CommonPanel.Servers]       = PanelRole.Hidden | PanelRole.DockRight,
                                                                [CommonPanel.Settings]      = PanelRole.Hidden | PanelRole.DocumentPane
                                                            }
                                                        };

    /// <summary>
    ///     IDE-like experience.
    /// </summary>
    public static SiloProjectMode IDE { get; } = new()
                                                 {
                                                     Key         = "ide",
                                                     Name        = "IDE",
                                                     Description = "Everything out: the Explorer and Toolbox on the left, Properties and Servers on the right, Tasks, Problems and the terminal below.",
                                                     Home        = ModeHome.Dashboard,
                                                     Explorer    = SiloExplorerRole.Default,
                                                     Panels =
                                                     {
                                                         [CommonPanel.Current]       = PanelRole.Visible | PanelRole.DocumentPane,
                                                         [CommonPanel.Explorer]      = PanelRole.Visible | PanelRole.DockLeft,
                                                         [CommonPanel.Toolbox]       = PanelRole.Visible | PanelRole.DockLeft,
                                                         [CommonPanel.Properties]    = PanelRole.Visible | PanelRole.DockRight,
                                                         [CommonPanel.Tasks]         = PanelRole.Visible | PanelRole.DockBottom,
                                                         [CommonPanel.Problems]      = PanelRole.Visible | PanelRole.DockBottom,
                                                         [CommonPanel.Terminal]      = PanelRole.Visible | PanelRole.DockBottom,
                                                         [CommonPanel.Dashboard]     = PanelRole.Visible | PanelRole.DocumentPane,
                                                         [CommonPanel.DiagramCanvas] = PanelRole.NewWindow,
                                                         [CommonPanel.Servers]       = PanelRole.Visible | PanelRole.DockRight,
                                                         [CommonPanel.Settings]      = PanelRole.Hidden  | PanelRole.DocumentPane
                                                     }
                                                 };

    /// <summary>The built-in modes, in the order menus list them.</summary>
    public static IReadOnlyList<SiloProjectMode> All { get; } = [Default, Notebook, Playground, IDE];

    /// <summary>The mode with the key (any case); <see cref="Default" /> for none, or one not known.</summary>
    public static SiloProjectMode Find(string? key) =>
        All.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase)) ?? Default;

    /// <summary>What a Silo stores to say it is in this mode.</summary>
    public string Key { get; init; } = "default";

    /// <summary>What menus call it.</summary>
    public string Name { get; init; } = "Default";

    /// <summary>A sentence on what the mode is for, for the dashboard and tooltips.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>What opens in the middle when the mode is put on.</summary>
    public ModeHome Home { get; init; }

    public SiloExplorerRole                    Explorer { get; init; } = SiloExplorerRole.Default;
    public Dictionary<CommonPanel, PanelRole> Panels   { get; init; } = [];

    /// <summary>The role of <paramref name="panel" /> in the mode: <see cref="PanelRole.Hidden" /> when the table does not name it.</summary>
    public PanelRole RoleOf(CommonPanel panel) => Panels.GetValueOrDefault(panel, PanelRole.Hidden);

    public override string ToString() => Name;
}
