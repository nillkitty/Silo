using System.Diagnostics;
using System.Threading;
using Newtonsoft.Json.Linq;
using Silo.Connectors.Web.Mcp;

namespace Silo.Labs.Vibe;

/// <summary>What a run of the model gave back.</summary>
public sealed record VibeRunResult(bool Ok, string Text, string? SessionId, long Tokens, double Seconds, double CostUsd);

/// <summary>One step of what the model is doing while it runs: thinking, saying something, using a tool, or done.</summary>
public sealed record VibeActivity(string Kind, string Text, string IconKey, DateTime At)
{
    public const string Start    = "start";
    public const string Thinking = "thinking";
    public const string Said     = "said";
    public const string Tool     = "tool";
    public const string Result   = "result";
    public const string Error    = "error";

    public const string IconThinking = "Icon001Brain";
    public const string IconSaid     = "Icon004ChatBubble";
    public const string IconStart    = "Icon020Launch";
    public const string IconError    = "Icon014Error";
    public const string IconRead     = "Icon012Document";
    public const string IconEdit     = "Icon042TextEdit";
    public const string IconShell    = "Icon018Keyboard";
    public const string IconSearch   = "Icon023Magnifier";
    public const string IconOther    = "Icon009Customize";
    public const string IconTime     = "Icon016Stopwatch";
    public const string IconCost     = "Icon007Coin";

    public static readonly string[] IconKeys = [IconThinking, IconSaid, IconStart, IconError, IconRead, IconEdit, IconShell, IconSearch, IconOther, IconTime, IconCost];

    /// <summary>The icon of a tool the model uses, by its name.</summary>
    public static string ToolIcon(string name) => name switch
    {
        "Read" or "NotebookRead" or "WebFetch"                      => IconRead,
        "Edit" or "MultiEdit" or "Write" or "NotebookEdit"          => IconEdit,
        "Bash" or "PowerShell" or "BashOutput" or "KillShell"       => IconShell,
        "Grep" or "Glob" or "LS" or "WebSearch" or "ToolSearch"     => IconSearch,
        _                                                           => IconOther
    };
}

/// <summary>How far a run has got: time, turns, tokens, and what it may cost.</summary>
public sealed class VibeRunStats
{
    private readonly Dictionary<string, (long In, long Out, long CacheRead, long CacheWrite)> _usage = new();

    public DateTime Started { get; } = DateTime.UtcNow;

    public string? Model { get; set; }

    public int MaxTurns { get; set; }

    /// <summary>The model's answers so far (each a turn).</summary>
    public int Turns
    {
        get
        {
            lock (_usage) return _usage.Count;
        }
    }

    public long InputTokens => Sum(u => u.In);

    public long OutputTokens => Sum(u => u.Out);

    public long CacheReadTokens => Sum(u => u.CacheRead);

    public long CacheWriteTokens => Sum(u => u.CacheWrite);

    private long Sum(Func<(long In, long Out, long CacheRead, long CacheWrite), long> part)
    {
        lock (_usage) return _usage.Values.Sum(part);
    }

    public long Total => InputTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;

    /// <summary>The cost the program reported at the end; null while it runs.</summary>
    public double? CostUsd { get; set; }

    public string? Last { get; set; }

    public TimeSpan Elapsed => DateTime.UtcNow - Started;

    /// <summary>Notes the usage of one of the model's messages (each message is reported once per block, with the same usage).</summary>
    public void Use(string id, long input, long output, long cacheRead, long cacheWrite)
    {
        lock (_usage) _usage[id] = (input, output, cacheRead, cacheWrite);
    }

    /// <summary>
    ///     An estimate of the cost from prices per million tokens (cache reads at a tenth of the input price, cache writes at 1.25 times it);
    ///     null when no prices are set.
    /// </summary>
    public double? Estimate(double inputPrice, double outputPrice)
    {
        if (inputPrice <= 0 && outputPrice <= 0) return null;

        return (InputTokens * inputPrice + CacheReadTokens * inputPrice * 0.1 + CacheWriteTokens * inputPrice * 1.25 + OutputTokens * outputPrice) / 1_000_000;
    }
}

/// <summary>Writes what the model is asked: the project, the thing at hand and its context, in the order the model reads best.</summary>
public static class VibePrompt
{
    /// <summary>What the model is asked to advance <paramref name="thing" /> (or the whole project when null), working in <paramref name="folder" />.</summary>
    public static string ForThing(VibeProject project, VibeThing? thing, string? folder = null)
    {
        var text = new StringBuilder();
        Preamble(project, folder, text);
        Project(project, text);
        Map(project, thing, text);

        if (thing is null)
        {
            text.AppendLine("## Task");
            text.AppendLine("Advance the design by one iteration: implement the highest priority proposed things first. Keep each change small and working.");
            text.AppendLine();
            foreach (var t in project.Things.Where(t => t.Status != VibeStatus.Resolved).OrderByDescending(t => t.Priority).ThenBy(t => t.Layer))
                Thing(project, t, text, 3);
            Report(text);
            return text.ToString();
        }

        text.AppendLine("## Task");
        text.AppendLine($"Implement or advance **{thing.Name}** ({VibeCatalog.Of(thing.Mode).Title} → {thing.Kind}). Touch only what it needs; other things in the map may not exist yet, so stub " +
                        "only what this one needs to compile and run.");
        if (thing.Fix.Length > 0) text.AppendLine("A runtime issue was reported for it: fix that first.");
        if (thing.TwoWay) text.AppendLine("When you are done, end your answer with a short outline of what now exists for it in the code (names, files, members) so the design can be updated.");
        text.AppendLine();
        Thing(project, thing, text, 3);

        var related = project.Links.Where(l => l.From == thing.Id || l.To == thing.Id).ToList();
        if (related.Count > 0)
        {
            text.AppendLine("### Related things");
            foreach (var link in related)
            {
                var other = project.Find(link.From == thing.Id ? link.To : link.From);
                if (other is null) continue;

                text.AppendLine(link.From == thing.Id ? $"- {thing.Name} {link.Label} {other.Name} ({other.Kind})" : $"- {other.Name} ({other.Kind}) {link.Label} {thing.Name}");
            }

            text.AppendLine();
        }

        var children = project.ChildrenOf(thing.Id).ToList();
        if (children.Count > 0)
        {
            text.AppendLine("### Parts");
            foreach (var child in children) Thing(project, child, text, 4);
        }

        Report(text);
        return text.ToString();
    }

    /// <summary>Why the model is being asked, and why most of the app may not exist yet.</summary>
    private static void Preamble(VibeProject project, string? folder, StringBuilder text)
    {
        text.AppendLine("You are the coding partner in a \"vibe\": a person is designing an app in Silo's Vibe Lab and you build it with them, one iteration at a time.");
        text.AppendLine("The person does not write prose specs. They design the app as small \"things\" (CLI args, API commands, GUI windows and controls, menus, state machines, " +
                        "options), and mark intent on each with terse annotations: DO (what is wanted), DON'T (what to avoid or what failed), priority (1-6, higher first), tags, " +
                        "FIX (a runtime issue, often with a screenshot), cues (typed preferences and requirements) and relations between things.");
        text.AppendLine("**The design below is the source of truth, and it is ahead of the code on purpose.** Most things are usually not built yet: that is expected, not a mistake. " +
                        "Things marked resolved are done; proposed ones are still to build; building ones are in progress.");
        if (folder is null)
        {
            text.AppendLine("No project folder is connected: work in the current folder.");
        }
        else
        {
            int files = 0;
            try
            {
                files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                                 .Count(f => !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                                             !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                files = -1;
            }

            text.AppendLine($"The project folder is `{folder}` (your current folder).");
            text.AppendLine(files == 0
                                ? "It is empty: this is the first run. Scaffold the project first (use the libraries and cues to pick the language and framework; if nothing says, " +
                                  "pick what fits the app best and say why), then build the task."
                                : "Look at what exists there before you change anything, and follow its conventions.");
        }

        text.AppendLine();
    }

    /// <summary>Every thing in one line each, as a tree, so the model sees the whole app even when it builds one piece.</summary>
    private static void Map(VibeProject project, VibeThing? focus, StringBuilder text)
    {
        if (project.Things.Count == 0) return;

        text.AppendLine("## Design map (every thing; ✓ resolved, ◌ proposed, ⚙ building; abstract ones are concepts or bases, not built directly)");
        void Walk(string? parent, int depth)
        {
            foreach (var t in project.ChildrenOf(parent).OrderBy(t => t.Mode).ThenByDescending(t => t.Priority))
            {
                string mark = t.Status switch { VibeStatus.Resolved => "✓", VibeStatus.Building => "⚙", _ => "◌" };
                text.AppendLine($"{new string(' ', depth * 2)}- {mark} {t.Name} ({VibeCatalog.Of(t.Mode).Short}/{t.Kind}){(t.Abstract ? " abstract" : string.Empty)}{(t == focus ? "  ← this task" : string.Empty)}");
                if (depth < 10) Walk(t.Id, depth + 1);
            }
        }

        Walk(null, 0);
        foreach (var link in project.Links)
            if (project.Find(link.From) is { } a && project.Find(link.To) is { } b)
                text.AppendLine($"- {a.Name} → {link.Label} → {b.Name}");
        text.AppendLine();
    }

    private static void Report(StringBuilder text)
    {
        text.AppendLine();
        text.AppendLine("End with two short lists: what you built or changed (files), and which DO lines are now met (quote them).");
    }

    /// <summary>What the model is asked to write a whole design from an abstract prompt.</summary>
    public static string ForSpec(VibeProject project, string idea)
    {
        var text = new StringBuilder();
        text.AppendLine("You design apps as a set of small \"things\". From the idea below, write the design as JSON and nothing else.");
        text.AppendLine();
        text.AppendLine("## Idea");
        text.AppendLine(idea.Trim());
        text.AppendLine();
        if (project.Things.Count > 0 || project.Description.Length > 0)
        {
            text.AppendLine("## What exists already (keep it, add to it)");
            Project(project, text);
            foreach (var t in project.Things) text.AppendLine($"- {t.Name} ({t.Mode}/{t.Kind})");
            text.AppendLine();
        }

        text.AppendLine("## Output");
        text.AppendLine("One JSON object:");
        text.AppendLine("""{ "name": "...", "description": "one or two sentences: the app, its nature, its audience", "workScope": "...",""");
        text.AppendLine("""  "things": [ { "name": "PascalCaseId", "displayName": "...", "mode": "CliArgs|Api|Gui|Menus|StateMachine|Options", "kind": "...", "parent": "name of the parent thing or null", "layer": 2, "priority": 0, "abstract": false, "do": "lines", "dont": "lines", "tags": [] } ],""");
        text.AppendLine("""  "links": [ { "from": "name", "to": "name", "label": "has menu" } ] }""");
        text.AppendLine("Kinds by mode: " + string.Join("; ", VibeCatalog.Modes.Select(m => $"{m.Mode}: {string.Join(", ", m.Kinds.Select(k => k.Name))}")) + ".");
        text.AppendLine("Layers: " + string.Join("; ", VibeCatalog.Layers.Select(l => $"{l.Number} = {l.Description}")) + ".");
        return text.ToString();
    }

    private static void Project(VibeProject project, StringBuilder text)
    {
        text.AppendLine($"# Project: {(project.Name.Length > 0 ? project.Name : "Untitled")}");
        if (project.Description.Length > 0) text.AppendLine(project.Description.Trim());
        text.AppendLine();
        if (project.WorkScope.Length > 0) Section(text, "Work scope (do not go past it)", project.WorkScope);
        if (project.License.Length > 0) Section(text, "License", project.License);
        if (project.Libraries.Count > 0) Section(text, "Libraries and packages", string.Join("\n", project.Libraries.Select(l => "- " + l)));
        if (project.Attachments.Count > 0) Section(text, "Attached files (read them)", string.Join("\n", project.Attachments.Select(a => "- " + a)));
        if (project.Cues.Count > 0) Section(text, "Cues", string.Join("\n", project.Cues.Select(c => "- " + c)));
        if (project.Connections.Count > 0) Section(text, "Connected", string.Join("\n", project.Connections.Select(c => "- " + c)));
    }

    private static void Section(StringBuilder text, string title, string body)
    {
        text.AppendLine($"## {title}");
        text.AppendLine(body.Trim());
        text.AppendLine();
    }

    private static void Thing(VibeProject project, VibeThing t, StringBuilder text, int level)
    {
        string hashes = new('#', level);
        string parent = project.Find(t.Parent) is { } p ? $", part of {p.Name}" : string.Empty;
        text.AppendLine($"{hashes} {t.Name}{(t.DisplayName.Length > 0 && t.DisplayName != t.Name ? $" ({t.DisplayName})" : string.Empty)}");
        text.AppendLine($"{VibeCatalog.Of(t.Mode).Title} / {t.Kind}, layer {t.Layer}{(t.Priority > 0 ? $", priority {t.Priority} of 6" : string.Empty)}{parent}, {t.Status.ToString().ToLowerInvariant()}");
        if (t.Abstract) text.AppendLine("- ABSTRACT: a concept or base the concrete things share; don't build it as something used directly (a base type, interface or shared behavior at most).");
        foreach (string line in t.DoLines) text.AppendLine($"- DO: {line}");
        foreach (string line in t.DontLines) text.AppendLine($"- DON'T: {line}");
        foreach (string line in VibeThing.Lines(t.Todo)) text.AppendLine($"- later (not now): {line}");
        if (t.Tags.Count > 0) text.AppendLine($"- tags: {string.Join(", ", t.Tags)}");
        if (t.FsPath is { Length: > 0 }) text.AppendLine($"- file: {t.FsPath}");
        foreach (string lib in t.Libraries) text.AppendLine($"- use library: {lib}");
        foreach (string file in t.Attachments) text.AppendLine($"- attached: {file}");
        foreach (var cue in t.Cues) text.AppendLine($"- cue {cue}");
        if (t.Fix.Length > 0)
        {
            text.AppendLine("- FIX this runtime issue:");
            text.AppendLine("```");
            text.AppendLine(t.Fix.Trim());
            text.AppendLine("```");
        }

        if (t.Rating > 0) text.AppendLine($"- the person rated the last generated code {t.Rating} of 5");
        text.AppendLine();
    }
}

/// <summary>Runs the model through Claude Code (<c>claude -p</c>) in the project's folder, and reads back its answer and spend.</summary>
public static class VibeRunner
{
    /// <summary>The full path of the model's program, or null when it is not installed.</summary>
    public static string? Locate(VibeLlmSettings settings) => McpProcess.Find(settings.Command);

    /// <summary>Asks the model; <paramref name="resume" /> continues an earlier session. <paramref name="tools" /> false runs it with no tools (for a spec).</summary>
    public static async Task<VibeRunResult> RunAsync(VibeLlmSettings settings, string prompt, string? workingDirectory, string? resume, bool tools, Action<string>? progress, CancellationToken cancel,
                                                     Action<VibeActivity>? activity = null, VibeRunStats? stats = null)
    {
        string? exe = Locate(settings);
        if (exe is null) return new VibeRunResult(false, $"'{settings.Command}' was not found on PATH. Install Claude Code, or copy the prompt and paste it into your model.", null, 0, 0, 0);

        // stream-json reports each step (thinking, text, tool use, usage) as a line of its own, and the same result object as json at the end
        var args = new List<string> { "-p", "--output-format", "stream-json", "--verbose" };
        if (settings.Model.Length > 0) args.AddRange(["--model", settings.Model]);
        if (settings.MaxTurns > 0) args.AddRange(["--max-turns", (tools ? settings.MaxTurns : 1).ToString()]);
        if (resume is { Length: > 0 }) args.AddRange(["--resume", resume]);
        if (tools)
        {
            if (settings.Tools.Count > 0) args.AddRange(["--allowedTools", string.Join(",", settings.Tools)]);
            args.AddRange(["--permission-mode", settings.BreakMode ? "bypassPermissions" : "acceptEdits"]);
        }

        string body = prompt;
        if (tools && settings.Skills.Count > 0) body += $"\n\nUse these skills where they fit: {string.Join(", ", settings.Skills)}.";
        if (tools && settings.Cowork) body += "\n\nA person is editing the same code right now: read a file again right before you change it, and keep each edit small.";
        if (tools && settings.BreakMode) body += "\n\nThe person is away: keep going without asking questions; when unsure, pick the simplest option and note it in your answer.";

        var info = new ProcessStartInfo(exe)
                   {
                       RedirectStandardInput  = true,
                       RedirectStandardOutput = true,
                       RedirectStandardError  = true,
                       UseShellExecute        = false,
                       CreateNoWindow         = true,
                       StandardOutputEncoding = Encoding.UTF8,
                       StandardErrorEncoding  = Encoding.UTF8,
                       WorkingDirectory       = workingDirectory is not null && Directory.Exists(workingDirectory) ? workingDirectory : Environment.CurrentDirectory
                   };
        foreach (string arg in args) info.ArgumentList.Add(arg);

        var watch = Stopwatch.StartNew();
        progress?.Invoke($"Running {Path.GetFileName(exe)} in {info.WorkingDirectory}…");
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("The model's program did not start");
            await using (var input = process.StandardInput)
            {
                await input.WriteAsync(body.AsMemory(), cancel);
            }

            var errors = new StringBuilder();
            process.ErrorDataReceived += (_, e) =>
                                         {
                                             if (e.Data is null) return;

                                             errors.AppendLine(e.Data);
                                             progress?.Invoke(e.Data);
                                         };
            process.BeginErrorReadLine();
            stats ??= new VibeRunStats();
            stats.MaxTurns = tools ? settings.MaxTurns : 1;
            var           plain  = new StringBuilder();
            VibeRunResult? result = null;
            try
            {
                while (await process.StandardOutput.ReadLineAsync(cancel) is { } line)
                {
                    if (line.Trim().Length == 0) continue;

                    if (Step(line, stats, activity, watch.Elapsed.TotalSeconds, process.HasExited ? process.ExitCode : 0) is { } done) result = done;
                    else if (!line.TrimStart().StartsWith('{')) plain.AppendLine(line);
                }

                await process.WaitForExitAsync(cancel);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(true);
                }
                catch (InvalidOperationException)
                {
                    // it ended on its own
                }

                throw;
            }

            if (result is not null) return result.Ok || process.ExitCode == 0 ? result : result with { Ok = false };

            return Read(plain.ToString(), errors.ToString(), process.ExitCode, watch.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException)
        {
            return new VibeRunResult(false, "Stopped.", null, 0, watch.Elapsed.TotalSeconds, 0);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return new VibeRunResult(false, ex.Message, null, 0, watch.Elapsed.TotalSeconds, 0);
        }
    }

    /// <summary>
    ///     Reads one line of Claude Code's stream-json output: notes the usage in <paramref name="stats" />, tells <paramref name="activity" />
    ///     what the model is doing, and returns the result when the line is the final one (else null).
    /// </summary>
    public static VibeRunResult? Step(string line, VibeRunStats stats, Action<VibeActivity>? activity, double seconds, int exitCode = 0)
    {
        JObject json;
        try
        {
            json = JObject.Parse(line);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return null;
        }

        void Say(string kind, string text, string icon)
        {
            stats.Last = text;
            activity?.Invoke(new VibeActivity(kind, text, icon, DateTime.Now));
        }

        switch (json.Value<string>("type"))
        {
            case "system" when json.Value<string>("subtype") == "init":
                stats.Model = json.Value<string>("model") ?? stats.Model;
                Say(VibeActivity.Start, $"Started{(stats.Model is null ? string.Empty : " · " + stats.Model)}", VibeActivity.IconStart);
                return null;
            case "assistant" when json["message"] is JObject message:
                if (message["usage"] is JObject usage)
                    stats.Use(message.Value<string>("id") ?? Guid.NewGuid().ToString(), usage.Value<long?>("input_tokens") ?? 0, usage.Value<long?>("output_tokens") ?? 0,
                              usage.Value<long?>("cache_read_input_tokens") ?? 0, usage.Value<long?>("cache_creation_input_tokens") ?? 0);
                foreach (var block in message["content"] as JArray ?? [])
                    switch (block.Value<string>("type"))
                    {
                        case "thinking":
                            string thought = block.Value<string>("thinking") ?? string.Empty;
                            Say(VibeActivity.Thinking, thought.Trim().Length > 0 ? thought.Trim() : "Thinking…", VibeActivity.IconThinking);
                            break;
                        case "redacted_thinking":
                            Say(VibeActivity.Thinking, "Thinking…", VibeActivity.IconThinking);
                            break;
                        case "text" when (block.Value<string>("text") ?? string.Empty).Trim().Length > 0:
                            Say(VibeActivity.Said, block.Value<string>("text")!.Trim(), VibeActivity.IconSaid);
                            break;
                        case "tool_use":
                            string name = block.Value<string>("name") ?? "tool";
                            Say(VibeActivity.Tool, ToolText(name, block["input"] as JObject), VibeActivity.ToolIcon(name));
                            break;
                    }

                return null;
            case "user" when json["message"] is JObject reply && reply["content"] is JArray content:
                foreach (var block in content.Where(b => b.Value<string>("type") == "tool_result" && b.Value<bool?>("is_error") == true))
                    Say(VibeActivity.Error, "A tool failed: " + LabUi.Shorten(ResultText(block["content"]).ReplaceLineEndings(" "), 160), VibeActivity.IconError);
                return null;
            case "result":
                var result = Read(line, string.Empty, exitCode, seconds);
                stats.CostUsd = result.CostUsd;
                Say(result.Ok ? VibeActivity.Result : VibeActivity.Error, result.Ok ? "Done" : "Failed: " + LabUi.Shorten(result.Text, 160), result.Ok ? "Check" : VibeActivity.IconError);
                return result;
            default:
                return null;
        }
    }

    private static string ResultText(JToken? content) => content switch
    {
        JValue v  => v.ToString(),
        JArray a  => string.Join(" ", a.Select(b => b.Value<string>("text")).Where(t => t is not null)),
        _         => string.Empty
    };

    /// <summary>What a tool use says in one line: the tool and its file, command or pattern.</summary>
    private static string ToolText(string name, JObject? input)
    {
        string? arg = input?.Value<string>("file_path") ?? input?.Value<string>("notebook_path") ?? input?.Value<string>("command") ?? input?.Value<string>("pattern") ??
                      input?.Value<string>("url") ?? input?.Value<string>("query") ?? input?.Value<string>("path") ?? input?.Value<string>("description");
        if (arg is null) return name;

        if (input?.Value<string>("file_path") is { } file) arg = Path.GetFileName(file) is { Length: > 0 } leaf ? leaf : file;
        return $"{name} {LabUi.Shorten(arg.ReplaceLineEndings(" "), 90)}";
    }

    /// <summary>Reads Claude Code's JSON result: its text, session, usage and cost.</summary>
    public static VibeRunResult Read(string output, string errors, int exitCode, double seconds)
    {
        try
        {
            var json  = JObject.Parse(output.Trim());
            var usage = json["usage"] as JObject;
            long tokens = (usage?.Value<long?>("input_tokens") ?? 0) + (usage?.Value<long?>("output_tokens") ?? 0)
                          + (usage?.Value<long?>("cache_read_input_tokens") ?? 0) + (usage?.Value<long?>("cache_creation_input_tokens") ?? 0);
            bool   isError = json.Value<bool?>("is_error") ?? exitCode != 0;
            string text    = json.Value<string>("result") ?? json.Value<string>("subtype") ?? output;
            double secs    = (json.Value<double?>("duration_ms") ?? seconds * 1000) / 1000;
            return new VibeRunResult(!isError, text, json.Value<string>("session_id"), tokens, secs, json.Value<double?>("total_cost_usd") ?? 0);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            string text = output.Trim().Length > 0 ? output.Trim() : errors.Trim();
            return new VibeRunResult(exitCode == 0, text.Length > 0 ? text : $"The model's program ended with code {exitCode}", null, 0, seconds, 0);
        }
    }
}

/// <summary>Reads a design the model wrote (see <see cref="VibePrompt.ForSpec" />) into a project.</summary>
public static class VibeSpec
{
    /// <summary>Adds what the JSON in <paramref name="text" /> describes to <paramref name="project" />; returns how many things were added, or throws <see cref="FormatException" />.</summary>
    public static int Merge(VibeProject project, string text)
    {
        int start = text.IndexOf('{');
        int end   = text.LastIndexOf('}');
        if (start < 0 || end <= start) throw new FormatException("The answer has no JSON object in it");

        JObject json;
        try
        {
            json = JObject.Parse(text[start..(end + 1)]);
        }
        catch (Newtonsoft.Json.JsonException ex)
        {
            throw new FormatException("The answer's JSON does not read: " + ex.Message);
        }

        if (project.Name.Length == 0) project.Name = json.Value<string>("name") ?? string.Empty;
        if (project.Description.Length == 0) project.Description = json.Value<string>("description") ?? string.Empty;
        if (project.WorkScope.Length == 0) project.WorkScope = json.Value<string>("workScope") ?? string.Empty;

        var made    = new List<(VibeThing Thing, string? Parent)>();
        int columns = Math.Max(1, project.Things.Count);
        foreach (var item in json["things"] as JArray ?? [])
        {
            if (item is not JObject o) continue;

            string name = o.Value<string>("name") ?? o.Value<string>("displayName") ?? "Thing";
            if (project.FindByName(name) is not null) continue;

            var mode = Enum.TryParse<VibeMode>(o.Value<string>("mode"), true, out var m) ? m : VibeMode.Gui;
            string kind = o.Value<string>("kind") ?? string.Empty;
            if (VibeCatalog.Of(mode).Kinds.All(k => !string.Equals(k.Name, kind, StringComparison.OrdinalIgnoreCase))) kind = VibeCatalog.Of(mode).Kinds[0].Name;
            else kind = VibeCatalog.Of(mode).Kinds.First(k => string.Equals(k.Name, kind, StringComparison.OrdinalIgnoreCase)).Name;

            var thing = new VibeThing
                        {
                            Name        = project.UniqueName(name),
                            DisplayName = o.Value<string>("displayName") ?? VibeNames.Display(name),
                            Mode        = mode,
                            Kind        = kind,
                            Layer       = Math.Clamp(o.Value<int?>("layer") ?? 2, 1, 6),
                            Priority    = Math.Clamp(o.Value<int?>("priority") ?? 0, 0, 6),
                            Do          = o.Value<string>("do") ?? string.Empty,
                            Dont        = o.Value<string>("dont") ?? string.Empty,
                            Tags        = (o["tags"] as JArray)?.Select(t => t.ToString()).ToList() ?? [],
                            Abstract    = o.Value<bool?>("abstract") ?? false
                        };
            int i = columns + made.Count;
            thing.X = 40 + i % 5 * 210;
            thing.Y = 40 + i / 5 * 120;
            project.Things.Add(thing);
            made.Add((thing, o.Value<string>("parent")));
        }

        foreach (var (thing, parent) in made)
            if (parent is { Length: > 0 } && project.FindByName(parent) is { } p && p != thing)
                thing.Parent = p.Id;

        foreach (var item in json["links"] as JArray ?? [])
        {
            if (item is not JObject o || project.FindByName(o.Value<string>("from") ?? string.Empty) is not { } from || project.FindByName(o.Value<string>("to") ?? string.Empty) is not { } to) continue;

            string label = o.Value<string>("label") ?? "relates to";
            if (!project.Links.Any(l => l.From == from.Id && l.To == to.Id && l.Label == label)) project.Links.Add(new VibeLink { From = from.Id, To = to.Id, Label = label });
        }

        return made.Count;
    }
}
