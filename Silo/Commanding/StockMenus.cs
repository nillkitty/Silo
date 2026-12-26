using System.Diagnostics;
using System.Windows.Controls;
using Serilog;
using Silo.Certificates;
using Silo.Design;
using Silo.Drawio;
using Silo.Labs;
using Silo.Settings;
using Silo.Shell;
using Silo.TextEditing;
using Silo.Tools;
using Silo.Toolbar;
using Silo.Ui;
using Silo.Ui.Windows;
using Silo.Converters;
using Silo.Model;

namespace Silo.Commanding;

/// <summary>
///     The menu commands that are the app's own and are not on the toolbar catalog, and the lists the menus fill in as they open (recent Silos,
///     diagrams, Labs, tools). Each names its group (<see cref="MenuGroups" />), the way a command a component adds does.
/// </summary>
public static class StockMenus
{
    private static OpenSilo? Active => App.Instance?.ActiveSilo;

    private static Window? MainWindow => Application.Current?.MainWindow;

    static StockMenus()
    {
        MenuCommands.Add(MenuGroups.ToolsMgmt, ToolsManagement);
        // Silo, New: every kind of thing a Silo can hold (the Explorer's folders offer the same menu, narrowed to what goes in them)
        MenuCommands.Add(MenuGroups.CreationList, () => NewItems.Menu(Active, NewLocations.Silo) is { } menu ? [menu] : []);
        MenuCommands.AddEntries(MenuGroups.DocMru, RecentSilosEntries);
        MenuCommands.AddEntries(MenuGroups.DiagramList, DiagramEntries);
        MenuCommands.AddEntries(MenuGroups.LabsList, LabEntries);
        MenuCommands.AddEntries(MenuGroups.ToolsList, ToolEntries);
        MenuCommands.AddEntries(MenuGroups.DiagramTools, DiagramToolEntries);
        MenuCommands.AddEntries(MenuGroups.SiloOtherCmds, ProjectModeEntries);
        MenuCommands.AddEntries(MenuGroups.SiloOtherCmds, SilxEntries);
    }

    /// <summary>The commands that never change.</summary>
    public static IReadOnlyList<ProvidedCommand> Commands { get; } = Build();

    private static List<ProvidedCommand> Build()
    {
        var list = new List<ProvidedCommand>();

        // ---- File: the text editor (TextEditing/TextEditors.cs)
        var languages = new (string Header, TextLanguage Language)?[]
                        {
                            ("_Plain Text", TextLanguage.PlainText), ("_JSON", TextLanguage.Json), ("_XML", TextLanguage.Xml), ("_YAML", TextLanguage.Yaml),
                            ("_C# Script", TextLanguage.CSharp), ("_F# Script", TextLanguage.FSharp), ("Po_werShell Script", TextLanguage.PowerShell), ("P_ython Script", TextLanguage.Python),
                            ("_Batch Script", TextLanguage.Batch)
                        };
        var newText = languages.Select(l => ProvidedCommand.From("text.new." + l!.Value.Language, l.Value.Header, () => TextEditors.OpenNew(l.Value.Language))).ToList();
        list.Add(ProvidedCommand.Submenu("text.new", "New _Text Document", newText) with { MenuGroup = MenuGroups.DocMgmt });
        list.Add(ProvidedCommand.From("text.open", "Open Te_xt File...", TextEditors.OpenFileDialog, null, null,
                                      "Open a file in the text editor (JSON, XML and YAML are coloured, checked and can be formatted)", null, CommandPlacement.Menu, MenuGroups.DocMgmt));

        // ---- File: notebooks from files (new ones are made from the Silo menu's New: Commanding/StockNewItems.cs)
        list.Add(ProvidedCommand.From("notebook.open", "Open Note_book File...", Notebooks.NotebookDocuments.OpenFileDialog, null, null,
                                      "Open a Jupyter notebook (.ipynb) and run its cells here", null, CommandPlacement.Menu, MenuGroups.DocMgmt));

        // ---- Silo: certificates and keypairs (Certificates/CertificateActions.cs)
        ProvidedCommand Cert(string id, string header, Action run, string icon, string tip) =>
            ProvidedCommand.From(id, header, run, icon, () => Active is not null, tip, null, CommandPlacement.Menu, MenuGroups.AddDataCmds);
        list.Add(ProvidedCommand.Submenu("silo.importcert", "Import _X509 Certificate",
                                         [
                                             Cert("silo.importcert.file", "From _File...", () => CertificateActions.ImportFromFile(), "TbOpen", "Certificates from CER, CRT, PEM, DER, P7B and PFX files (a PFX's private key is left out)"),
                                             Cert("silo.importcert.store", "From Cert _Store...", () => CertificateActions.ImportFromStore(), CertificateInfo.StoreIcon, "Certificates from a Windows certificate store"),
                                             Cert("silo.importcert.remote", "From Remote _URL/Host...", () => CertificateActions.ImportFromRemote(), "Network", "The certificate a server presents when a TLS connection is made to it"),
                                             Cert("silo.importcert.clipboard", "From _Clipboard", () => CertificateActions.ImportFromClipboard(), "TbPaste", "PEM text (or base64) on the clipboard")
                                         ], null, CertificateInfo.CertificateIcon, "Keep certificates (public parts only) in the Silo") with { MenuGroup = MenuGroups.ImportList });
        list.Add(ProvidedCommand.Submenu("silo.installkey", "Install _Keypair",
                                         [
                                             Cert("silo.installkey.pfx", "From _PFX File...", () => CertificateActions.InstallFromPfx(), "TbOpen", "A certificate and its private key from a PKCS #12 file"),
                                             Cert("silo.installkey.pem", "From PE_M (or PEM+Key) File...", () => CertificateActions.InstallFromPem(), "Document", "A PEM certificate with its private key in the same file or in a key file")
                                         ], null, CertificateInfo.KeypairIcon, "Keep a certificate with its private key (sealed) in the Silo") with { MenuGroup = MenuGroups.AddDataCmds });

        return list;
    }

    // ---- Tools

    private static IEnumerable<ProvidedCommand> ToolsManagement()
    {
        yield return ProvidedCommand.From("tools.shellpackages", "Shell _Packages...", () => ShellPackagesWindow.ShowFor(MainWindow), "Puzzle", null,
                                          "Shell packages installed on this system (protocol handlers, file types, right-click actions...): uninstall them or install one from a file",
                                          null, CommandPlacement.Menu, MenuGroups.ToolsMgmt);
        if (App.ShowToolsMenu)
            yield return ProvidedCommand.From("tools.manage", "Manage Tools...", () => ManageToolsWindow.ShowFor(MainWindow), null, null,
                                              "Turn tools on or off and put them in order (the Tools menu and the toolbar)", null, CommandPlacement.Menu, MenuGroups.ToolsMgmt);

        yield return ProvidedCommand.From("tools.break", "Break Debugger", Debugger.Break, null, () => Debugger.IsAttached, null, null, CommandPlacement.Menu, MenuGroups.ToolsMgmt);
    }

    /// <summary>The tools that are about diagrams: they are listed in the Diagram menu, not the Tools menu.</summary>
    private static bool IsDiagramTool(ITool tool) => tool is DrawioCanvasTool or ConnectionDiagramTool;

    private static IEnumerable<Control> ToolEntries(MenuContext ctx) => ToolItems(ctx, diagrams: false);

    private static IEnumerable<Control> DiagramToolEntries(MenuContext ctx)
    {
        foreach (var item in ToolItems(ctx, diagrams: true)) yield return item;

        // the stand-alone editor, like the draw.io desktop app (also: silo /DRAW)
        var window = new MenuItem { Header = "draw.io _Window", ToolTip = "A separate draw.io window that opens and saves .drawio files" };
        window.Click += (_, _) => DiagramActions.NewWindow();
        yield return window;
    }

    private static IEnumerable<Control> ToolItems(MenuContext ctx, bool diagrams)
    {
        foreach (var tool in ToolbarCatalog.AllTools().Where(t => t.IsVisible && IsDiagramTool(t) == diagrams))
        {
            var t = tool;
            var item = new MenuItem
                       {
                           Header      = t.Header, // a tool's name carries its own access key ("_Battery Monitor")
                           IsCheckable = true,
                           IsChecked   = t.IsChecked,
                           IsEnabled   = t.IsEnabled,
                           Icon        = IconResolver.ElementFor(t.Icon)
                       };
            item.Click += (_, _) => t.Toggle();
            yield return item;
        }
    }

    // ---- File: recent Silos

    private static IEnumerable<Control> RecentSilosEntries(MenuContext ctx)
    {
        int n = 0;
        foreach (var recent in RecentSilos.Instance.Items.Take(8))
        {
            var r = recent;
            var item = new MenuItem { Header = $"_{++n} {r.Name.Replace("_", "__")}", ToolTip = r.Target };
            item.Click += (_, _) => _ = RecentOpen(r);
            yield return item;
        }
    }

    private static async Task RecentOpen(RecentSilo entry)
    {
        try
        {
            await OpenSiloCommand.OpenPathAsync(entry.Target);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Opening the recent Silo {Target} failed", entry.Target);
            App.Status($"Could not open {entry.Name}: {ex.Message}");
        }
    }

    // ---- Silo: the project mode (Contracts/Eng.cs, Projects/ProjectModes.cs); also on the Silo node's right-click menu

    /// <summary>Silo > Project Mode: each mode, the Silo's checked; choosing one puts it on (choosing the one that is on puts its panels back).</summary>
    private static IEnumerable<Control> ProjectModeEntries(MenuContext ctx)
    {
        var menu = new MenuItem
                   {
                       Header    = "Project _Mode",
                       ToolTip   = "How the Silo presents itself: which panels are out, and what opens in the middle",
                       IsEnabled = Active is not null
                   };
        var active = Projects.ProjectModes.Active;
        foreach (var mode in SiloProjectMode.All)
        {
            var m    = mode;
            var item = new MenuItem { Header = "_" + m.Name, IsCheckable = true, IsChecked = m.Key == active.Key, ToolTip = m.Description };
            item.Click += (_, _) => Projects.ProjectModes.Choose(m);
            menu.Items.Add(item);
        }

        yield return menu;
    }

    // ---- Silo: publishing to a Silo executable (.silx)

    private static IEnumerable<Control> SilxEntries(MenuContext ctx)
    {
        var silo = Active;

        var publish = new MenuItem
                      {
                          Header    = "_Publish to Silx...",
                          ToolTip   = "Write this Silo into a .silx: a file that runs, opening the Silo and/or a lightbox, window or fullscreen experience",
                          IsEnabled = silo?.FilePath is not null
                      };
        publish.Click += async (_, _) =>
                         {
                             if (silo is not null) await Silo.Silx.SilxPublisher.PublishInteractiveAsync(silo);
                         };
        yield return publish;

        var auto = new MenuItem
                   {
                       Header      = "Auto-p_ublish to Silx",
                       ToolTip     = "Publish to the .silx again each time the Silo is saved",
                       IsCheckable = true,
                       IsChecked   = silo?.AutoPublishSilx == true,
                       IsEnabled   = silo?.FilePath is not null
                   };
        auto.Click += (_, _) =>
                      {
                          if (silo is null) return;

                          bool on = !silo.AutoPublishSilx;
                          if (on && silo.SilxSettings is null)
                          {
                              // nothing set up yet: set it up first (the dialog's Publish also publishes once)
                              _ = SetUpThenEnableAsync(silo);
                              return;
                          }

                          silo.SetAutoPublishSilx(on);
                          App.Status(on ? $"{silo.Name} is published to Silx each time it is saved" : "Auto-publish to Silx is off");
                      };
        yield return auto;
    }

    private static async Task SetUpThenEnableAsync(OpenSilo silo)
    {
        await Silo.Silx.SilxPublisher.PublishInteractiveAsync(silo);
        if (silo.SilxSettings is null) return; // cancelled

        silo.SetAutoPublishSilx(true);
        App.Status($"{silo.Name} is published to Silx each time it is saved");
    }

    // ---- Diagram: the Silo's diagrams

    private static IEnumerable<Control> DiagramEntries(MenuContext ctx)
    {
        var silo = Active;
        if (silo?.Data is not IDiagramStore store) yield break;

        IReadOnlyList<DbModel.Global.Diagram> diagrams;
        try
        {
            diagrams = store.ListDiagrams();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Listing the diagrams for the Diagram menu failed");
            yield break;
        }

        foreach (var d in diagrams)
        {
            int id   = d.Id;
            var item = new MenuItem { Header = d.Name.Replace("_", "__") };
            item.Click += (_, _) => DiagramActions.Open(silo, id);
            yield return item;
        }
    }

    // ---- Lab: the Labs, and the Lab windows that are open

    private static IEnumerable<Control> LabEntries(MenuContext ctx)
    {
        var labs = LabHost.Labs;
        foreach (var lab in labs)
        {
            var l    = lab;
            var item = new MenuItem { Header = "Open " + l.Name.Replace("_", "__"), ToolTip = l.Description };

            // always set, even to nothing: inside the menu bar an implicit style would otherwise read an icon off the command
            item.Icon  =  LabWindowIcon.Badge(l) is { } badge ? badge : ToolbarIcons.Find(l.IconKey) is { } geometry ? new AppIcon { Icon = geometry, Size = 16 } : null;
            item.Click += (_, _) => LabHost.Open(l);
            yield return item;
        }

        if (labs.Count == 0) yield return new MenuItem { Header = "(no labs)", IsEnabled = false };

        var windows = LabHost.Windows;
        if (windows.Count > 0) yield return new Separator();
        foreach (var window in windows)
        {
            var w    = window;
            var item = new MenuItem { Header = "Window: " + LabUi.Shorten(w.Title.Replace("_", "__")), ToolTip = w.Title };
            item.Click += (_, _) =>
                          {
                              if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                              w.Activate();
                          };
            yield return item;
        }
    }
}
