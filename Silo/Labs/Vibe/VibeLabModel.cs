using Newtonsoft.Json;
using Silo.Commanding;

namespace Silo.Labs.Vibe;

// The Vibe Lab as a model (see LabModel.cs):
//   subject     a vibe (VibeProject): prefabs are the samples, templates start one from an idea
//   parts       its things, nested as they are designed; one part type per design mode, with a prefab for each kind
//   tools       the Vibe Tools (New Thing, Names, To-do, Priority, Do, Don't, ...)
//   aspects     Prompt and Goals (of the vibe), Thing (of the active part)
//   parameters  the Lab's (defaults, feel), the vibe's (LLM and project settings), the window's (design mode, layer, reveal, interactive)
public sealed partial class VibeLabSession
{
    private const string SubjectId = "vibe";

    private LabParameterSet _vibeSet   = null!;
    private LabParameterSet _canvasSet = null!;
    private bool            _syncing;

    protected override string SubjectNoun => "vibe";

    // ---- parameters ------------------------------------------------------------------------------

    private void MakeParameterSets()
    {
        _vibeSet = LabParameterSet.Transient(LabOf.Id, "subject", "Vibe",
                                             [
                                                 new LabParameter("runModel", "Run model", LabParameterKind.Bool, true, "Whether the model is enabled and interacting with the content. Off: Run puts the prompt on the clipboard.", "LLM"),
                                                 new LabParameter("program", "Program", LabParameterKind.Text, "claude", "The model's command-line program (Claude Code).", "LLM"),
                                                 new LabParameter("model", "Model", LabParameterKind.Choice, VibeLabParameters.Models[0], "The model that advances this vibe.", "LLM", VibeLabParameters.Models),
                                                 new LabParameter("effort", "Effort", LabParameterKind.Choice, "high", "How hard the model thinks.", "LLM", VibeLabParameters.Efforts),
                                                 new LabParameter("maxTurns", "Max turns", LabParameterKind.Text, "30", "The most turns one run may take.", "LLM"),
                                                 new LabParameter("tools", "Tools", LabParameterKind.Lines, new[] { "Read", "Edit", "Write", "Glob", "Grep" },
                                                                  "The MCP and local tools the model may use, one per line (Claude Code tool names: Read, Edit, Bash, mcp__silo__*…).", "LLM"),
                                                 new LabParameter("skills", "Skills", LabParameterKind.Lines, Array.Empty<string>(), "Skills the model is told to use, one per line.", "LLM"),
                                                 new LabParameter("cowork", "Cowork", LabParameterKind.Bool, false, "You edit the code at the same time: the model re-reads files before it changes them.", "LLM"),
                                                 new LabParameter("breakMode", "Break mode", LabParameterKind.Bool, false, "BRB: the model codes while you are away, without permission prompts (each run asks you first).", "LLM"),
                                                 new LabParameter("name", "Name", LabParameterKind.Text, string.Empty, "What the app is called (also its folder's name).", "Project"),
                                                 new LabParameter("description", "Description (layer 1)", LabParameterKind.Lines, Array.Empty<string>(),
                                                                  "The app, its nature and its audience. Lines that start with \"- \" are goals: they count toward the progress.", "Project"),
                                                 new LabParameter("workScope", "Work scope", LabParameterKind.Lines, Array.Empty<string>(), "Things to avoid, lines not to cross, use cases to ignore.", "Project"),
                                                 new LabParameter("license", "License", LabParameterKind.Choice, VibeLabParameters.Licenses[0], "The app's license.", "Project", VibeLabParameters.Licenses),
                                                 new LabParameter("libraries", "Libraries", LabParameterKind.Lines, Array.Empty<string>(), "Libraries, packages and dependencies you're targeting, one per line.", "Project"),
                                                 new LabParameter("attachments", "Attached files", LabParameterKind.Lines, Array.Empty<string>(), "Images, diagrams, documentation or code the model should read.", "Project"),
                                                 LabParameter.Link(ProvidedCommand.From("vibe-attach", "Attach File…", AttachToProject, VibeCatalog.ProjectItems[1].IconKey, null, "Attach files to the vibe"), group: "Project"),
                                                 new LabParameter("connections", "Connected", LabParameterKind.Lines, Array.Empty<string>(),
                                                                  "Folders, repos, schemas and sources, one per line as Kind: path. The first folder is where the model works.", "Project"),
                                                 LabParameter.Link(ProvidedCommand.From("vibe-connect", "Connect…", Connect, VibeCatalog.Tool(VibeCatalog.ToolConnect).IconKey, null, "Connect a folder, repo, schema or project"), group: "Project")
                                             ]);
        _vibeSet.Changed += OnVibeParameterChanged;

        _canvasSet = LabParameterSet.Transient(LabOf.Id, "instance", "Canvas",
                                               [
                                                   new LabParameter("mode", "Design mode", LabParameterKind.Choice, VibeCatalog.Of(VibeMode.Gui).Title, "What new things are designed as.", "Canvas",
                                                                    VibeCatalog.Modes.Select(m => m.Title).ToList()),
                                                   new LabParameter("layer", "Abstraction layer", LabParameterKind.Choice, VibeCatalog.Layers[1].Title,
                                                                    "The layer shown in full; deeper things are listed in their parent's card.", "Canvas", VibeCatalog.Layers.Select(l => l.Title).ToList()),
                                                   new LabParameter("reveal", "Reveal spend", LabParameterKind.Bool, false, "Color the things by the time and tokens spent on them.", "Canvas"),
                                                   new LabParameter("interactive", "Interactive", LabParameterKind.Bool, false, "Run the model on the selected thing after each change to it.", "Canvas")
                                               ]);
        _canvasSet.Changed += OnCanvasParameterChanged;
    }

    protected override IEnumerable<LabParameterSource> ExtraParameterSources()
    {
        yield return new LabParameterSource(LabOwner.Subject, string.IsNullOrWhiteSpace(_project.Name) ? "Vibe" : _project.Name, _vibeSet, false);
        yield return new LabParameterSource(LabOwner.Instance, "Canvas", _canvasSet, true);
    }

    /// <summary>Puts the parameters to what the vibe and the window hold now.</summary>
    private void SyncParameters()
    {
        if (_vibeSet is null) return;

        _syncing = true;
        try
        {
            var p = _project;
            _vibeSet["runModel"].Value    = p.Llm.RunModel;
            _vibeSet["program"].Value     = p.Llm.Command;
            _vibeSet["model"].Value       = p.Llm.Model;
            _vibeSet["effort"].Value      = p.Llm.Effort;
            _vibeSet["maxTurns"].Value    = p.Llm.MaxTurns.ToString();
            _vibeSet["tools"].Value       = p.Llm.Tools.ToArray();
            _vibeSet["skills"].Value      = p.Llm.Skills.ToArray();
            _vibeSet["cowork"].Value      = p.Llm.Cowork;
            _vibeSet["breakMode"].Value   = p.Llm.BreakMode;
            _vibeSet["name"].Value        = p.Name;
            _vibeSet["description"].Value = p.Description.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            _vibeSet["workScope"].Value   = p.WorkScope.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            _vibeSet["license"].Value     = p.License.Length == 0 ? VibeLabParameters.Licenses[0] : p.License;
            _vibeSet["libraries"].Value   = p.Libraries.ToArray();
            _vibeSet["attachments"].Value = p.Attachments.ToArray();
            _vibeSet["connections"].Value = p.Connections.Select(c => c.ToString()).ToArray();
            _vibeSet.Title                = string.IsNullOrWhiteSpace(p.Name) ? "Vibe" : p.Name;

            _canvasSet["mode"].Value        = VibeCatalog.Of(_mode).Title;
            _canvasSet["layer"].Value       = VibeCatalog.Layers[_layer - 1].Title;
            _canvasSet["reveal"].Value      = _reveal;
            _canvasSet["interactive"].Value = _interactiveOn;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnVibeParameterChanged(LabParameter? parameter)
    {
        if (_syncing || parameter is null) return;

        Application.Current?.Dispatcher.InvokeAsync(() =>
                                                    {
                                                        var p = _project;
                                                        switch (parameter.Name)
                                                        {
                                                            case "runModel": p.Llm.RunModel = parameter.Bool; break;
                                                            case "program": p.Llm.Command = parameter.Text.Trim(); break;
                                                            case "model": p.Llm.Model = parameter.Text; break;
                                                            case "effort": p.Llm.Effort = parameter.Text; break;
                                                            case "maxTurns": p.Llm.MaxTurns = int.TryParse(parameter.Text, out int n) ? Math.Clamp(n, 1, 500) : 30; break;
                                                            case "tools": p.Llm.Tools = Clean(parameter.Lines); break;
                                                            case "skills": p.Llm.Skills = Clean(parameter.Lines); break;
                                                            case "cowork": p.Llm.Cowork = parameter.Bool; break;
                                                            case "breakMode": p.Llm.BreakMode = parameter.Bool; break;
                                                            case "name": p.Name = parameter.Text.Trim(); break;
                                                            case "description": p.Description = string.Join("\n", parameter.Lines).Trim(); break;
                                                            case "workScope": p.WorkScope = string.Join("\n", parameter.Lines).Trim(); break;
                                                            case "license": p.License = parameter.Text == VibeLabParameters.Licenses[0] ? string.Empty : parameter.Text; break;
                                                            case "libraries": p.Libraries = Clean(parameter.Lines); break;
                                                            case "attachments": p.Attachments = Clean(parameter.Lines); break;
                                                            case "connections": p.Connections = Clean(parameter.Lines).Select(ReadConnection).ToList(); break;
                                                        }

                                                        Edit(_ => { });
                                                        ToolChanged?.Invoke(this, EventArgs.Empty);
                                                    });
    }

    private static List<string> Clean(IEnumerable<string> lines) => lines.Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static VibeConnection ReadConnection(string line)
    {
        int colon = line.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 ? new VibeConnection { Kind = line[..colon].Trim(), Path = line[(colon + 2)..].Trim() } : new VibeConnection { Kind = Directory.Exists(line) ? "Folder" : "File", Path = line };
    }

    private void OnCanvasParameterChanged(LabParameter? parameter)
    {
        if (_syncing || parameter is null) return;

        Application.Current?.Dispatcher.InvokeAsync(() =>
                                                    {
                                                        switch (parameter.Name)
                                                        {
                                                            case "mode" when VibeCatalog.Modes.FirstOrDefault(m => m.Title == parameter.Text) is { } m:
                                                                SetMode(m.Mode);
                                                                break;
                                                            case "layer" when VibeCatalog.Layers.FirstOrDefault(l => l.Title == parameter.Text) is { } l:
                                                                SetLayer(l.Number);
                                                                break;
                                                            case "reveal" when parameter.Bool != _reveal:
                                                                UseTool(VibeCatalog.ToolReveal);
                                                                break;
                                                            case "interactive" when parameter.Bool != _interactiveOn:
                                                                UseTool(VibeCatalog.ToolInteractive);
                                                                break;
                                                        }
                                                    });
    }

    // ---- subject: the vibe -----------------------------------------------------------------------

    protected override IEnumerable<LabSubjectType> DefineSubjectTypes()
    {
        var prefabs = VibeSamples.All.Select(s => new LabPrefab(VibeNames.Identifier(s.Name).ToLowerInvariant(), s.Name, s.Make().ToJson(), s.Description, "Flask", "Samples")).ToList();
        var templates = new List<LabTemplate>
                        {
                            new("idea", "App from an idea", "{{name}}|{{kind}}|{{description}}",
                                [
                                    new("name", "What the app is called", "MyApp"),
                                    new("kind", "What kind of app it is", "Desktop app", ["Desktop app", "CLI tool", "Web API", "MCP server", "Library", "Web app"]),
                                    new("description", "The app, its nature and its audience, in a sentence", "")
                                ], "A blank vibe with its name, kind and layer 1 description", VibeCatalog.Layers[0].IconKey)
                        };
        yield return new LabSubjectType(SubjectId, "Vibe", "Flask", "An app being designed and built with the model", prefabs, templates);
    }

    protected override Task OnNewSubjectAsync(LabSubjectType type, string content)
    {
        if (content.TrimStart().StartsWith('{'))
        {
            Replace(JsonConvert.DeserializeObject<VibeProject>(content) ?? Blank(), string.Empty, true);
            return Task.CompletedTask;
        }

        var    f = content.Split('|');
        string At(int i) => i < f.Length ? f[i].Trim() : string.Empty;
        var    p = Blank();
        p.Name        = At(0);
        p.Description = At(2);
        if (At(1).Length > 0) p.Cues.Add(new VibeCue { Kind = VibeCueKind.Object, Text = "The app is a " + At(1) });
        Replace(p, string.Empty, true);
        return Task.CompletedTask;
    }

    // ---- parts: the things -----------------------------------------------------------------------

    private static readonly IReadOnlyList<LabPartType> ThingTypes =
        VibeCatalog.Modes.Select(m => new LabPartType(m.Mode.ToString().ToLowerInvariant(), m.Title, m.IconKey, m.Description,
                                                      m.Kinds.Select(k => new LabPrefab(VibeNames.Identifier(k.Name).ToLowerInvariant(), k.Name, $"{k.Name}|", $"A {k.Name} ({m.Title})", k.IconKey)).ToList(),
                                                      [
                                                          new LabTemplate("named", $"Named {m.Short} thing", "{{kind}}|{{name}}",
                                                                          [new("kind", "What it is", m.Kinds[0].Name, m.Kinds.Select(k => k.Name).ToList()), new("name", "What it is called", m.Kinds[0].Name)],
                                                                          $"A {m.Title} thing with its kind and name", m.IconKey)
                                                      ])).ToList();

    protected override IEnumerable<LabPartType> DefinePartTypes() => ThingTypes;

    protected override IEnumerable<LabPart> BuildParts()
    {
        LabPart Part(VibeThing t, int depth)
        {
            var type = ThingTypes.First(pt => pt.Id == t.Mode.ToString().ToLowerInvariant());
            var part = new LabPart(type, t.Id, t.Title, t, $"{t.Kind}{(t.Status == VibeStatus.Resolved ? " ✓" : string.Empty)}");
            if (depth < 12)
                foreach (var child in _project.ChildrenOf(t.Id))
                    part.Add(Part(child, depth + 1));
            return part;
        }

        return _project.ChildrenOf(null).Select(t => Part(t, 0)).ToList();
    }

    protected override void OnPartActivated(LabPart? part)
    {
        if (_selected == part?.Key) return;

        _selected = part?.Key;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override Task OnAddPartAsync(LabPartType type, LabPart? parent, string content)
    {
        var    mode = VibeCatalog.Modes.First(m => m.Mode.ToString().ToLowerInvariant() == type.Id).Mode;
        var    f    = content.Split('|');
        string kind = VibeCatalog.Of(mode).Kinds.FirstOrDefault(k => string.Equals(k.Name, f[0].Trim(), StringComparison.OrdinalIgnoreCase))?.Name ?? VibeCatalog.Of(mode).Kinds[0].Name;
        string name = f.Length > 1 && f[1].Trim().Length > 0 ? f[1].Trim() : kind;
        AddThing(name: name, parent: _project.Find(parent?.Key), mode: mode, kind: kind);
        return Task.CompletedTask;
    }

    // ---- tools: the Vibe Tools -------------------------------------------------------------------

    private bool _toolSync;

    protected override IEnumerable<LabTool> DefineTools()
    {
        foreach (var tool in VibeCatalog.Tools)
        {
            var t = tool;
            yield return new LabTool(t.Id, t.Name, LabOwner.Lab)
                         {
                             IconKey     = t.IconKey,
                             Description = t.Description,
                             Activated = on =>
                                         {
                                             if (_toolSync) return;

                                             // chosen in the window's Tool selector or menu: the same as a click in the toolbox
                                             Application.Current?.Dispatcher.InvokeAsync(() =>
                                                                                         {
                                                                                             if (!on)
                                                                                             {
                                                                                                 if (_tool == t.Id) HoldTool(null);
                                                                                                 return;
                                                                                             }

                                                                                             if (_tool != t.Id) UseTool(t.Id);

                                                                                             // a tool that acts at once is not held: the selector goes back to the one in hand
                                                                                             if (!IsHeld(t)) SyncActiveTool();
                                                                                         });
                                         }
                         };
        }
    }

    /// <summary>Whether the tool is held (used on things or the canvas until put down), as opposed to acting at once.</summary>
    internal static bool IsHeld(VibeTool tool) => tool.AppliesToThing || tool.Id is VibeCatalog.ToolNew or VibeCatalog.ToolFind;

    /// <summary>The window's Tool selector shows the tool in hand.</summary>
    private void SyncActiveTool()
    {
        _toolSync = true;
        try
        {
            ActivateTool(_tool is null ? null : Tools.FirstOrDefault(t => t.Id == _tool));
        }
        finally
        {
            _toolSync = false;
        }
    }

    // ---- aspects and commands --------------------------------------------------------------------

    protected override IEnumerable<LabAspect> DefineAspects()
    {
        var vibe = LabOwner.OfSubjectType(SubjectId);
        yield return new LabAspect("prompt", "Prompt", vibe)
                     {
                         IconKey     = VibeCatalog.IconPrompt,
                         Description = "What the model is asked: the design, the task and its context",
                         Commands =
                         [
                             ProvidedCommand.From("prompt-copy", "_Copy Prompt", () =>
                                                                                 {
                                                                                     LabUi.Copy(PromptFor(Selected));
                                                                                     Status = "Copied the prompt";
                                                                                 }, "TbCopy", null, "Put what the model would be asked on the clipboard"),
                             ProvidedCommand.From("prompt-show", "_Show Prompt", () =>
                                                                                 {
                                                                                     Write("--- prompt ---\n" + PromptFor(Selected));
                                                                                     ShowPane("run");
                                                                                 }, VibeCatalog.IconPrompt, null, "Write the prompt in the Run pane"),
                             ProvidedCommand.From("prompt-spec", "_Gen AI Spec…", GenSpec, VibeCatalog.Tool(VibeCatalog.ToolGenSpec).IconKey, () => !IsRunning, "Write the whole design from an abstract prompt")
                         ]
                     };
        yield return new LabAspect("goals", "Goals", vibe)
                     {
                         IconKey     = VibeCatalog.IconGoals,
                         Description = "The goals of the vibe and how far along they are",
                         Commands =
                         [
                             ProvidedCommand.From("goals-assess", "_Assess With Model", () => _ = AssessGoalsAsync(), VibeCatalog.Tool(VibeCatalog.ToolMeasure).IconKey, () => !IsRunning,
                                                  "Ask the model which goals the code meets now"),
                             ProvidedCommand.From("goals-add", "Add _Goal…", () =>
                                                                             {
                                                                                 if (LabUi.Ask("Goal", "What should the app do or be?") is { } g) AddGoal(g);
                                                                             }, VibeCatalog.CueIcon(VibeCueKind.Requirement), null, "Add a Requirement cue: a goal of the vibe"),
                             ProvidedCommand.From("goals-show", "Show _Goals", () => ShowPane("goals"), VibeCatalog.IconGoals, null, "The goals pane")
                         ]
                     };
        yield return new LabAspect("thing", "Thing", LabOwner.Part)
                     {
                         IconKey     = VibeCatalog.IconThing,
                         Description = "The thing at hand",
                         Commands =
                         [
                             ProvidedCommand.From("thing-run", "_Run Model on It", () => _ = RunAsync(Selected), VibeCatalog.IconRun, () => Selected is not null && !IsRunning, "Ask the model to advance this thing"),
                             ProvidedCommand.From("thing-resolve", "Re_solve", () => SetStatus(Selected!, VibeStatus.Resolved), VibeCatalog.IconResolve, () => Selected is { Status: not VibeStatus.Resolved }, "Mark it done"),
                             ProvidedCommand.From("thing-propose", "Back to _Proposed", () => SetStatus(Selected!, VibeStatus.Proposed), "Undo", () => Selected is { Status: not VibeStatus.Proposed }, "Mark it not done"),
                             ProvidedCommand.From("thing-open", "_Open Thing Pane", ShowThing, VibeCatalog.IconThing, () => Selected is not null, "Its General, Context, Build and Feedback tabs")
                         ]
                     };
    }

    protected override IEnumerable<LabCommandEntry> DefineModelCommands()
    {
        yield return new LabCommandEntry(LabOwner.Subject, ProvidedCommand.From("vibe-run", "Run _Iteration", () => _ = RunAsync(null), VibeCatalog.IconRun, () => !IsRunning,
                                                                                "Ask the model to advance the whole vibe by one iteration (highest priority first)"));
        yield return new LabCommandEntry(LabOwner.Subject, ProvidedCommand.From("vibe-connect", "_Connect…", Connect, VibeCatalog.Tool(VibeCatalog.ToolConnect).IconKey, null, "Connect a folder, repo, schema or project"));
        yield return new LabCommandEntry(LabOwner.Subject, ProvidedCommand.From("vibe-attach", "_Attach File…", AttachToProject, VibeCatalog.ProjectItems[1].IconKey, null, "Attach files to the vibe"));
        yield return new LabCommandEntry(LabOwner.Subject, ProvidedCommand.From("vibe-measure", "_Measure", () => UseTool(VibeCatalog.ToolMeasure), VibeCatalog.Tool(VibeCatalog.ToolMeasure).IconKey, null,
                                                                                "Counts and metrics of the vibe's scope"));
        yield return new LabCommandEntry(LabOwner.Subject, ProvidedCommand.From("vibe-settings", "Vibe _Settings", ShowParameters, VibeCatalog.LlmItems[5].IconKey, null, "The vibe's LLM and project settings"));
    }
}
