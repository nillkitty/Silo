using Newtonsoft.Json;

namespace Silo.Labs.Vibe;

/// <summary>The design modes of the Vibe Lab: each is a small, satisfying way of saying what the app being built is, one aspect at a time.</summary>
public enum VibeMode
{
    /// <summary>The console parameters, options and switches of the app.</summary>
    CliArgs,

    /// <summary>The API, MCP and REPL commands of the app.</summary>
    Api,

    /// <summary>The windows, panes and controls of the app.</summary>
    Gui,

    /// <summary>The app's top level menu bar.</summary>
    Menus,

    /// <summary>The state machines the app uses.</summary>
    StateMachine,

    /// <summary>The app's user-facing preferences and settings.</summary>
    Options
}

/// <summary>Whether a thing is still an idea or is done.</summary>
public enum VibeStatus
{
    Proposed,
    Building,
    Resolved
}

/// <summary>The kinds of typed context cue that tell the model about the person's preferences and priorities.</summary>
public enum VibeCueKind
{
    LetDo,
    IsNotDont,
    ConstScalar,
    ConstTuple,
    ConstList,
    Object,
    UseCase,
    Phase,
    Requirement,
    Demographic,
    NoLessThan,
    NoGreaterThan,
    Ask,
    Skip,
    Ignore,
    Important,
    Trivial,
    AbstractionOf,
    ImplementationFor,
    UplevelAlias,
    DownlevelAlias,
    LateralFrom,
    LateralTo
}

/// <summary>A typed context cue: a kind and its words.</summary>
public sealed class VibeCue
{
    public VibeCueKind Kind { get; set; }

    public string Text { get; set; } = string.Empty;

    public override string ToString() => $"{VibeCatalog.CueTitle(Kind)}: {Text}";
}

/// <summary>A relation between two things ("has menu", "is the UI for").</summary>
public sealed class VibeLink
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string From { get; set; } = string.Empty;

    public string To { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;
}

/// <summary>
///     A "thing" of the app being vibed: a command, a window, a menu item, a state, an option... Every tool of the Lab works on things: names,
///     priorities, do's and don'ts, tags, fixes. The model is asked to advance them.
/// </summary>
public sealed class VibeThing
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>The unique identifier-like name ("PSTFile").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>What a person calls it ("PST File").</summary>
    public string DisplayName { get; set; } = string.Empty;

    public VibeMode Mode { get; set; }

    /// <summary>The role in the mode (one of <see cref="VibeCatalog.Kinds" />: "Window", "Switch", "State"...).</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The id of the thing this is part of (a menu item's menu); null for a top-level thing.</summary>
    public string? Parent { get; set; }

    /// <summary>The abstraction layer (1, the app in a sentence, to 6, per-value detail).</summary>
    public int Layer { get; set; } = 2;

    public VibeStatus Status { get; set; }

    /// <summary>0 (not set) to 6: the face of the priority die.</summary>
    public int Priority { get; set; }

    /// <summary>What has to be done, one line each.</summary>
    public string Do { get; set; } = string.Empty;

    /// <summary>What not to do, what to avoid, what does not work, one line each.</summary>
    public string Dont { get; set; } = string.Empty;

    /// <summary>Quick ideas for later.</summary>
    public string Todo { get; set; } = string.Empty;

    public string? FsPath { get; set; }

    public bool Tracked { get; set; }

    /// <summary>A concept or base the concrete things share, not built (instantiated) directly: it adds no "exists" goal.</summary>
    public bool Abstract { get; set; }

    public List<string> Tags { get; set; } = [];

    public List<string> Libraries { get; set; } = [];

    public List<string> Attachments { get; set; } = [];

    public List<VibeCue> Cues { get; set; } = [];

    /// <summary>Runtime issues pasted in: exceptions, notes on screenshots.</summary>
    public string Fix { get; set; } = string.Empty;

    /// <summary>0 (not rated) to 5: how good the generated code was.</summary>
    public int Rating { get; set; }

    /// <summary>Whether a run continues the model's previous session for this thing.</summary>
    public bool Iterate { get; set; } = true;

    /// <summary>Whether changes the model makes in the code are read back into the thing.</summary>
    public bool TwoWay { get; set; }

    /// <summary>The model's last answer for this thing (its AST or summary).</summary>
    public string? Ast { get; set; }

    public string? SessionId { get; set; }

    public long Tokens { get; set; }

    public double Seconds { get; set; }

    public double CostUsd { get; set; }

    public int Runs { get; set; }

    public double X { get; set; }

    public double Y { get; set; }

    [JsonIgnore]
    public string Title => DisplayName.Length > 0 ? DisplayName : Name;

    public IEnumerable<string> DoLines => Lines(Do);

    public IEnumerable<string> DontLines => Lines(Dont);

    public static IEnumerable<string> Lines(string text) => text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    public override string ToString() => Title;
}

/// <summary>How the model takes part: whether it runs, what it may use, how far it may go on its own.</summary>
public sealed class VibeLlmSettings
{
    /// <summary>Whether the model is enabled and interacting with the content.</summary>
    public bool RunModel { get; set; } = true;

    /// <summary>The program that runs the model (Claude Code's <c>claude</c>).</summary>
    public string Command { get; set; } = "claude";

    public string Model { get; set; } = "claude-opus-5-5";

    public string Effort { get; set; } = "high";

    /// <summary>The MCP and local tools the model may use (Claude Code tool names: Read, Edit, Bash, mcp__silo__*...).</summary>
    public List<string> Tools { get; set; } = ["Read", "Edit", "Write", "Glob", "Grep"];

    /// <summary>The skills the model is told to use.</summary>
    public List<string> Skills { get; set; } = [];

    /// <summary>The person edits the code at the same time: the model re-reads before it writes and keeps its changes small.</summary>
    public bool Cowork { get; set; }

    /// <summary>BRB: the model codes while the person is away, without asking for permissions.</summary>
    public bool BreakMode { get; set; }

    /// <summary>The most turns a run may take.</summary>
    public int MaxTurns { get; set; } = 30;
}

/// <summary>A data source, schema, repo or project the vibe is connected to.</summary>
public sealed class VibeConnection
{
    public string Kind { get; set; } = "Folder";

    public string Path { get; set; } = string.Empty;

    public override string ToString() => $"{Kind}: {Path}";
}

/// <summary>A whole vibe: the app being built, its things and how they relate, the settings of the model, and the momentum of the person.</summary>
public sealed class VibeProject
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Layer 1: the app, its nature and its audience, in a sentence or two.</summary>
    public string Description { get; set; } = string.Empty;

    public string License { get; set; } = string.Empty;

    /// <summary>The limits of the project: what to avoid, lines not to cross, use cases to ignore.</summary>
    public string WorkScope { get; set; } = string.Empty;

    public List<string> Libraries { get; set; } = [];

    public List<string> Attachments { get; set; } = [];

    public List<VibeCue> Cues { get; set; } = [];

    public List<VibeConnection> Connections { get; set; } = [];

    public List<VibeThing> Things { get; set; } = [];

    public List<VibeLink> Links { get; set; } = [];

    /// <summary>Ideas typed with the To-do tool that are not things yet.</summary>
    public List<string> Ideas { get; set; } = [];

    public VibeLlmSettings Llm { get; set; } = new();

    /// <summary>The keys of the goals checked as met (see <see cref="VibeGoals" />).</summary>
    public List<string> MetGoals { get; set; } = [];

    /// <summary>Points earned by vibing (momentum: every action earns some).</summary>
    public int Xp { get; set; }

    /// <summary>The longest run of quick actions.</summary>
    public int BestCombo { get; set; }

    /// <summary>The folder the model works in: the first connected folder or repo.</summary>
    [JsonIgnore]
    public string? WorkingDirectory => Connections.FirstOrDefault(c => Directory.Exists(c.Path))?.Path;

    public VibeThing? Find(string? id) => id is null ? null : Things.FirstOrDefault(t => t.Id == id);

    public VibeThing? FindByName(string name) => Things.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
                                               ?? Things.FirstOrDefault(t => string.Equals(t.DisplayName, name, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<VibeThing> ChildrenOf(string? id) => Things.Where(t => t.Parent == id);

    public VibeProject Clone() => JsonConvert.DeserializeObject<VibeProject>(JsonConvert.SerializeObject(this)) ?? new VibeProject();

    public string ToJson() => JsonConvert.SerializeObject(this, Formatting.Indented);

    /// <summary>A name like <paramref name="stem" /> that no thing has yet.</summary>
    public string UniqueName(string stem, string? except = null)
    {
        stem = VibeNames.Identifier(stem);
        if (stem.Length == 0) stem = "Thing";
        bool Taken(string n) => Things.Any(t => t.Id != except && string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase));
        if (!Taken(stem)) return stem;

        for (int i = 2;; i++)
            if (!Taken(stem + i))
                return stem + i;
    }
}

/// <summary>Turns what people call things into names code can use, and back.</summary>
public static class VibeNames
{
    /// <summary>"PST file viewer" → "PstFileViewer"; an all-caps word stays as it is ("PST File" → "PSTFile").</summary>
    public static string Identifier(string text)
    {
        var result = new StringBuilder();
        foreach (string word in text.Split([' ', '-', '_', '.', '/', '\\', ':', '(', ')', '\'', '"', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            string clean = new(word.Where(char.IsLetterOrDigit).ToArray());
            if (clean.Length == 0) continue;

            result.Append(char.ToUpperInvariant(clean[0])).Append(clean[1..]);
        }

        if (result.Length > 0 && char.IsDigit(result[0])) result.Insert(0, '_');
        return result.ToString();
    }

    /// <summary>"PSTFile" → "PST File", "emailControl" → "Email Control".</summary>
    public static string Display(string name)
    {
        var result = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1])))) result.Append(' ');
            result.Append(i == 0 ? char.ToUpperInvariant(c) : c);
        }

        return result.ToString().Replace('_', ' ').Trim();
    }
}

/// <summary>One of the Vibe Tools: its icon, name and what it does.</summary>
public sealed record VibeTool(string Id, string IconKey, string Name, string Description, bool AppliesToThing);

/// <summary>A role a thing can have in a design mode, with its icon.</summary>
public sealed record VibeKind(string Name, string IconKey);

/// <summary>A design mode: its icon, its title and the kinds of thing it is made of.</summary>
public sealed record VibeModeInfo(VibeMode Mode, string IconKey, string Short, string Title, string Description, IReadOnlyList<VibeKind> Kinds);

/// <summary>A button of the toolbox that is not a tool: an LLM switch or a project setting.</summary>
public sealed record VibeItem(string Id, string IconKey, string Name, string Description);

/// <summary>An abstraction layer.</summary>
public sealed record VibeLayer(int Number, string IconKey, string Title, string Description);

/// <summary>Everything the Lab offers by name: the design modes and their kinds, the tools, the layers, the cues -- each with its icon.</summary>
public static class VibeCatalog
{
    public static readonly IReadOnlyList<VibeModeInfo> Modes =
    [
        new(VibeMode.CliArgs, "Icon018Keyboard", "CLI Args", "CLI Args", "Define console parameters, options and switches for the app",
            [new("Optional param", "Icon031Question"), new("Required param", "Icon011Flag"), new("Any parameter", "Token"), new("Switch", "Icon046Switch"), new("PSObject", "Cube"),
             new("Numeric", "Icon005Calculator"), new("String", "Literal"), new("Identifier", "Icon009IdCard"), new("Binary", "Icon002Binary")]),
        new(VibeMode.Api, "Icon001Api", "API/CLI", "API/CLI Commands", "Define API, MCP and REPL commands for the app",
            [new("Scope", "Folder17"), new("Command", "Command"), new("NavLink", "Link"), new("Property", "Property"), new("Events", "Icon014Event")]),
        new(VibeMode.Gui, "Icon049Window", "GUI", "GUI", "Design UI windows or controls for the app",
            [new("Window", "Icon049Window"), new("Pane", "Icon011Desktop"), new("Control", "Icon038Slider"), new("Resource", "Database5"), new("EventHandler", "Icon017Electric"), new("Command", "Command")]),
        new(VibeMode.Menus, "Icon028Menu", "Menus", "Menus", "Design the app's top level menu bar",
            [new("Menu", "Icon028Menu"), new("Submenu", "Submenu"), new("Item", "Hamburger"), new("Shortcut/Gesture", "Icon026Keyboard")]),
        new(VibeMode.StateMachine, "Icon223FlowChart", "State Machine", "State Machine", "Model state machines used in the app",
            [new("Enum", "Enum"), new("State", "Icon016Flag"), new("Effects", "Icon035MagicTool"), new("Transition", "Icon032RightArrow"), new("Transforms", "Icon211Exchange"),
             new("Initial", "Icon020Launch"), new("Constraint", "Icon020Lock"), new("Invalid", "Icon014Error")]),
        new(VibeMode.Options, "Icon050Toggle", "Options", "Options", "Design the app's user-facing preferences and settings",
            [new("Option", "Check"), new("Section", "Layers"), new("Radio Button", "Icon032Radio"), new("Arity Option", "Quantifier"), new("Number", "Sliders"), new("Text", "Icon042TextEdit")])
    ];

    public const string ToolNew          = "new";
    public const string ToolConnect      = "connect";
    public const string ToolNames        = "names";
    public const string ToolTodo         = "todo";
    public const string ToolPriority     = "priority";
    public const string ToolFind         = "find";
    public const string ToolDo           = "do";
    public const string ToolDont         = "dont";
    public const string ToolTrack        = "track";
    public const string ToolFix          = "fix";
    public const string ToolReveal       = "reveal";
    public const string ToolMeasure      = "measure";
    public const string ToolSurgery      = "surgery";
    public const string ToolInteractive  = "interactive";
    public const string ToolInterconnect = "interconnect";
    public const string ToolTag          = "tag";
    public const string ToolGenSpec      = "genspec";

    public static readonly IReadOnlyList<VibeTool> Tools =
    [
        new(ToolNew, "Icon001Add", "New Thing", "Creates a new thing. Just now. (Click the canvas.)", false),
        new(ToolConnect, "Icon029Plug", "Connect", "Connects to a data source, schema, repo or project", false),
        new(ToolNames, "Icon045Signboard", "Names", "Assigns unique names to your things (click a thing)", true),
        new(ToolTodo, "Icon012PushPin", "To-do", "Rapidly type ideas into future things (the To-do box, or click a thing)", true),
        new(ToolPriority, "Icon011Priority", "Priority", "Re-orders how important your things are (click raises, right-click lowers)", true),
        new(ToolFind, "Icon023Magnifier", "Find", "Your things or metadata about them", false),
        new(ToolDo, "Icon018Task", "Do", "Attaches what you need done to things", true),
        new(ToolDont, "Icon011Cancel", "Don't", "Attaches what not to do, what to avoid, what doesn't work to things", true),
        new(ToolTrack, "Icon016Favorite", "Track", "Tracks and untracks things on your favorites list", true),
        new(ToolFix, "Icon006BandAid", "Fix", "Fixes runtime issues by pasting in screenshots and exceptions (click a thing)", true),
        new(ToolReveal, "Icon019Flashlight", "Reveal", "Reveals the time and token spend (or lack thereof) on your things, visually", false),
        new(ToolMeasure, "Icon042Ruler", "Measure", "Summarizes high level counts and metrics of your project's scope", false),
        new(ToolSurgery, "Icon040Scalpel", "Surgery", "Slices around a thing to trim the fat or split off a separate thing", true),
        new(ToolInteractive, "Icon034Repair", "Interactive", "A tight loop with the model: every change to the selected thing runs it", false),
        new(ToolInterconnect, "Icon004Connection", "Interconnect", "Pairs things quickly (click two), with the relation between them", true),
        new(ToolTag, "Icon018PriceTag", "Tag", "Tags and untags things rapidly", true),
        new(ToolGenSpec, "Icon004AiAssistant", "Gen AI Spec", "Writes everything, up to the app's description, from an even more abstract prompt", false)
    ];

    public const string LlmRun      = "run-model";
    public const string LlmTools    = "llm-tools";
    public const string LlmSkills   = "llm-skills";
    public const string LlmCowork   = "cowork";
    public const string LlmBreak    = "break-mode";
    public const string LlmSettings = "llm-settings";

    public static readonly IReadOnlyList<VibeItem> LlmItems =
    [
        new(LlmRun, "Icon025PowerButton", "Run Model", "Whether the model is enabled and interacting with the content (click to turn it on or off)"),
        new(LlmTools, "Icon009Customize", "Tools", "Select model access to MCP and local tools"),
        new(LlmSkills, "Icon037Skill", "Skills", "Select model skills assignment"),
        new(LlmCowork, "Icon002Collaboration", "Cowork", "Enable simultaneous code access: you and the model edit at once"),
        new(LlmBreak, "Icon004CoffeeTime", "Break Mode", "BRB: the model codes while you're away, without asking"),
        new(LlmSettings, "Icon037Setting", "Settings", "Open the LLM settings (Parameters)")
    ];

    public static readonly IReadOnlyList<VibeItem> ProjectItems =
    [
        new("libraries", "Icon025Library", "Library/Pkg", "Configure the libraries, packages and dependencies you're targeting"),
        new("attach", "Icon085Attachment", "Attach File", "Attach existing images, diagrams, documentation or code files to the project"),
        new("cues", "Icon010StickyNote", "Project Cues", "Typed context cues that help the model understand your preferences and priorities"),
        new("license", "Icon011License", "License", "Pick a license, or let the model pick an appropriate one"),
        new("scope", "Icon045Telescope", "Work Scope", "The limits of the project: things to avoid, lines not to cross, use cases to ignore"),
        new("ast", "Icon016Heirarchy", "AST", "The abstract (and model-implemented) hierarchy")
    ];

    public static readonly IReadOnlyList<VibeLayer> Layers =
    [
        new(1, "Icon015Idea", "Layer 1", "Single top level brief description of the app, its nature, and audience"),
        new(2, "Icon021Layer", "Layer 2", "3-4 high level capabilities, features, components, uses"),
        new(3, "Icon019Hierarchy", "Layer 3", "3-15 details about how the high level areas relate"),
        new(4, "Icon030Package", "Layer 4", "8-16 named and implemented medium level components"),
        new(5, "Icon007Explosion", "Layer 5", "Explosion of layer 4 components into subcomponents"),
        new(6, "Icon023Microscope", "Layer 6", "Most detailed: per-type, per-value or per-static descriptions")
    ];

    /// <summary>The faces of the priority die, 0 (none) to 6.</summary>
    public static readonly string[] Dice = ["◻", "⚀", "⚁", "⚂", "⚃", "⚄", "⚅"];

    /// <summary>Relations offered by Interconnect.</summary>
    public static readonly string[] Relations = ["contains", "has menu", "is the UI for", "targets", "is an archive of", "calls", "raises", "configures", "depends on", "split from"];

    /// <summary>The icons of the cue kinds.</summary>
    public static readonly IReadOnlyDictionary<VibeCueKind, string> CueIcons = new Dictionary<VibeCueKind, string>
                                                                              {
                                                                                  [VibeCueKind.LetDo]             = "Icon006Checklist",
                                                                                  [VibeCueKind.IsNotDont]         = "Not",
                                                                                  [VibeCueKind.ConstScalar]       = "Literal",
                                                                                  [VibeCueKind.ConstTuple]        = "Sequence",
                                                                                  [VibeCueKind.ConstList]         = "Icon022ToDoList",
                                                                                  [VibeCueKind.Object]            = "Cube",
                                                                                  [VibeCueKind.UseCase]           = "Icon001UserEngagement",
                                                                                  [VibeCueKind.Phase]             = "Icon033Planning",
                                                                                  [VibeCueKind.Requirement]       = "Icon042Rules",
                                                                                  [VibeCueKind.Demographic]       = "Icon002Audience",
                                                                                  [VibeCueKind.NoLessThan]        = "Icon017Increase",
                                                                                  [VibeCueKind.NoGreaterThan]     = "Icon006Decrease",
                                                                                  [VibeCueKind.Ask]               = "Icon001Ask",
                                                                                  [VibeCueKind.Skip]              = "Icon016Delay",
                                                                                  [VibeCueKind.Ignore]            = "Icon011Close",
                                                                                  [VibeCueKind.Important]         = "Icon001Alert",
                                                                                  [VibeCueKind.Trivial]           = "Icon016Eraser",
                                                                                  [VibeCueKind.AbstractionOf]     = "Icon003Blueprint",
                                                                                  [VibeCueKind.ImplementationFor] = "Icon012EditCode",
                                                                                  [VibeCueKind.UplevelAlias]      = "ArrowUp",
                                                                                  [VibeCueKind.DownlevelAlias]    = "ArrowDown",
                                                                                  [VibeCueKind.LateralFrom]       = "Outdent",
                                                                                  [VibeCueKind.LateralTo]         = "Indent"
                                                                              };

    /// <summary>The cue kinds that state a goal (something that is met or not): they count toward the progress.</summary>
    public static readonly IReadOnlySet<VibeCueKind> GoalCues = new HashSet<VibeCueKind>
                                                                {
                                                                    VibeCueKind.LetDo, VibeCueKind.UseCase, VibeCueKind.Phase, VibeCueKind.Requirement, VibeCueKind.NoLessThan,
                                                                    VibeCueKind.NoGreaterThan, VibeCueKind.Important
                                                                };

    // icons of the Lab's other features, so each is drawn the same everywhere
    public const string IconGoals    = "Icon011Goal";
    public const string IconMomentum = "Icon003Trophy";
    public const string IconRun      = "Run";
    public const string IconResolve  = "Check";
    public const string IconThings   = "Icon019Research";
    public const string IconThing    = "Icon012Document";
    public const string IconToolbox  = "Icon086EditTool";
    public const string IconPrompt   = "Icon005DataAnalysis";

    public static VibeModeInfo Of(VibeMode mode) => Modes.First(m => m.Mode == mode);

    public static VibeTool Tool(string id) => Tools.First(t => t.Id == id);

    public static string IconOf(VibeThing thing) => Of(thing.Mode).Kinds.FirstOrDefault(k => k.Name == thing.Kind)?.IconKey ?? Of(thing.Mode).IconKey;

    public const string IconAbstract = "Icon003Blueprint";

    public static string CueIcon(VibeCueKind kind) => CueIcons.TryGetValue(kind, out string? key) ? key : "Icon010StickyNote";

    /// <summary>Every icon key the Lab uses (to check they all exist).</summary>
    public static IEnumerable<string> AllIconKeys() =>
        Modes.Select(m => m.IconKey).Concat(Modes.SelectMany(m => m.Kinds.Select(k => k.IconKey))).Concat(Tools.Select(t => t.IconKey)).Concat(LlmItems.Select(i => i.IconKey))
             .Concat(ProjectItems.Select(i => i.IconKey)).Concat(Layers.Select(l => l.IconKey)).Concat(CueIcons.Values)
             .Concat([IconGoals, IconMomentum, IconRun, IconResolve, IconThings, IconThing, IconToolbox, IconPrompt, IconAbstract])
             .Concat(VibeActivity.IconKeys);

    public static string CueTitle(VibeCueKind kind) => kind switch
    {
        VibeCueKind.LetDo             => "Let, Do",
        VibeCueKind.IsNotDont         => "Is not, Don't",
        VibeCueKind.ConstScalar       => "Const Scalar",
        VibeCueKind.ConstTuple        => "Const Tuple",
        VibeCueKind.ConstList         => "Const List",
        VibeCueKind.UseCase           => "Use Case",
        VibeCueKind.NoLessThan        => "No less than",
        VibeCueKind.NoGreaterThan     => "No greater than",
        VibeCueKind.AbstractionOf     => "Abstraction Of",
        VibeCueKind.ImplementationFor => "Implementation For",
        VibeCueKind.UplevelAlias      => "Uplevel Alias",
        VibeCueKind.DownlevelAlias    => "Downlevel Alias",
        VibeCueKind.LateralFrom       => "Lateral From",
        VibeCueKind.LateralTo         => "Lateral To",
        _                             => kind.ToString()
    };

    public static VibeCueKind? CueOf(string title) =>
        Enum.GetValues<VibeCueKind>().Cast<VibeCueKind?>().FirstOrDefault(k => string.Equals(CueTitle(k!.Value), title, StringComparison.OrdinalIgnoreCase) || string.Equals(k.ToString(), title, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One goal the project is measured against: where it comes from, what it says and whether it is met.</summary>
/// <param name="Key">Stable key (what <see cref="VibeProject.MetGoals" /> holds).</param>
/// <param name="Source">"Project", "Cue" or the thing's name.</param>
/// <param name="ThingId">The thing it belongs to; null for a project goal.</param>
/// <param name="Auto">True when it is met because its thing is resolved (not checked by hand).</param>
public sealed record VibeGoal(string Key, string Source, string Text, string IconKey, string? ThingId, bool Met, bool Auto);

/// <summary>
///     The goals of a project and how far along they are. Goals are: the bullet lines of the app's description ("- works offline", "[x] ..."),
///     the goal-like cues of the project (Let/Do, Use Case, Phase, Requirement, No less/greater than, Important), and for each thing its Do lines and
///     goal cues (or the thing itself when it has none). A goal is met when it is checked (by hand or by the model's assessment), or when its thing
///     is resolved.
/// </summary>
public static class VibeGoals
{
    /// <summary>The key of the goal that every concrete thing exists.</summary>
    public const string ConcreteKey = "things:concrete";

    public static IReadOnlyList<VibeGoal> Of(VibeProject p)
    {
        var met  = new HashSet<string>(p.MetGoals, StringComparer.Ordinal);
        var list = new List<VibeGoal>();

        foreach (string raw in p.Description.Split('\n'))
        {
            string line = raw.Trim();
            bool   box  = line.StartsWith("[ ]") || line.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
            if (!box && !(line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("• "))) continue;

            string text = (box ? line[3..] : line[2..]).Trim();
            if (text.Length == 0) continue;

            string key = "desc:" + text;
            list.Add(new VibeGoal(key, "Project", text, VibeCatalog.IconGoals, null, met.Contains(key) || line.StartsWith("[x]", StringComparison.OrdinalIgnoreCase), false));
        }

        foreach (var cue in p.Cues.Where(c => VibeCatalog.GoalCues.Contains(c.Kind) && c.Text.Trim().Length > 0))
        {
            string key = $"cue:{cue.Kind}:{cue.Text.Trim()}";
            list.Add(new VibeGoal(key, VibeCatalog.CueTitle(cue.Kind), cue.Text.Trim(), VibeCatalog.CueIcon(cue.Kind), null, met.Contains(key), false));
        }

        foreach (var t in p.Things)
        {
            bool resolved = t.Status == VibeStatus.Resolved;
            var  own      = new List<VibeGoal>();
            foreach (string line in t.DoLines)
            {
                string key = $"{t.Id}:do:{line}";
                own.Add(new VibeGoal(key, t.Name, line, "Icon018Task", t.Id, resolved || met.Contains(key), resolved && !met.Contains(key)));
            }

            foreach (var cue in t.Cues.Where(c => VibeCatalog.GoalCues.Contains(c.Kind) && c.Text.Trim().Length > 0))
            {
                string key = $"{t.Id}:cue:{cue.Kind}:{cue.Text.Trim()}";
                own.Add(new VibeGoal(key, t.Name, $"{VibeCatalog.CueTitle(cue.Kind)}: {cue.Text.Trim()}", VibeCatalog.CueIcon(cue.Kind), t.Id, resolved || met.Contains(key), resolved && !met.Contains(key)));
            }

            list.AddRange(own);
        }

        // one goal for the things themselves: every concrete (non-abstract) thing exists
        var concrete = p.Things.Where(t => !t.Abstract).ToList();
        if (concrete.Count > 0)
        {
            int  built = concrete.Count(t => t.Status == VibeStatus.Resolved);
            bool all   = built == concrete.Count;
            list.Add(new VibeGoal(ConcreteKey, "Project", $"Every concrete thing exists ({built} of {concrete.Count} built; abstract things don't count)", VibeCatalog.IconThings, null,
                                  all || met.Contains(ConcreteKey), all));
        }

        return list;
    }

    /// <summary>The share of the goals that are met, 0 to 1 (0 when there are none).</summary>
    public static double Progress(VibeProject p)
    {
        var goals = Of(p);
        return goals.Count == 0 ? 0 : goals.Count(g => g.Met) / (double)goals.Count;
    }
}
