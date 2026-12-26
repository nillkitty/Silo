using System.Threading;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Silo.Commanding;
using Silo.Ui.Windows;

namespace Silo.Labs.Vibe;

/// <summary>A burst of feedback for something the person did: points, and whether it deserves a big celebration.</summary>
public sealed record VibeCheer(string Text, int Points, bool Big, string? ThingId);

/// <summary>
///     One Vibe Lab window: the vibe (the project being built), the design mode, tool and layer at hand, what is selected, the model's runs, the
///     goals and how far along they are, and the person's momentum (points for every action).
/// </summary>
public sealed partial class VibeLabSession : LabSession<VibeProject>
{
    private static readonly LabSaved<VibeProject> Saved = new("vibe");

    /// <summary>Quick actions closer together than this make a combo.</summary>
    private static readonly TimeSpan ComboWindow = TimeSpan.FromSeconds(8);

    private readonly List<LabInspector> _inspectors;
    private readonly StringBuilder      _log = new();
    private readonly Debouncer          _interactive;
    private          VibeProject        _project = new();
    private          string             _savedName = string.Empty;
    private          bool               _dirty;
    private          bool               _started;
    private          string?            _selected;
    private          string?            _linkFrom;
    private          string?            _tool;
    private          VibeMode           _mode = VibeMode.Gui;
    private          string             _kind = "Window";
    private          int                _layer = 2;
    private          string             _find = string.Empty;
    private          bool               _reveal;
    private          bool               _interactiveOn;
    private          int                _combo;
    private          DateTime           _lastAction = DateTime.MinValue;
    private          CancellationTokenSource? _run;

    public VibeLabSession(VibeLab lab) : base(lab)
    {
        _interactive = new Debouncer(TimeSpan.FromSeconds(3), () =>
                                                              {
                                                                  if (_interactiveOn && Selected is { } t && !IsRunning) _ = RunAsync(t);
                                                              });
        _inspectors =
        [
            new VibeToolboxInspector(this),
            new VibeThingsInspector(this),
            new VibeThingInspector(this),
            new VibeGoalsInspector(this),
            new VibeScopeInspector(this),
            new VibeRunInspector(this)
        ];
        MakeParameterSets();
    }

    internal static LabSaved<VibeProject> Kept => Saved;

    public VibeProject Project => _project;

    public bool IsDirty => _dirty;

    public VibeMode Mode => _mode;

    public string Kind => _kind;

    public int Layer => _layer;

    /// <summary>The id of the Vibe Tool in hand (see <see cref="VibeCatalog.Tools" />), or null for plain selecting.</summary>
    public string? HeldTool => _tool;

    public VibeThing? Selected => _project.Find(_selected);

    /// <summary>The thing Interconnect starts from, while it waits for the second click.</summary>
    public VibeThing? LinkFrom => _project.Find(_linkFrom);

    public string FindText => _find;

    public bool Reveal => _reveal;

    public bool InteractiveOn => _interactiveOn;

    public bool IsRunning => _run is not null;

    public int Combo => _combo;

    public string Log => _log.ToString();

    public bool Celebrations => LabOf.Parameters[VibeLabParameters.Celebrate].Bool;

    /// <summary>The level the momentum points make: each level needs 100 more points than the one before.</summary>
    public int Level => LevelOf(_project.Xp).Level;

    /// <summary>How far into the level the points are, 0 to 1.</summary>
    public double LevelProgress => LevelOf(_project.Xp).Progress;

    /// <summary>The points still needed for the next level.</summary>
    public int ToNextLevel => LevelOf(_project.Xp).ToNext;

    public static (int Level, double Progress, int ToNext) LevelOf(int xp)
    {
        int level = 1, need = 100;
        while (xp >= need)
        {
            xp -= need;
            level++;
            need += 100;
        }

        return (level, xp / (double)need, need - xp);
    }

    /// <summary>The project changed (what the views draw).</summary>
    public event EventHandler? Changed;

    /// <summary>Things were added, removed or renamed, or the project was replaced: lists are made afresh.</summary>
    public event EventHandler? Loaded;

    public event EventHandler? SelectionChanged;

    /// <summary>The mode, kind, layer, tool in hand or an LLM switch changed (what the toolbox shows).</summary>
    public event EventHandler? ToolChanged;

    /// <summary>Something the person did deserves applause.</summary>
    public event EventHandler<VibeCheer>? Cheered;

    /// <summary>The model's log has more in it, or a run started or ended.</summary>
    public event EventHandler? LogChanged;

    public override VibeProject? CurrentValue => _project.Clone();

    public override string ValueText => string.IsNullOrWhiteSpace(_project.Name) ? string.Empty : "vibe:" + _project.Name;

    public override string Title => $"{LabOf.Name} - {(string.IsNullOrWhiteSpace(_project.Name) ? "Untitled" : _project.Name)}{(_dirty ? " *" : string.Empty)}";

    public override IReadOnlyList<LabInspector> Inspectors => _inspectors;

    public override int LayoutVersion => 2;

    /// <summary>A ribbon of labelled buttons (a tab for each menu) in place of the rows of icons.</summary>
    public override bool UseRibbon => true;

    private (double X, double Y, DateTime At)? _dropAt;

    /// <summary>A Library tile was dropped on the canvas here: the thing it adds goes where it was dropped.</summary>
    public void DropAt(double x, double y) => _dropAt = (x, y, DateTime.UtcNow);

    public void Say(string text) => Status = text;

    /// <summary>Each icon's accent is the colour of what it stands for (the Library's tiles and the ribbon too).</summary>
    public override System.Windows.Media.Brush? IconAccent(string? iconKey) => VibeColors.Of(iconKey);

    // ---- what the model is doing ----------------------------------------------------------------

    private readonly List<VibeActivity>                  _activity = new();
    private          VibeRunStats?                       _stats;
    private          System.Windows.Threading.DispatcherTimer? _ticker;
    private          string                              _runWhat = string.Empty;

    /// <summary>The steps of the current (or last) run: thinking, text, tools.</summary>
    public IReadOnlyList<VibeActivity> Activity => _activity;

    /// <summary>The current (or last) run's time, turns and tokens; null before the first run.</summary>
    public VibeRunStats? RunStats => _stats;

    /// <summary>What the current (or last) run works on.</summary>
    public string RunWhat => _runWhat;

    /// <summary>The model did something, or a second went by while it runs.</summary>
    public event EventHandler? ActivityChanged;

    private double Price(string name) => double.TryParse(LabOf.Parameters[name].Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out double p) ? p : 0;

    /// <summary>What the run costs: the program's own figure once it is done, else an estimate from the prices in the Lab's parameters; null when neither.</summary>
    public double? RunCost => _stats?.CostUsd ?? _stats?.Estimate(Price(VibeLabParameters.PriceIn), Price(VibeLabParameters.PriceOut));

    private long Budget => long.TryParse(LabOf.Parameters[VibeLabParameters.Budget].Text, out long b) ? Math.Max(0, b) : 0;

    /// <summary>The run in one line: time, turns, tokens and cost.</summary>
    public string RunSummary()
    {
        if (_stats is not { } s) return "No run yet";

        string k(long n) => n >= 10_000 ? $"{n / 1000.0:0}k" : n >= 1000 ? $"{n / 1000.0:0.#}k" : n.ToString();
        var text = new StringBuilder($"{(int)s.Elapsed.TotalMinutes}:{s.Elapsed.Seconds:00} · turn {s.Turns}{(s.MaxTurns > 0 ? $"/{s.MaxTurns}" : string.Empty)} · {k(s.Total)} tokens");
        if (s.Total > 0) text.Append($" (in {k(s.InputTokens)}, out {k(s.OutputTokens)}, cache {k(s.CacheReadTokens + s.CacheWriteTokens)})");
        if (Budget > 0) text.Append($" of {k(Budget)}");
        if (RunCost is { } cost) text.Append(s.CostUsd is null ? $" · ~${cost:0.00}" : $" · ${cost:0.000}");
        return text.ToString();
    }

    /// <summary>Starts noting a run's steps: returns what the runner calls with each step, and the stats it fills in.</summary>
    private (Action<VibeActivity> Note, VibeRunStats Stats) BeginActivity(string what)
    {
        _activity.Clear();
        _stats   = new VibeRunStats();
        _runWhat = what;
        long budget = Budget;
        _ticker?.Stop();
        _ticker      =  new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _ticker.Tick += (_, _) => ActivityChanged?.Invoke(this, EventArgs.Empty);
        _ticker.Start();
        Note(new VibeActivity(VibeActivity.Start, $"Asking the model about {what}…", VibeActivity.IconStart, DateTime.Now));

        var dispatcher = Application.Current.Dispatcher;
        var stats      = _stats;
        return (step => dispatcher.InvokeAsync(() =>
                                               {
                                                   if (_stats != stats) return;

                                                   Note(step);
                                                   if (budget > 0 && stats.Total > budget && _run is { IsCancellationRequested: false } run)
                                                   {
                                                       Note(new VibeActivity(VibeActivity.Error, $"Token budget reached ({stats.Total:N0} of {budget:N0}): stopped", VibeActivity.IconError, DateTime.Now));
                                                       run.Cancel();
                                                   }
                                               }), stats);
    }

    private void Note(VibeActivity step)
    {
        _activity.Add(step);
        if (step.Kind != VibeActivity.Thinking) Write($"  [{step.Kind}] {LabUi.Shorten(step.Text.ReplaceLineEndings(" "), 200)}");
        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EndActivity()
    {
        _ticker?.Stop();
        _ticker = null;
        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Marks a thing abstract (a concept or base, not built directly) or concrete.</summary>
    public void SetAbstract(VibeThing thing, bool on)
    {
        EditStructure(_ => thing.Abstract = on);
        Cheer(on ? "Abstract" : "Concrete", 3, thing);
    }

    public void ShowPane(string id) => Host?.ShowInspector(id);

    public void ShowThing() => ShowPane("thing");

    public void ShowParameters() => ShowPane("parameters");

    // ---- opening ---------------------------------------------------------------------------------

    protected override Task OpenValueAsync(VibeProject value)
    {
        Replace(value.Clone(), value.Name);
        return Task.CompletedTask;
    }

    /// <summary>A new window starts blank: the samples are prefabs (Subject ▸ New Vibe From) and in the Library.</summary>
    protected override Task OpenDefaultAsync()
    {
        if (!_started) Replace(Blank(), string.Empty);
        return Task.CompletedTask;
    }

    protected override void OnAttached()
    {
        if (!_started) _ = OpenDefaultAsync();
    }

    /// <summary>An empty vibe with the Lab's defaults for the model.</summary>
    public VibeProject Blank()
    {
        var p = new VibeProject();
        p.Llm.Command = LabOf.Parameters[VibeLabParameters.Program].Text is { Length: > 0 } program ? program : "claude";
        p.Llm.Model   = LabOf.Parameters[VibeLabParameters.Model].Text;
        p.Llm.Effort  = LabOf.Parameters[VibeLabParameters.Effort].Text;
        return p;
    }

    public void Replace(VibeProject project, string savedName, bool dirty = false)
    {
        _started   = true;
        _project   = project;
        _savedName = savedName;
        _dirty     = dirty;
        _selected  = null;
        _linkFrom  = null;
        Status     = project.Things.Count == 0 ? "A blank slate: pick a design mode and New Thing, type a To-do, or Gen AI Spec" : Summary();
        SyncParameters();
        Changed?.Invoke(this, EventArgs.Empty);
        Loaded?.Invoke(this, EventArgs.Empty);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        ToolChanged?.Invoke(this, EventArgs.Empty);
        RaisePartsChanged();
        RaiseValueChanged();
        RaiseActionsChanged();
        RaiseProblemsChanged();
    }

    // ---- editing ---------------------------------------------------------------------------------

    /// <summary>Changes the project in a way the lists need not be made again for (a box was typed in).</summary>
    public void Edit(Action<VibeProject> change) => Apply(change, false);

    /// <summary>Changes what the lists show (something added, removed, renamed or moved in the tree).</summary>
    public void EditStructure(Action<VibeProject> change) => Apply(change, true);

    private void Apply(Action<VibeProject> change, bool structure)
    {
        change(_project);
        _dirty = true;
        Changed?.Invoke(this, EventArgs.Empty);
        if (structure)
        {
            Loaded?.Invoke(this, EventArgs.Empty);
            RaisePartsChanged();
        }

        RaiseValueChanged();
        RaiseActionsChanged();
        RaiseProblemsChanged();
        if (_interactiveOn) _interactive.Poke();
    }

    /// <summary>Changes one of the model's settings or the project's: the toolbox and the Parameters pane follow.</summary>
    public void EditSettings(Action<VibeProject> change)
    {
        Edit(change);
        SyncParameters();
        ToolChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A thing was dragged: only the title shows it.</summary>
    public void Moved()
    {
        _dirty = true;
        RaiseValueChanged();
    }

    public string Summary()
    {
        var goals = VibeGoals.Of(_project);
        return $"{_project.Things.Count} thing(s), {_project.Links.Count} relation(s) · goals {goals.Count(g => g.Met)} of {goals.Count} met";
    }

    /// <summary>Points for what was just done; quick actions in a row make a combo that multiplies them.</summary>
    public void Cheer(string text, int points, VibeThing? thing = null, bool big = false)
    {
        var now = DateTime.UtcNow;
        _combo      = now - _lastAction <= ComboWindow ? _combo + 1 : 1;
        _lastAction = now;
        int gained = points * Math.Min(5, 1 + _combo / 3);
        int before = Level;
        _project.Xp        += gained;
        _project.BestCombo =  Math.Max(_project.BestCombo, _combo);
        bool levelled = Level > before;
        _dirty = true;
        Cheered?.Invoke(this, new VibeCheer(levelled ? $"Level {Level}! {text}" : _combo >= 3 ? $"{text} ×{_combo}" : text, gained, big || levelled, thing?.Id));
        Status = Summary();
    }

    public void SetMode(VibeMode mode)
    {
        _mode = mode;
        _kind = VibeCatalog.Of(mode).Kinds[0].Name;
        SyncParameters();
        ToolChanged?.Invoke(this, EventArgs.Empty);
        Status = VibeCatalog.Of(mode).Description;
    }

    public void SetKind(string kind)
    {
        _kind = kind;
        ToolChanged?.Invoke(this, EventArgs.Empty);
        if (_tool != VibeCatalog.ToolNew) UseTool(VibeCatalog.ToolNew);
        Status = $"Click the canvas to add a {kind}";
    }

    public void SetLayer(int layer)
    {
        _layer = Math.Clamp(layer, 1, 6);
        SyncParameters();
        ToolChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
        Status = $"{VibeCatalog.Layers[_layer - 1].Title}: {VibeCatalog.Layers[_layer - 1].Description}";
    }

    public void SetFind(string text)
    {
        _find = text.Trim();
        Changed?.Invoke(this, EventArgs.Empty);
        if (_find.Length > 0) Status = $"{_project.Things.Count(Matches)} thing(s) match '{_find}'";
    }

    /// <summary>Whether the thing matches what Find is looking for (its names, kind, tags, do's, don'ts, to-dos).</summary>
    public bool Matches(VibeThing thing)
    {
        if (_find.Length == 0) return true;

        return new[] { thing.Name, thing.DisplayName, thing.Kind, thing.Do, thing.Dont, thing.Todo, thing.Fix, string.Join(' ', thing.Tags), thing.Mode.ToString() }
            .Any(s => s.Contains(_find, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Turns one of the LLM switches of the toolbox on or off, or opens its settings.</summary>
    public void UseLlmItem(string id)
    {
        switch (id)
        {
            case VibeCatalog.LlmRun:
                EditSettings(p => p.Llm.RunModel = !p.Llm.RunModel);
                Status = _project.Llm.RunModel ? "The model is on: Run asks it to advance things" : "The model is off: Run puts the prompt on the clipboard instead";
                break;
            case VibeCatalog.LlmCowork:
                EditSettings(p => p.Llm.Cowork = !p.Llm.Cowork);
                Status = _project.Llm.Cowork ? "Cowork on: the model re-reads files before it changes them, as you edit too" : "Cowork off";
                break;
            case VibeCatalog.LlmBreak:
                EditSettings(p => p.Llm.BreakMode = !p.Llm.BreakMode);
                Status = _project.Llm.BreakMode ? "Break Mode on: the model will not ask for permissions (each run asks you to confirm first)" : "Break Mode off";
                break;
            default:
                ShowParameters();
                Status = "The vibe's LLM settings are in Parameters, under the vibe";
                break;
        }
    }

    public void UseProjectItem(string id)
    {
        switch (id)
        {
            case "attach":
                AttachToProject();
                break;
            case "cues":
                ShowPane("goals");
                break;
            case "ast":
                ShowPane("things");
                break;
            default:
                ShowParameters();
                Status = "The vibe's libraries, license and work scope are in Parameters, under the vibe";
                break;
        }
    }

    public void AttachToProject()
    {
        var dialog = new OpenFileDialog { Title = "Attach images, diagrams, documentation or code to the vibe", Multiselect = true };
        if (dialog.ShowDialog() != true) return;

        EditSettings(p => p.Attachments.AddRange(dialog.FileNames.Where(f => !p.Attachments.Contains(f, StringComparer.OrdinalIgnoreCase))));
        Cheer($"Attached {dialog.FileNames.Length} file(s)", 5 * dialog.FileNames.Length);
    }

    /// <summary>Picks up a Vibe Tool (or puts it down when it is already in hand). Tools that act at once (Connect, Measure...) do so.</summary>
    public void UseTool(string id)
    {
        switch (id)
        {
            case VibeCatalog.ToolConnect:
                Connect();
                return;
            case VibeCatalog.ToolMeasure:
                ShowPane("scope");
                Status = Measure().Replace('\n', ' ');
                Cheer("Measured", 2);
                return;
            case VibeCatalog.ToolReveal:
                _reveal = !_reveal;
                if (_reveal) ShowPane("scope");
                SyncParameters();
                Changed?.Invoke(this, EventArgs.Empty);
                ToolChanged?.Invoke(this, EventArgs.Empty);
                Status = _reveal ? "Revealing spend: the hotter the card, the more time and tokens went into it" : "Spend hidden";
                return;
            case VibeCatalog.ToolInteractive:
                _interactiveOn = !_interactiveOn;
                SyncParameters();
                ToolChanged?.Invoke(this, EventArgs.Empty);
                Status = _interactiveOn ? $"Interactive: every change to the selected thing runs the model {Delay.TotalSeconds:0} s later. Paste screenshots and exceptions with Fix." : "Interactive loop off";
                if (_interactiveOn) ShowPane("run");
                return;
            case VibeCatalog.ToolGenSpec:
                GenSpec();
                return;
        }

        HoldTool(_tool == id ? null : id);
        Status = _tool is null ? "Select, drag and double-click things" : VibeCatalog.Tool(id).Description;

        // a tool that works on things applies at once to the selected one (except the two-click Interconnect)
        if (_tool is not null && VibeCatalog.Tool(_tool).AppliesToThing && _tool != VibeCatalog.ToolInterconnect && Selected is { } thing &&
            Keyboard.FocusedElement is not System.Windows.Controls.TextBox)
            ApplyTool(thing, false);
    }

    private TimeSpan Delay => TimeSpan.FromSeconds(double.TryParse(LabOf.Parameters[VibeLabParameters.Delay].Text, out double s) ? Math.Clamp(s, 0.5, 60) : 3);

    /// <summary>Puts a tool in hand (null: none); the window's Tool selector follows.</summary>
    private void HoldTool(string? id)
    {
        _tool     = id;
        _linkFrom = null;
        SyncActiveTool();
        ToolChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Select(string? id)
    {
        if (_selected == id) return;

        _selected = id;
        SetActivePart(id);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
        RaiseActionsChanged();
    }

    /// <summary>The canvas was clicked where there is no thing.</summary>
    public void ClickEmpty(double x, double y)
    {
        if (_tool == VibeCatalog.ToolNew) AddThing(x, y);
        else Select(null);
    }

    /// <summary>A thing was clicked: the tool in hand applies to it, else it is selected.</summary>
    public void ClickThing(VibeThing thing, bool secondary)
    {
        Select(thing.Id);
        if (_tool is not null && VibeCatalog.Tool(_tool).AppliesToThing) ApplyTool(thing, secondary);
    }

    public VibeThing AddThing(double? x = null, double? y = null, string? name = null, VibeThing? parent = null, VibeMode? mode = null, string? kind = null)
    {
        if (x is null && _dropAt is { } drop)
        {
            _dropAt = null;
            if (DateTime.UtcNow - drop.At < TimeSpan.FromSeconds(30)) (x, y) = (drop.X, drop.Y); // a template may have asked for its values first
        }

        var    m       = mode ?? _mode;
        string k       = kind ?? (mode is null ? _kind : VibeCatalog.Of(m).Kinds[0].Name);
        int    count   = _project.Things.Count;
        string display = name ?? (k.Contains('/') ? k[..k.IndexOf('/')] : k);
        var thing = new VibeThing
                    {
                        Name        = _project.UniqueName(display),
                        DisplayName = name ?? string.Empty,
                        Mode        = m,
                        Kind        = k,
                        Layer       = _layer,
                        Parent      = parent?.Id ?? (Selected is { } s && s.Mode == m && s.Kind != k ? s.Id : null),
                        X           = x ?? 40 + count % 5 * 210,
                        Y           = y ?? 40 + count / 5 * 120
                    };
        EditStructure(p => p.Things.Add(thing));
        Select(thing.Id);
        Cheer($"New {k}", 10, thing);
        return thing;
    }

    public void DeleteThing(VibeThing thing)
    {
        EditStructure(p =>
                      {
                          p.Things.Remove(thing);
                          p.Links.RemoveAll(l => l.From == thing.Id || l.To == thing.Id);
                          foreach (var child in p.Things.Where(t => t.Parent == thing.Id)) child.Parent = thing.Parent;
                      });
        Select(null);
        Status = $"Removed {thing.Name}";
    }

    public void SetStatus(VibeThing thing, VibeStatus status)
    {
        if (thing.Status == status) return;

        EditStructure(_ => thing.Status = status);
        if (status == VibeStatus.Resolved) Cheer($"{thing.Title} resolved", 50, thing, true);
    }

    /// <summary>Renames a thing; returns what is wrong with the name, or null.</summary>
    public string? Rename(VibeThing thing, string name)
    {
        string id = VibeNames.Identifier(name);
        if (id.Length == 0) return "A thing needs a name with letters or digits";
        if (_project.Things.Any(t => t != thing && string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase))) return $"'{id}' is taken: names are unique";

        EditStructure(_ =>
                      {
                          thing.Name = id;
                          if (thing.DisplayName.Length == 0 || name.Contains(' ')) thing.DisplayName = name.Trim() == id ? VibeNames.Display(id) : name.Trim();
                      });
        return null;
    }

    // ---- the tools -------------------------------------------------------------------------------

    /// <summary>Uses a tool on one thing without picking it up (from the thing's menu or pane).</summary>
    public void ApplyToolOnce(string tool, VibeThing thing)
    {
        string? held = _tool;
        _tool = tool;
        try
        {
            ApplyTool(thing, false);
        }
        finally
        {
            _tool = held;
        }
    }

    public void ApplyTool(VibeThing thing, bool secondary)
    {
        switch (_tool)
        {
            case VibeCatalog.ToolNames:
                if (LabUi.Ask("Names", $"A unique name for this {thing.Kind} (spaces make a display name too):", thing.DisplayName.Length > 0 ? thing.DisplayName : thing.Name) is { } name)
                {
                    string? error = Rename(thing, name);
                    if (error is null) Cheer($"Named {thing.Name}", 5, thing);
                    else Status = error;
                }

                break;
            case VibeCatalog.ToolTodo:
                if (LabUi.Ask("To-do", $"A to-do for {thing.Title}, for later:") is { Length: > 0 } todo)
                {
                    Edit(_ => thing.Todo = Append(thing.Todo, todo));
                    Cheer("To-do pinned", 5, thing);
                }

                break;
            case VibeCatalog.ToolPriority:
                Edit(_ => thing.Priority = (thing.Priority + (secondary ? 6 : 1)) % 7);
                Cheer($"Priority {thing.Priority}", 3, thing);
                break;
            case VibeCatalog.ToolDo:
                if (LabUi.Ask("Do", $"What has to be done for {thing.Title}?") is { Length: > 0 } line)
                {
                    Edit(_ => thing.Do = Append(thing.Do, line));
                    Cheer("Do", 8, thing);
                }

                break;
            case VibeCatalog.ToolDont:
                if (LabUi.Ask("Don't", $"What should {thing.Title} avoid, or what doesn't work?") is { Length: > 0 } dont)
                {
                    Edit(_ => thing.Dont = Append(thing.Dont, dont));
                    Cheer("Don't", 8, thing);
                }

                break;
            case VibeCatalog.ToolTrack:
                EditStructure(_ => thing.Tracked = !thing.Tracked);
                Cheer(thing.Tracked ? "Tracked" : "Untracked", 2, thing);
                break;
            case VibeCatalog.ToolFix:
                PasteFix(thing);
                break;
            case VibeCatalog.ToolSurgery:
                Surgery(thing);
                break;
            case VibeCatalog.ToolInterconnect:
                if (_linkFrom is null || _linkFrom == thing.Id)
                {
                    _linkFrom = thing.Id;
                    Changed?.Invoke(this, EventArgs.Empty);
                    Status = $"Interconnect: now click what {thing.Title} relates to";
                }
                else if (_project.Find(_linkFrom) is { } from)
                {
                    _linkFrom = null;
                    Interconnect(from, thing);
                }

                break;
            case VibeCatalog.ToolTag:
                if (LabUi.Ask("Tag", $"Tags for {thing.Title} (comma separated; -tag removes one):", string.Join(", ", thing.Tags)) is { } tags)
                {
                    Edit(_ => thing.Tags = ApplyTags(thing.Tags, tags));
                    Cheer("Tagged", 4, thing);
                }

                break;
        }
    }

    private static string Append(string text, string line) => text.Trim().Length == 0 ? line.Trim() : text.TrimEnd() + "\n" + line.Trim();

    /// <summary>The tags after typing <paramref name="typed" />: the words typed are the tags, a "-word" removes one, a "+word" keeps the others.</summary>
    public static List<string> ApplyTags(List<string> current, string typed)
    {
        var  words    = typed.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        bool additive = words.Count > 0 && words.All(w => w.StartsWith('-') || w.StartsWith('+'));
        var  result   = additive ? new List<string>(current) : [];
        foreach (string word in words)
        {
            if (word.StartsWith('-')) result.RemoveAll(t => string.Equals(t, word[1..], StringComparison.OrdinalIgnoreCase));
            else if (!result.Contains(word.TrimStart('+'), StringComparer.OrdinalIgnoreCase)) result.Add(word.TrimStart('+'));
        }

        return result;
    }

    public void Interconnect(VibeThing from, VibeThing to, string? label = null)
    {
        if (label is null)
        {
            int button = PromptDialog.Show("Interconnect", $"{from.Title} … {to.Title}", [..VibeCatalog.Relations.Take(5), "Other…"]).Button;
            label = button switch
            {
                >= 0 and < 5 => VibeCatalog.Relations[button],
                5            => LabUi.Ask("Interconnect", $"How does {from.Title} relate to {to.Title}?", "relates to"),
                _            => null
            };
        }

        if (string.IsNullOrWhiteSpace(label)) return;

        EditStructure(p => p.Links.Add(new VibeLink { From = from.Id, To = to.Id, Label = label.Trim() }));
        Cheer($"{from.Title} {label} {to.Title}", 12, to);
    }

    /// <summary>Takes a screenshot or an exception from the clipboard into the thing's Fix.</summary>
    public void PasteFix(VibeThing thing)
    {
        try
        {
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Silo", "Vibe", "Screenshots");
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, $"{thing.Name}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
                using (var stream = File.Create(file))
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    encoder.Save(stream);
                }

                string? note = LabUi.Ask("Fix", "What is wrong in the screenshot? (optional)");
                Edit(_ =>
                     {
                         thing.Attachments.Add(file);
                         thing.Fix = Append(thing.Fix, $"See screenshot {file}" + (string.IsNullOrWhiteSpace(note) ? string.Empty : ": " + note));
                     });
                Cheer("Screenshot pasted", 10, thing);
                return;
            }

            string text = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
            if (LabUi.Ask("Fix", "Paste the exception or describe the runtime issue:", text.Trim()) is { Length: > 0 } issue)
            {
                Edit(_ => thing.Fix = Append(thing.Fix, issue));
                Cheer("Issue captured", 10, thing);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
        {
            Status = "Could not read the clipboard: " + ex.Message;
        }
    }

    /// <summary>Trims a thing's fat (repeats, empty lines) or splits some of its do's off into a thing of its own.</summary>
    public void Surgery(VibeThing thing)
    {
        var    lines  = thing.DoLines.ToList();
        string list   = lines.Count == 0 ? "(no Do lines)" : string.Join("\n", lines.Select((l, i) => $"{i + 1}. {l}"));
        int    choice = PromptDialog.Show("Surgery", $"{thing.Title}\n\n{list}", ["Split off…", "Trim the fat", "Cancel"]).Button;
        if (choice == 1)
        {
            int before = thing.Do.Length + thing.Dont.Length + thing.Todo.Length + thing.Tags.Count + thing.Attachments.Count;
            Edit(_ =>
                 {
                     thing.Do          = string.Join("\n", thing.DoLines.Distinct(StringComparer.OrdinalIgnoreCase));
                     thing.Dont        = string.Join("\n", thing.DontLines.Distinct(StringComparer.OrdinalIgnoreCase));
                     thing.Todo        = string.Join("\n", VibeThing.Lines(thing.Todo).Distinct(StringComparer.OrdinalIgnoreCase));
                     thing.Tags        = thing.Tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                     thing.Attachments = thing.Attachments.Where(a => File.Exists(a) || !Path.IsPathRooted(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                     if (thing.Status == VibeStatus.Resolved) thing.Fix = string.Empty;
                 });
            int after = thing.Do.Length + thing.Dont.Length + thing.Todo.Length + thing.Tags.Count + thing.Attachments.Count;
            Cheer(after < before ? "Trimmed" : "Already lean", after < before ? 8 : 1, thing);
            return;
        }

        if (choice != 0) return;

        string? pick = LabUi.Ask("Split off", "Which Do lines go to the new thing? (numbers, e.g. 2,3; empty for none)", lines.Count > 1 ? $"{lines.Count}" : string.Empty);
        if (pick is null) return;

        string? name = LabUi.Ask("Split off", "What is the new thing called?", thing.Title + " Part");
        if (string.IsNullOrWhiteSpace(name)) return;

        var take = pick.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out int n) ? n - 1 : -1).Where(n => n >= 0 && n < lines.Count).ToHashSet();
        var part = new VibeThing
                   {
                       Name        = _project.UniqueName(name),
                       DisplayName = name.Trim(),
                       Mode        = thing.Mode,
                       Kind        = thing.Kind,
                       Layer       = Math.Min(6, thing.Layer + 1),
                       Priority    = thing.Priority,
                       Parent      = thing.Parent,
                       Do          = string.Join("\n", lines.Where((_, i) => take.Contains(i))),
                       Dont        = thing.Dont,
                       Tags        = [..thing.Tags],
                       X           = thing.X + 40,
                       Y           = thing.Y + 110
                   };
        EditStructure(p =>
                      {
                          thing.Do = string.Join("\n", lines.Where((_, i) => !take.Contains(i)));
                          p.Things.Add(part);
                          p.Links.Add(new VibeLink { From = part.Id, To = thing.Id, Label = "split from" });
                      });
        Select(part.Id);
        Cheer($"Split off {part.Title}", 15, part, true);
    }

    /// <summary>Connects a folder, repo, schema or project file: the first folder is where the model works.</summary>
    public void Connect()
    {
        int choice = PromptDialog.Show("Connect", "Connect to what?", ["Folder or repo…", "File (schema, project, data)…", "URL…", "Cancel"]).Button;
        VibeConnection? connection = null;
        switch (choice)
        {
            case 0:
                var folder = new OpenFolderDialog { Title = "The folder or repo the app is built in" };
                if (folder.ShowDialog() == true) connection = new VibeConnection { Kind = Directory.Exists(Path.Combine(folder.FolderName, ".git")) ? "Repo" : "Folder", Path = folder.FolderName };
                break;
            case 1:
                var file = new OpenFileDialog { Title = "A schema, project or data file", Filter = "All files|*.*|Projects|*.csproj;*.sln;*.slnx;package.json;Cargo.toml;pyproject.toml|Schemas|*.json;*.xsd;*.sql;*.graphql;*.proto" };
                if (file.ShowDialog() == true) connection = new VibeConnection { Kind = KindOf(file.FileName), Path = file.FileName };
                break;
            case 2:
                if (LabUi.Ask("Connect", "The address of the data source or API:", "https://") is { Length: > 8 } url) connection = new VibeConnection { Kind = "URL", Path = url.Trim() };
                break;
        }

        if (connection is null) return;

        EditSettings(p => p.Connections.Add(connection));
        Cheer($"Connected {connection.Kind}", 15);
    }

    private static string KindOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".csproj" or ".sln" or ".slnx" or ".fsproj" or ".vcxproj" => "Project",
        ".xsd" or ".sql" or ".graphql" or ".proto"                => "Schema",
        _                                                         => Path.GetFileName(file) is "package.json" or "Cargo.toml" or "pyproject.toml" ? "Project" : "File"
    };

    /// <summary>The counts and metrics of the project's scope.</summary>
    public string Measure()
    {
        var p     = _project;
        var goals = VibeGoals.Of(p);
        var text  = new StringBuilder();
        text.AppendLine($"Goals: {goals.Count(g => g.Met)} of {goals.Count} met ({VibeGoals.Progress(p):P0})");
        text.AppendLine($"{p.Things.Count} things · {p.Links.Count} relations · {p.Ideas.Count + p.Things.Sum(t => VibeThing.Lines(t.Todo).Count())} to-dos");
        text.AppendLine($"{p.Things.Count(t => t.Status == VibeStatus.Proposed)} proposed · {p.Things.Count(t => t.Status == VibeStatus.Building)} building · {p.Things.Count(t => t.Status == VibeStatus.Resolved)} resolved");
        foreach (var mode in VibeCatalog.Modes)
        {
            int n = p.Things.Count(t => t.Mode == mode.Mode);
            if (n > 0) text.AppendLine($"{mode.Title}: {n} ({string.Join(", ", p.Things.Where(t => t.Mode == mode.Mode).GroupBy(t => t.Kind).Select(g => $"{g.Count()} {g.Key}"))})");
        }

        text.AppendLine($"{p.Things.Sum(t => t.DoLines.Count())} do's · {p.Things.Sum(t => t.DontLines.Count())} don'ts · {p.Things.Count(t => t.Fix.Length > 0)} open fixes · {p.Things.Count(t => t.Tracked)} tracked");
        text.AppendLine($"By layer: {string.Join("  ", Enumerable.Range(1, 6).Select(l => $"L{l}: {p.Things.Count(t => t.Layer == l)}"))}");
        text.AppendLine($"Spend: {p.Things.Sum(t => t.Tokens):N0} tokens · {p.Things.Sum(t => t.Seconds) / 60:0.#} min · ${p.Things.Sum(t => t.CostUsd):0.00} · {p.Things.Sum(t => t.Runs)} runs");
        text.Append($"Momentum: {p.Xp} points (level {Level}) · best combo ×{p.BestCombo}");
        return text.ToString();
    }

    /// <summary>Adds a to-do typed into the To-do box: it waits in Things ▸ To-do until it is made a thing.</summary>
    public void AddIdea(string idea)
    {
        idea = idea.Trim();
        if (idea.Length == 0) return;

        EditStructure(p => p.Ideas.Add(idea));
        Cheer("To-do pinned", 4);
        Status = $"Pinned to Things ▸ To-do ({_project.Ideas.Count}); double-click it there to make it a {_kind}";
    }

    /// <summary>Makes a to-do into a thing of the current mode and kind.</summary>
    public void Promote(string idea)
    {
        EditStructure(p => p.Ideas.Remove(idea));
        var thing = AddThing(name: idea.Length > 40 ? idea[..40] : idea);
        if (idea.Length > 40) Edit(_ => thing.Do = idea);
    }

    // ---- goals -----------------------------------------------------------------------------------

    public void SetGoalMet(VibeGoal goal, bool met)
    {
        if (goal.Auto && !met) return;

        EditStructure(p =>
                      {
                          p.MetGoals.Remove(goal.Key);
                          if (met) p.MetGoals.Add(goal.Key);
                      });
        if (met) Cheer($"Goal met: {LabUi.Shorten(goal.Text, 30)}", 20, _project.Find(goal.ThingId), VibeGoals.Progress(_project) >= 1);
    }

    /// <summary>Adds a goal: a Requirement cue of the project.</summary>
    public void AddGoal(string text)
    {
        if (text.Trim().Length == 0) return;

        EditStructure(p => p.Cues.Add(new VibeCue { Kind = VibeCueKind.Requirement, Text = text.Trim() }));
        Cheer("Goal set", 5);
    }

    /// <summary>Asks the model which goals the code in the project folder meets now.</summary>
    public async Task AssessGoalsAsync()
    {
        if (_run is not null) return;

        var goals = VibeGoals.Of(_project);
        if (goals.Count == 0)
        {
            Status = "There are no goals yet: add bullet lines to the description, Requirement cues, or Do lines on things";
            return;
        }

        var prompt = new StringBuilder();
        prompt.AppendLine("Look at the code in the current folder and decide which of these goals of the app it meets now. Do not change any file.");
        prompt.AppendLine("Answer with one JSON object and nothing else: { \"met\": [\"key\", ...] } listing the keys of the goals that are met.");
        prompt.AppendLine();
        foreach (var g in goals) prompt.AppendLine($"- key `{g.Key}`: {g.Text}{(g.ThingId is not null ? $" (part of {g.Source})" : string.Empty)}");

        if (!_project.Llm.RunModel || VibeRunner.Locate(_project.Llm) is null)
        {
            LabUi.Copy(prompt.ToString());
            Status = "The model is off or not found: the assessment prompt is on the clipboard";
            return;
        }

        string? folder   = EnsureFolder();
        var     settings = JsonConvert.DeserializeObject<VibeLlmSettings>(JsonConvert.SerializeObject(_project.Llm))!;
        settings.Tools     = ["Read", "Glob", "Grep"];
        settings.BreakMode = false;
        _run               = new CancellationTokenSource();
        ShowPane("run");
        Write("◎ Assessing the goals against the code…");
        RaiseActionsChanged();
        try
        {
            var (note, stats) = BeginActivity("the goals");
            var result = await VibeRunner.RunAsync(settings, prompt.ToString(), folder, null, true, null, _run.Token, note, stats);
            int start  = result.Text.IndexOf('{'), end = result.Text.LastIndexOf('}');
            if (!result.Ok || start < 0 || end <= start)
            {
                Write(result.Text);
                Status = "The assessment did not come back as JSON: see the Run pane";
                return;
            }

            var keys   = (JObject.Parse(result.Text[start..(end + 1)])["met"] as JArray)?.Select(k => k.ToString()).ToHashSet() ?? [];
            int before = goals.Count(g => g.Met);
            EditStructure(p => p.MetGoals = goals.Where(g => keys.Contains(g.Key) || (p.MetGoals.Contains(g.Key) && !g.Auto)).Select(g => g.Key).ToList());
            int after = VibeGoals.Of(_project).Count(g => g.Met);
            Write($"◎ {after} of {goals.Count} goals met ({after - before:+#;-#;0})");
            if (after > before) Cheer($"{after - before} goal(s) met", 15 * (after - before), big: true);
        }
        catch (JsonException ex)
        {
            Write("The assessment's JSON does not read: " + ex.Message);
        }
        finally
        {
            EndActivity();
            _run.Dispose();
            _run = null;
            RaiseActionsChanged();
            LogChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---- the model -------------------------------------------------------------------------------

    public void Write(string line)
    {
        _log.AppendLine(line);
        LogChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearLog()
    {
        _log.Clear();
        LogChanged?.Invoke(this, EventArgs.Empty);
    }

    public void StopRun() => _run?.Cancel();

    /// <summary>
    ///     The folder the model works in: the first connected folder; a vibe with none gets a new folder named for it in the Lab's projects
    ///     folder (connected, so later runs use it too).
    /// </summary>
    public string? EnsureFolder()
    {
        if (_project.WorkingDirectory is { } existing) return existing;

        string root = LabOf.Parameters[VibeLabParameters.Folder].Text;
        if (root.Trim().Length == 0) return null;

        string name   = VibeNames.Identifier(_project.Name.Length > 0 ? _project.Name : "Vibe" + DateTime.Now.ToString("yyyyMMddHHmm"));
        string folder = Path.Combine(root, name);
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Write($"Could not make the project folder {folder}: {ex.Message}");
            return null;
        }

        EditSettings(p => p.Connections.Insert(0, new VibeConnection { Kind = "Folder", Path = folder }));
        Write($"The vibe had no folder: made and connected {folder}");
        return folder;
    }

    public string PromptFor(VibeThing? thing) => VibePrompt.ForThing(_project, thing, _project.WorkingDirectory);

    /// <summary>Asks the model to advance <paramref name="thing" /> (the whole project when null).</summary>
    public async Task RunAsync(VibeThing? thing)
    {
        if (_run is not null) return;

        if (!_project.Llm.RunModel || VibeRunner.Locate(_project.Llm) is null)
        {
            string copy = PromptFor(thing);
            LabUi.Copy(copy);
            Status = _project.Llm.RunModel ? $"'{_project.Llm.Command}' was not found: the prompt is on the clipboard" : "Run Model is off: the prompt is on the clipboard";
            Write($"--- prompt for {thing?.Name ?? "the project"} (copied) ---\n{copy}");
            return;
        }

        if (_project.Llm.BreakMode && !LabUi.Confirm("Break Mode lets the model change files and run commands without asking. Run it?", "Vibe Lab")) return;

        string? folder = EnsureFolder();
        string  prompt = VibePrompt.ForThing(_project, thing, folder);
        _run = new CancellationTokenSource();
        ShowPane("run");
        if (thing is not null && thing.Status == VibeStatus.Proposed) EditStructure(_ => thing.Status = VibeStatus.Building);
        Write($"▶ {thing?.Name ?? "Project"} · {_project.Llm.Model}{(thing?.Iterate == true && thing.SessionId is not null ? " · iterating" : string.Empty)} · {folder}");
        RaiseActionsChanged();
        LogChanged?.Invoke(this, EventArgs.Empty);
        Status = $"The model is working on {thing?.Title ?? "the project"}…";
        try
        {
            var dispatcher    = Application.Current.Dispatcher;
            var (note, stats) = BeginActivity(thing?.Title ?? "the project");
            var result = await VibeRunner.RunAsync(_project.Llm, prompt, folder, thing?.Iterate == true ? thing.SessionId : null, true,
                                                   line => dispatcher.InvokeAsync(() => Write("  " + line)), _run.Token, note, stats);
            Write(result.Text);
            Write($"■ {(result.Ok ? "done" : "failed")} · {result.Tokens:N0} tokens · {result.Seconds:0.#}s{(result.CostUsd > 0 ? $" · ${result.CostUsd:0.000}" : string.Empty)}");
            if (thing is not null)
                Edit(_ =>
                     {
                         thing.Runs++;
                         thing.Tokens  += result.Tokens;
                         thing.Seconds += result.Seconds;
                         thing.CostUsd += result.CostUsd;
                         if (result.SessionId is not null) thing.SessionId = result.SessionId;
                         if (result.Ok) thing.Ast = result.Text;
                     });
            Status = result.Ok ? $"The model advanced {thing?.Title ?? "the project"}: rate it in Feedback, check goals in Goals" : "The model run failed: see the Run pane";
            if (result.Ok) Cheer($"{thing?.Title ?? "Project"} advanced", 25, thing, true);
        }
        finally
        {
            EndActivity();
            _run.Dispose();
            _run = null;
            RaiseActionsChanged();
            LogChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Gen AI Spec: writes the whole design from an abstract prompt.</summary>
    public void GenSpec()
    {
        string? idea = LabUi.Ask("Gen AI Spec", "Describe the app as abstractly as you like (\"an offline viewer for Outlook PST archives\"):", _project.Description);
        if (string.IsNullOrWhiteSpace(idea)) return;

        _ = GenSpecAsync(idea);
    }

    public async Task GenSpecAsync(string idea)
    {
        if (_run is not null) return;

        string prompt = VibePrompt.ForSpec(_project, idea);
        if (VibeRunner.Locate(_project.Llm) is null || !_project.Llm.RunModel)
        {
            LabUi.Copy(prompt);
            Write("--- spec prompt (copied): paste the model's JSON answer with Paste Spec ---\n" + prompt);
            Status = "The spec prompt is on the clipboard: paste the model's JSON answer with Paste Spec";
            return;
        }

        _run = new CancellationTokenSource();
        ShowPane("run");
        Write("Generating a spec…");
        RaiseActionsChanged();
        try
        {
            var (note, stats) = BeginActivity("a spec");
            var result = await VibeRunner.RunAsync(_project.Llm, prompt, _project.WorkingDirectory, null, false, null, _run.Token, note, stats);
            if (!result.Ok)
            {
                Write(result.Text);
                Status = "The spec could not be generated: see the Run pane";
                return;
            }

            MergeSpec(result.Text);
        }
        finally
        {
            EndActivity();
            _run.Dispose();
            _run = null;
            RaiseActionsChanged();
            LogChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Merges a design the model wrote as JSON.</summary>
    public void MergeSpec(string text)
    {
        try
        {
            int added = 0;
            EditStructure(p => added = VibeSpec.Merge(p, text));
            SyncParameters();
            Write($"Added {added} thing(s) from the spec");
            Cheer($"{added} things conjured", 10 + added * 5, big: true);
        }
        catch (FormatException ex)
        {
            Write(ex.Message);
            Status = ex.Message;
        }
    }

    private void PasteSpec()
    {
        string text = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
        if (text.Length == 0) Status = "The clipboard has no text";
        else MergeSpec(text);
    }

    // ---- keeping ---------------------------------------------------------------------------------

    private void SaveProject()
    {
        string? name = _project.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = LabUi.Ask("Save vibe", "What is the app called?", "MyApp");
            if (string.IsNullOrWhiteSpace(name)) return;
        }

        Status = Save(name.Trim());
    }

    public string Save(string name)
    {
        try
        {
            if (_savedName.Length > 0 && !string.Equals(_savedName, name, StringComparison.OrdinalIgnoreCase) && Saved.Exists(_savedName)) Saved.Delete(_savedName);

            _project.Name = name;
            Saved.Save(name, _project);
            _savedName = name;
            _dirty     = false;
            SyncParameters();
            RaiseValueChanged();
            RaiseActionsChanged();
            return $"Kept {name} in the Silo";
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    private void NewProject()
    {
        if (_dirty && !LabUi.Confirm("This vibe has changes that are not kept in the Silo. Start a new one anyway?", "Vibe Lab")) return;

        Replace(Blank(), string.Empty);
    }

    public void OpenSaved(string name)
    {
        if (_dirty && !LabUi.Confirm("This vibe has changes that are not kept in the Silo. Open another anyway?", "Vibe Lab")) return;

        if (Saved.Load(name) is not { } project)
        {
            Status = $"The Silo keeps no vibe called '{name}'";
            return;
        }

        Replace(project, name);
        RememberRecent(name);
    }

    private void OpenSample(Func<VibeProject> make)
    {
        if (_dirty && !LabUi.Confirm("This vibe has changes that are not kept in the Silo. Open the sample anyway?", "Vibe Lab")) return;

        Replace(make(), string.Empty, true);
    }

    protected override bool RecentOnOpen => false;

    public override bool LibraryOpensWithWindow => true;

    public override Task OpenRecentAsync(string text)
    {
        OpenSaved(text);
        return Task.CompletedTask;
    }

    public override IReadOnlyList<LabLibrarySection> LibrarySections(string filter)
    {
        bool Wanted(string name) => filter.Length == 0 || name.Contains(filter, StringComparison.OrdinalIgnoreCase);

        var kept = Saved.Names().Where(Wanted)
                        .Select(name => new LabLibraryEntry(name, "Vibe", null, "Flask", () => OpenSaved(name), name == _savedName, ToolTip: "Double-click to open", Delete: () => Saved.Delete(name)))
                        .ToList();
        var samples = VibeSamples.All.Where(s => Wanted(s.Name))
                                 .Select(s => new LabLibraryEntry(s.Name, "Sample", null, "Flask", () => OpenSample(s.Make), false, true, s.Description))
                                 .ToList();
        return [new("In the Silo", "Database5", kept, Note: Saved.IsAvailable ? null : "No Silo is open"), new("Samples", "Flask", samples, true)];
    }

    protected override IEnumerable<LabProblem> Validate()
    {
        foreach (var group in _project.Things.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            yield return new LabProblem(LabProblemSeverity.Error, "Names", $"{group.Count()} things are called '{group.Key}'", group.First().Id, () => Select(group.First().Id));

        foreach (var thing in _project.Things.Where(t => t.Fix.Length > 0 && t.Status != VibeStatus.Resolved))
        {
            string id = thing.Id;
            yield return new LabProblem(LabProblemSeverity.Warning, "Fix", $"{thing.Title} has a runtime issue to fix", id, () => Select(id));
        }

        if (_project.Things.Count > 0 && _project.Description.Length == 0)
            yield return new LabProblem(LabProblemSeverity.Info, "Layer 1", "The app has no description yet: the model works better with one (Parameters ▸ the vibe ▸ Description)", null, ShowParameters);
    }

    // ---- actions ---------------------------------------------------------------------------------

    public override IEnumerable<ProvidedCommand> GlobalActions
    {
        get
        {
            yield return ProvidedCommand.From("new-vibe", "_New Vibe", NewProject, "TbNew", null, "Start a new, blank vibe");
            yield return ProvidedCommand.From("show-toolbox", "Show _Toolbox", () => ShowPane("toolbox"), VibeCatalog.IconToolbox, null, "The design modes, Vibe Tools, layers and LLM switches");
            yield return ProvidedCommand.From("show-goals", "Show _Goals", () => ShowPane("goals"), VibeCatalog.IconGoals, null, "The goals and how far along they are");
        }
    }

    public override IEnumerable<ProvidedCommand> ContextActions
    {
        get
        {
            yield return ProvidedCommand.From("add-thing", "_New Thing", () => AddThing(), VibeCatalog.Tool(VibeCatalog.ToolNew).IconKey, null, $"Add a {_kind} (or pick New Thing and click the canvas)") with { Gesture = "Ctrl+N" };
            yield return ProvidedCommand.From("run", IsRunning ? "_Stop" : "_Run", () =>
                                                                                  {
                                                                                      if (IsRunning) StopRun();
                                                                                      else _ = RunAsync(Selected);
                                                                                  }, VibeCatalog.IconRun, null,
                                              "Ask the model to advance the selected thing (or the whole project)") with { Gesture = "F5" };
            yield return ProvidedCommand.From("resolve", "Re_solve", () => SetStatus(Selected!, VibeStatus.Resolved), VibeCatalog.IconResolve, () => Selected is { Status: not VibeStatus.Resolved },
                                              "Mark the selected thing done");
            yield return ProvidedCommand.From("delete-thing", "_Delete Thing", () => DeleteThing(Selected!), "TbDelete", () => Selected is not null, "Remove the selected thing and its relations") with { Gesture = "Delete" };
        }
    }

    public override IEnumerable<ProvidedCommand> ValueActions
    {
        get
        {
            yield return ProvidedCommand.From("save", "_Save Vibe", SaveProject, "TbSave", () => Saved.IsAvailable, "Keep the vibe in the Silo") with { Gesture = "Ctrl+S" };
            yield return ProvidedCommand.From("copy-json", "Copy as _JSON", () =>
                                                                            {
                                                                                LabUi.Copy(_project.ToJson());
                                                                                Status = "Copied the vibe as JSON";
                                                                            }, "TbCopy", null, "Put the whole vibe as JSON on the clipboard");
            yield return ProvidedCommand.From("paste-spec", "_Paste Spec", PasteSpec, "TbPaste", null, "Merge a JSON design the model wrote (from the clipboard)");
        }
    }

    // ---- terminal --------------------------------------------------------------------------------

    public override IReadOnlyList<LabTerminalCommand> TerminalCommands =>
    [
        new("measure", "measure                  counts and metrics of the project", _ => Done(Measure())),
        new("goals", "goals                    the goals and whether each is met", _ => Done(string.Join('\n', VibeGoals.Of(_project).Select(g => $"[{(g.Met ? "x" : " ")}] {g.Source}: {g.Text}")))),
        new("new", "new <name>               add a thing of the current mode and kind", call => Done(call.Rest.Length == 0 ? "new <name>" : $"Added {AddThing(name: call.Rest).Name}")),
        new("mode", "mode <cli|api|gui|menus|state|options>  pick the design mode", call => Done(ModeCommand(call.Rest))),
        new("do", "do <thing> <text>        attach what has to be done", call => Done(Attach(call.Args, (t, s) => t.Do = Append(t.Do, s)))),
        new("dont", "dont <thing> <text>      attach what to avoid", call => Done(Attach(call.Args, (t, s) => t.Dont = Append(t.Dont, s)))),
        new("tag", "tag <thing> <tags>       tag (or -untag) a thing", call => Done(Attach(call.Args, (t, s) => t.Tags = ApplyTags(t.Tags, s)))),
        new("link", "link <from> <to> <label> interconnect two things", call => Done(LinkCommand(call.Args))),
        new("todo", "todo <text>              pin a to-do for later", call => Done(TodoCommand(call.Rest))),
        new("prompt", "prompt [thing]           what the model would be asked", call => Done(PromptFor(call.Rest.Length == 0 ? Selected : _project.FindByName(call.Rest)))),
        new("run", "run [thing]              ask the model to advance a thing (or the project)", call => RunCommand(call.Rest)),
        new("save", "save [name]              keep the vibe in the Silo", call => Done(Save(call.Rest.Length > 0 ? call.Rest : _project.Name.Length > 0 ? _project.Name : "Vibe"))),
        new("open", "open <name>              open a vibe kept in the Silo", call => Done(OpenCommand(call.Rest))),
        new("json", "json                     the vibe as JSON", _ => Done(_project.ToJson()))
    ];

    private static Task<string?> Done(string? text) => Task.FromResult(text);

    private string ModeCommand(string word)
    {
        var mode = word.ToLowerInvariant() switch
        {
            "cli" or "args" or "cliargs" => VibeMode.CliArgs,
            "api" or "mcp" or "repl"     => VibeMode.Api,
            "gui" or "ui"                => VibeMode.Gui,
            "menu" or "menus"            => VibeMode.Menus,
            "state" or "states" or "sm"  => VibeMode.StateMachine,
            "options" or "settings"      => VibeMode.Options,
            _                            => (VibeMode?)null
        };
        if (mode is null) return "mode <cli|api|gui|menus|state|options>";

        SetMode(mode.Value);
        return $"{VibeCatalog.Of(mode.Value).Title}: {string.Join(", ", VibeCatalog.Of(mode.Value).Kinds.Select(k => k.Name))}";
    }

    private string Attach(IReadOnlyList<string> args, Action<VibeThing, string> change)
    {
        if (args.Count < 2) return "<thing> <text>";
        if (_project.FindByName(args[0]) is not { } thing) return $"There is no thing '{args[0]}'.";

        Edit(_ => change(thing, string.Join(' ', args.Skip(1))));
        Cheer("✓", 5, thing);
        return $"{thing.Name}: ok";
    }

    private string LinkCommand(IReadOnlyList<string> args)
    {
        if (args.Count < 3) return "link <from> <to> <label>";
        if (_project.FindByName(args[0]) is not { } from) return $"There is no thing '{args[0]}'.";
        if (_project.FindByName(args[1]) is not { } to) return $"There is no thing '{args[1]}'.";

        Interconnect(from, to, string.Join(' ', args.Skip(2)));
        return $"{from.Name} {string.Join(' ', args.Skip(2))} {to.Name}";
    }

    private string TodoCommand(string idea)
    {
        AddIdea(idea);
        return $"{_project.Ideas.Count} to-do(s) pinned";
    }

    private async Task<string?> RunCommand(string name)
    {
        var thing = name.Length == 0 ? Selected : _project.FindByName(name);
        if (name.Length > 0 && thing is null) return $"There is no thing '{name}'.";

        await RunAsync(thing);
        return Status;
    }

    private string OpenCommand(string name)
    {
        if (name.Length == 0) return "Which one? open <name>";

        OpenSaved(name);
        return Status;
    }

    protected override void OnDispose()
    {
        _run?.Cancel();
        _interactive.Cancel();
    }

    public override UIElement BuildMainView() => new VibeView(this);
}
