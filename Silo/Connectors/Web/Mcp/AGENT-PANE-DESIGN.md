# Agent pane: an LLM coding-agent inside Silo

Status: design, nothing built yet. Goal: a dockable **Agent** pane that works like Claude Code in VS Code. You chat, the agent
reads and changes the open Silo through tools, every change shows live in the window, and you approve what matters.

## 1. What already exists (and is the foundation)

| Piece | Where | Role in the agent |
|---|---|---|
| `ActionRegistry` + registered actions | `Actions/`, `Scripting/SiloApiActions.cs`, `Scripting/AgentActions.cs` | **The single tool surface.** Every action is already a typed, described, UI-thread-safe operation |
| MCP server | `Connectors/Web/Mcp/McpHost.cs` (`McpServerCore.ActionTools`) | Turns every registered action into an MCP tool (`Item.Create` becomes `silo_item_create`) with read-only/destructive hints |
| `silo mcp` stdio bridge | `McpBridge.cs` | Lets external agents (Claude Code, Claude Desktop, Cursor) drive Silo today |
| Tasks pane | `Tasks/TaskCenter.cs` | Where a long agent turn shows up as a cancellable task |
| Markdown rendering | `Notebooks/MarkdownView.cs` | Renders the assistant's replies |
| Credentials store | `Credentials/` | Keeps an API key (DPAPI) if the person uses one |

So the agent needs **no new tool code**. A new capability is a new registered action, and it reaches the CLI, the MCP server and
the in-app agent all at once.

## 2. Two backends behind one interface

```
IAgentBackend
  StartSession(SessionOptions) -> IAgentSession
IAgentSession
  SendAsync(UserTurn, CancellationToken)    // text + attachments
  event Delta(AgentEvent)                    // text / thinking-update / tool-call / tool-result / usage / done / error
  ApproveAsync(toolCallId, Decision)         // answer a permission prompt
  Interrupt()
```

### A. Claude Code CLI as a subprocess (phase 1, recommended first)

This is what the VS Code extension does. Silo starts `claude` in headless streaming mode and renders its event stream.

- `claude -p --input-format stream-json --output-format stream-json --verbose --mcp-config <json> --permission-prompt-tool mcp__silo__silo_agent_approve`
  (check the exact flags against the Claude Code CLI / Agent SDK docs when building).
- `--mcp-config` points straight at Silo's own HTTP endpoint (`http://127.0.0.1:<port>/mcp` with the bearer header), so the
  stdio bridge isn't needed.
- **Permissions:** Silo hosts one more MCP tool, `silo_agent_approve`. Claude Code calls it before each tool use, and Silo shows the
  approval card in the pane and returns allow or deny. One UI covers Silo's tools *and* Claude Code's built-in Read/Edit/Bash.
- `--resume <session-id>` continues a conversation. Silo stores the id with the transcript.
- **Pros:** the full harness for free (context management, compaction, subagents, hooks, file/bash tools for scripts next to the
  Silo). It uses the person's existing Claude login, with no key handling in Silo. It matches Claude Code's behaviour exactly.
- **Cons:** it needs Node and Claude Code installed (`McpLlmLinks.Detect()` already finds it), and the stream format is an
  external contract.

### B. The Messages API in-process via the Anthropic C# SDK (phase 2)

For people without Claude Code, and for a fully native experience. Package `Anthropic` (NuGet). Silo writes a **manual tool loop**
(not `BetaToolRunner`), because approval has to be able to stop any call.

- Tools are built from `ActionRegistry.Registered` with the same schemas `McpServerCore.SchemaOf` builds. They are called
  **in-process** (`registry.InvokeExternalAsync`), with no HTTP hop. The tool list is sorted by name and frozen for the session so
  the cache prefix stays stable.
- Model: `claude-opus-5-5` by default, with a picker (Sonnet 5.5 for speed, Haiku 5.5 for cheap background work). Thinking is
  adaptive and always on. Set `output_config.effort` **explicitly** (Opus 5.5 defaults to `medium`); `high` is the agent default
  and a pane setting can change it.
- Use **streaming** for every turn, with `eager_input_streaming: true` on the tools. Validate each parsed tool input against its
  schema before running it, because a truncated input must not run. Check `stop_reason` (`max_tokens`, `refusal`) before
  executing any tool. Use `thinking.display: "updates"` so progress notes between tool calls show as the agent works.
- **Refusals:** send `fallbacks: "default"` with beta `server-side-fallback-2026-07-01`, and still handle `stop_reason: "refusal"`.
- **Forced `tool_choice` is a 400** on Opus 5.5 / Sonnet 5.5. Always send `auto`.
- **Caching:** render order is tools, then system, then messages. Keep the system prompt frozen (the MCP `Instructions` text plus
  the pane's rules) with a `cache_control` breakpoint. Volatile state (selection, open tabs, dirty Silos from `App.State`) goes in a
  **mid-conversation system message** each turn with `clear_at: "next_user_message"`, never in the top-level system prompt.
  Check `usage.cache_read_input_tokens` in the token meter.
- **Long sessions:** use server-side compaction (`compact-2026-01-12`). Append the full `response.content` every turn, not just its
  text. The history is append-only, because preserved thinking rejects edits to it.
- With more than about 60 tools, mark the rarely used ones `defer_loading: true` and add the tool-search tool.
- **Auth:** an API key in the Credentials store, or the `ant auth login` profile that the zero-arg `AnthropicClient` picks up.

### C. Considered: Managed Agents

Anthropic would host the loop. But every tool here runs on this desktop against local, UI-thread state, so each one would be a
custom tool answered by Silo anyway. That adds session-runtime billing and server-side session history for no gain in the
interactive pane. It is a good fit later for **unattended Silo jobs** (scheduled deployments that run sync jobs, then report).

## 3. The pane

- A dockable `CommonPanel.Agent`, opened from View and Tools, and given its own role in project modes (the IDE mode docks it on the
  right).
- **Transcript:** user and assistant bubbles (MarkdownView). Each tool call is a collapsible card (tool, arguments, result, time).
  `Item.Update` shows a before/after diff of the item's text. `Diagram.Build` shows a thumbnail and an Open link.
- **Input:** multi-line, with `@` mentions that complete Explorer nodes and items (`@diagram:Network`). A mention attaches
  `Explorer.Node` / `Item.Get` output as context. The Explorer and Tasks right-click menus get **Ask Agent about this**.
- **Slash commands:** `/clear`, `/compact`, `/model`, `/effort`, `/mode`, `/rewind`.
- **Status line:** model, effort, tokens in/out, cache hit %, cost so far, and a Stop button. A running turn is also a task in the
  Tasks pane, and cancelling it there interrupts the agent.
- **Sessions:** saved per Silo as a new `SiloDocumentKind.AgentSessions` (the transcript JSON plus the backend session id), listed
  under the Silo node. Saving is opt-in per session, because transcripts can hold data from connections.

## 4. Permissions (same rules for both backends)

Mode picker, like Claude Code:

| Mode | Read-only tools | Changes (create/update/run) | Destructive (`DestructiveActions`) |
|---|---|---|---|
| **Plan** (read-only) | allowed | blocked; the agent proposes instead | blocked |
| **Ask** (default) | allowed | ask | ask, every time |
| **Auto-accept edits** | allowed | allowed | ask, every time |

- Approval card: **Allow once**, **Always allow `<tool>` in this Silo**, **Deny with a note** (the note goes back to the model as an
  `is_error` tool result).
- The classification comes from the `ReadOnlyActions` / `DestructiveActions` sets in `McpHost.cs`. Move them onto
  `ISiloAction` (`Kind = Read | Change | Destructive`) so new actions declare it themselves.
- The MCP server's **Let assistants change things** switch is the hard ceiling: when it is off, nothing but Plan mode is possible.
- **Checkpoints / rewind:** before the first change of each turn, snapshot the Silo's SQLite file (online backup API, cheap).
  `/rewind` restores the snapshot, so a whole agent turn undoes as one step.

## 5. Safety

- Tool results from connections (web pages, files, LDAP, MCP servers) are **untrusted data**. The system prompt says so, and
  instructions found in them are never followed without the person's yes.
- `Terminal.Run`, `Command.Run` and `Explorer.RunCommand` are destructive (their effect cannot be known beforehand), so they always
  ask.
- No network tools in backend B by default. The agent reaches the outside only through connections the person made.
- The bearer token stays in `%LOCALAPPDATA%`, the endpoint stays on 127.0.0.1, and the Origin check is kept.

## 6. Threading

The agent loop runs on a background task. Actions already marshal to the UI thread (`SiloApi.OnUi`). Deltas are posted to the pane
with `Dispatcher.InvokeAsync` and batched per render frame, so streaming text doesn't flood the dispatcher. Interrupt cancels the
HTTP stream (B) or sends the interrupt control message (A). A running action finishes, and its result is discarded.

## 7. Phases

1. **Done (this change):** the full action surface (`App.State`, `Explorer.*`, `Connection.*`, `Task.*`, `Job.*`, `Diagram.Build`,
   `ProjectMode.*`, plus the existing `Silo.*`, `Item.*`, `Command.*`, `App.*`) exposed over MCP, typed, with read-only/destructive
   hints and an allow-changes switch. External agents can already drive Silo.
2. **Pane + backend A:** the transcript UI, the approval tool, Claude Code's stream-json, sessions per Silo.
3. **Action kinds on `ISiloAction`, checkpoints and `/rewind`.**
4. **Backend B:** the Anthropic C# SDK, streaming, caching, compaction, fallbacks, and the cost meter.
5. **Unattended jobs:** run a saved prompt on a schedule or when a sync job ends (headless backend A, or Managed Agents).

## 8. Open questions

- Should transcripts live in the Silo (so they travel with it) or in `%APPDATA%` (private)? The proposal is per-session opt-in.
- Should backend A also get Claude Code's file/Bash tools, or only Silo's (`--allowedTools mcp__silo__*`)? The proposal is Silo's
  only by default, with a toggle for the IDE project mode.
- Should more than one Silo be open in one session? The actions already take `Silo=`, so the UI just needs a scope picker.
