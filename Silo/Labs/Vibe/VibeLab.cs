using Telefrag.DI;

namespace Silo.Labs.Vibe;

/// <summary>
///     Co-builds a code project with a model: the person designs the app in small, satisfying design modes (CLI args, API commands, GUI,
///     menus, state machines, options), marks intent with one-click Vibe Tools (do, don't, priority, tag, fix...) instead of sentences, and
///     the model advances the design on each run with the settings, tools and skills the person gives it.
/// </summary>
[Singleton(typeof(ILab))]
public class VibeLab : LabBase<VibeProject>
{
    public override string Description => "Co-build an app with an LLM: design its CLI, API, GUI, menus, state machines and options as things, mark intent " +
                                          "with quick Vibe Tools (do, don't, priority, tag, fix...), and let the model advance the design on each run.";

    public override string IconKey => "Flask";

    public override string Id => "vibe";

    public override string Name => "Vibe Lab";

    public override int Order => 78;

    public override LabSession<VibeProject> CreateSession() => new VibeLabSession(this);

    /// <summary>The Lab's own settings: the defaults a new vibe starts with, and how the Lab behaves. Each vibe's own LLM settings are in the Parameters pane under the vibe.</summary>
    protected override IEnumerable<LabParameter> DefineParameters()
    {
        yield return new LabParameter(VibeLabParameters.Program, "Model program", LabParameterKind.Text, "claude", "The command-line program that runs the model (Claude Code). New vibes start with it.", "New vibes");
        yield return new LabParameter(VibeLabParameters.Model, "Model", LabParameterKind.Choice, "claude-opus-5-5", "The model new vibes start with.", "New vibes", VibeLabParameters.Models);
        yield return new LabParameter(VibeLabParameters.Effort, "Effort", LabParameterKind.Choice, "high", "How hard the model thinks, for new vibes.", "New vibes", VibeLabParameters.Efforts);
        yield return new LabParameter(VibeLabParameters.Folder, "Projects folder", LabParameterKind.Text,
                                      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Silo Vibes"),
                                      "Where a vibe that has no connected folder gets one (a folder named for the vibe) the first time the model runs.", "New vibes");
        yield return new LabParameter(VibeLabParameters.Celebrate, "Celebrations", LabParameterKind.Bool, true, "Show points floating up and confetti for what you do.", "Feel");
        yield return new LabParameter(VibeLabParameters.Budget, "Token budget per run", LabParameterKind.Text, "0",
                                      "Stop a run once it has used this many tokens (input, output and cache together); 0 for no limit.", "Runs");
        yield return new LabParameter(VibeLabParameters.PriceIn, "Input price ($ per million tokens)", LabParameterKind.Text, string.Empty,
                                      "Your model's input price: with the output price, runs show an estimate of what they cost as they go. Empty: tokens only, and the program's own cost at the end.", "Runs");
        yield return new LabParameter(VibeLabParameters.PriceOut, "Output price ($ per million tokens)", LabParameterKind.Text, string.Empty, "Your model's output price (see Input price).", "Runs");
        yield return new LabParameter(VibeLabParameters.Delay, "Interactive delay (seconds)", LabParameterKind.Text, "3", "How long the Interactive tool waits after a change before it runs the model.", "Feel");
    }

    protected override bool TryConvert(object? candidate, out VibeProject? value)
    {
        switch (candidate)
        {
            case VibeProject project:
                value = project;
                return true;
            case string text when text.StartsWith("vibe:", StringComparison.OrdinalIgnoreCase) && text.Length > 5:
                value = VibeLabSession.Kept.Load(text[5..].Trim());
                return value is not null;
            default:
                value = null;
                return false;
        }
    }

    public override bool TryParse(string text, out VibeProject? value)
    {
        string name = text.Trim();
        if (name.StartsWith("vibe:", StringComparison.OrdinalIgnoreCase)) name = name[5..].Trim();

        value = name.Length == 0 ? null : VibeLabSession.Kept.Load(name) ?? new VibeProject { Name = name };
        return value is not null;
    }
}

/// <summary>The names of the Vibe Lab's parameters, and their choices.</summary>
public static class VibeLabParameters
{
    public const string Program   = "program";
    public const string Model     = "model";
    public const string Effort    = "effort";
    public const string Folder    = "projectsFolder";
    public const string Celebrate = "celebrate";
    public const string Delay     = "interactiveDelay";
    public const string Budget    = "tokenBudget";
    public const string PriceIn   = "priceIn";
    public const string PriceOut  = "priceOut";

    public static readonly string[] Models  = ["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5", "claude-fable-5-2"];
    public static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];
    public static readonly string[] Licenses = ["(let the model pick)", "MIT", "Apache-2.0", "BSD-3-Clause", "GPL-3.0", "LGPL-3.0", "MPL-2.0", "Unlicense", "Proprietary"];
}

/// <summary>Vibes to start from (offered as prefabs and in the Library; the Lab itself starts blank).</summary>
public static class VibeSamples
{
    /// <summary>A sample: its name, one sentence about it, and how to make a fresh copy.</summary>
    public sealed record Sample(string Name, string Description, Func<VibeProject> Make);

    public static readonly IReadOnlyList<Sample> All =
    [
        new("PST Viewer", "A desktop viewer for Outlook PST archives: a main window, its menus and commands, a doc pane and a message control", PstViewer)
    ];

    /// <summary>A viewer of Outlook PST archives: a main window, its menus and their commands, a doc pane and a message control.</summary>
    public static VibeProject PstViewer()
    {
        var p = new VibeProject
                {
                    Name        = "PstViewer",
                    Description = "A fast, offline desktop viewer for Outlook PST archives, for people who need to find and export old mail without Outlook.\n- opens large and password-protected PSTs\n- search and filter by date\n- export messages as EML and MSG",
                    WorkScope   = "Read-only viewing and export. No sending mail, no syncing with servers.",
                    License     = "MIT",
                    Libraries   = ["XstReader.Api"]
                };

        VibeThing Add(string name, VibeMode mode, string kind, double x, double y, VibeThing? parent = null, string display = "", int layer = 2)
        {
            var t = new VibeThing { Name = name, DisplayName = display.Length > 0 ? display : VibeNames.Display(name), Mode = mode, Kind = kind, X = x, Y = y, Parent = parent?.Id, Layer = layer };
            p.Things.Add(t);
            return t;
        }

        var window  = Add("MainWindow", VibeMode.Gui, "Window", 30, 330, display: "Main Window");
        var menu    = Add("MainMenu", VibeMode.Menus, "Menu", 250, 200, window, "Menu");
        var file    = Add("FileMenu", VibeMode.Menus, "Submenu", 500, 40, menu, "File");
        var archive = Add("ArchiveMenu", VibeMode.Menus, "Submenu", 500, 200, menu, "Archive");
        var message = Add("MessageMenu", VibeMode.Menus, "Submenu", 500, 360, menu, "Message");
        foreach (string item in new[] { "New PST", "Open PST", "Open PST as Read-Only", "Close PST" }) Add(VibeNames.Identifier(item), VibeMode.Menus, "Item", 0, 0, file, item, 4).X = -1;
        foreach (string item in new[] { "Search Messages", "Filter by Date…", "Go to most recent", "Go to oldest unread" }) Add(VibeNames.Identifier(item), VibeMode.Menus, "Item", 0, 0, archive, item, 4).X = -1;
        foreach (string item in new[] { "Open in new window", "Save EML As…", "Export to MSG…" }) Add(VibeNames.Identifier(item), VibeMode.Menus, "Item", 0, 0, message, item, 4).X = -1;

        var pst = Add("PSTFile", VibeMode.Api, "Scope", 820, 40, display: "PST File");
        pst.Do       = "implement saving & loading\nensure works on PSTs with passwords and very large PSTs";
        pst.Dont     = "don't use a closed source or commercial package for this";
        pst.Priority = 2;
        pst.Tags     = ["formats"];
        var messages = Add("PstMessages", VibeMode.Api, "Property", 820, 330, display: "PST Messages");
        var control  = Add("EmailControl", VibeMode.Gui, "Control", 500, 520, display: "Email Message Control");
        var pane     = Add("PstDocPane", VibeMode.Gui, "Pane", 820, 520, window, "PST Doc Pane");
        menu.Status  = VibeStatus.Resolved;

        // the menu items are listed under their menus, not drawn
        int row = 0;
        foreach (var item in p.Things.Where(t => t.X < 0))
        {
            item.X = 1200;
            item.Y = 40 + row++ * 60;
        }

        p.Links.AddRange([
            new VibeLink { From = window.Id, To = menu.Id, Label = "contains" },
            new VibeLink { From = menu.Id, To = file.Id, Label = "has menu" },
            new VibeLink { From = menu.Id, To = archive.Id, Label = "has menu" },
            new VibeLink { From = menu.Id, To = message.Id, Label = "has menu" },
            new VibeLink { From = file.Id, To = pst.Id, Label = "commands targeting PST files" },
            new VibeLink { From = archive.Id, To = messages.Id, Label = "commands targeting messages" },
            new VibeLink { From = pst.Id, To = messages.Id, Label = "is an archive of" },
            new VibeLink { From = control.Id, To = messages.Id, Label = "is the UI for a single selected" },
            new VibeLink { From = pane.Id, To = messages.Id, Label = "is the UI for the list of" }
        ]);
        p.Ideas.Add("Dark mode for the message view");
        p.Ideas.Add("Drag messages out to Explorer as .eml");
        return p;
    }
}
