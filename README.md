# SW Factory

SW Factory is a .NET 10 foundation for reviewable, AI-assisted software delivery.
It selects a fixed team from configured agent descriptions, then progressively
discusses, plans, and executes work using Microsoft Agent Framework and Azure OpenAI.
Small requests may go directly to one assignment; larger requests can investigate,
revise a plan, and implement dependent tasks.
Agents can read/list/write workspace files only when granted those tools. There is
no command execution, automatic build/test, deployment, or human approval capability.

## Architecture

- `SWFactory.Domain`: workspace-owning `WorkOrder`/`WorkOrderStatus` as the factory input, internal `WorkflowRequest`, graph-like `WorkflowDefinition` with structural validation, `WorkflowRunResult`, and timestamped turns.
- `SWFactory.Application`: framework-independent WorkflowEngine, WorkflowOrchestrator, ChatSession, `WorkOrderTrackingRunner`, streaming updates, agent/planning ports, and persistence ports.
- `SWFactory.Infrastructure`: Azure OpenAI-backed agent factory, AG-UI event adapter, JSON storage, and reusable factory composition.
- `SWFactory.CLI`: configuration input, commands, and terminal presentation. `ConsoleRenderer` owns terminal setup, input, redraw, and restoration; its `DisplayEvent` applies AG-UI events. `AgUIConsoleState` projects events into presentation state without Spectre or terminal capabilities; `AgUIConsoleView` builds the dashboard. The internal `PlainConsoleRenderer` writes redirected output from that same state. Presentation shares text sanitization through `ConsoleText`.
- `tests/`: focused tests for the inner layers and CLI rendering.

Source files are grouped by responsibility: `Domain/Workflows`, `Domain/Planning`, `Domain/Agents`, and `Domain/WorkOrders`; `Application/Agents`, `Application/Workflows` (with `Workflows/Streaming`), and `Application/WorkOrders`; `Infrastructure/Agents`, `Infrastructure/Persistence`, `Infrastructure/Composition`, `Infrastructure/Diagnostics`, and `Infrastructure/AgUI` (with `AgUI/Events`). Each public model, interface, and service has its own file; tests follow the same feature folders. The namespace of every source file matches its folder path (e.g. `Domain/Workflows/*.cs` is `SWFactory.Domain.Workflows`); only files directly under a project's root (no subfolder) use the project's bare namespace. `Task` in `Domain/Planning` is why that namespace exists at all, to avoid colliding with async `Task` elsewhere.

Dependencies point inward: CLI -> Infrastructure/Application -> Domain. Provider configuration and storage are kept outside the domain.

`SWFactoryRuntime` in Infrastructure's `Composition` folder loads and validates the agent
catalog and wires the agent factory, Application workflow engine/session, tool
registry, AG-UI adapter, and redacted diagnostic logging. Hosts supply
`SWFactoryRuntimeOptions` directly, or call `SWFactoryRuntime.FromConfiguration` with an
`IConfiguration` (reading `AzureOpenAI:Endpoint`/`ApiKey`/`Deployment` and
`Workflow:MaximumTurns`/`MaximumDecisions`/`MaximumDiscussionTurns`/`MaximumTotalTurns`,
with the agent directory defaulting to an `Agents` folder next to the executable) to let
Infrastructure own that translation instead of the host. The configuration-based overload
also creates the JSON repositories under `RepositoriesDirectory`; hosts may instead supply repositories.
The host supplies and owns the diagnostic writer.
`StartAsync(WorkOrder)` accepts a new order, `ContinueAsync(id, message)` loads an existing
order, and `GetWorkOrderAsync(id)` returns its status and recorded workflow results.
The task-based overloads `StartAsync(workOrder, onUpdate, cancellationToken)` and
`ContinueAsync(id, message, onUpdate, cancellationToken)` let the runtime consume and
dispose the event stream. Hosts observe updates and await the returned task instead of
advancing workflow enumerators themselves. Callbacks run synchronously, serially, in event
order; they should be short, and UI hosts must synchronize access to shared presentation
state. Callback failures propagate to the caller, with upstream streams disposed.
UI hosts use `SWFactoryClient` over the runtime. `SubmitWorkOrderAsync(workOrder)` accepts
an explicit new order, including its workspace, and returns an AG-UI event stream.
`ContinueWorkOrderAsync(workOrderId, instructions)` reloads an existing order through
the runtime; it never creates an order or accepts a replacement workspace.
`WorkOrder.Create(description, workspace)` supplies initial identity/status/timestamps;
typing a message does not implicitly create an order inside a session.

The CLI execution path is deliberately direct:

```csharp
var workOrder = WorkOrder.Create(description, workspace);
var events = client.SubmitWorkOrderAsync(workOrder, cancellationToken);
await foreach (var update in events)
{
    renderer.DisplayEvent(update);
}
```

The client owns in-process execution independently of stream consumption, buffers ordered
events, and rejects overlapping operations and context resets while busy. `Cancel` requests
cooperative cancellation; the reader still receives the terminal event. Stream EOF occurs
only after producer cleanup. Disposing a partially read stream cancels and awaits its producer;
disposing the client also cancels and waits, even if no reader was started. Unexpected
failures propagate through the stream and disposal rather than becoming successful completion.
`ResetContext` clears conversation history without changing any saved order or workspace.
The existing workflow engine remains the only execution engine.

Both CLI modes set up a `ConsoleRenderer`, submit or continue an order, and display events
with `await foreach`. Interactive mode additionally reads requests from the renderer.
It does not manage execution tasks or poll their completion.
This is not a detached background service. The original task-based and streaming runtime
overloads remain available. A future web host can expose these work-order operations and
AG-UI events; an HTTP/SSE endpoint and React client are not implemented. Keeping work alive
after disconnection requires the host to own the client and cancellation lifetime.
The workspace belongs to the order, not to the runtime constructor. The runtime scopes
tools to that workspace and derives internal workflow requests from it.
The CLI has an explicit `Main`, separate option parsing and command handlers, and shared
terminal rendering. It never accesses repositories, constructs agents/engines, or manages
workflow history. Execution and conversation history remain in Application; this adds no
server or DI container. Showing an order does not create an Azure client or require Azure
credentials. Agent definitions are still loaded and validated when creating the runtime.

## Progressive workflows

`WorkflowEngine` always runs progressively via `OrchestrationOptions`; there is no
separate upfront-graph-design mode or `IWorkflowBuilder` anymore. Two reserved,
single-purpose agent roles replace the old upfront graph designer:

- `TeamBuilder` selects the team once, from the request and catalog descriptions only
  (no tools). It returns team IDs, rationale and optionally a direct assignment for a
  request one agent can fulfill. **The team is fixed once selected; it cannot be
  changed afterward.**
- `Orchestrator` facilitates the selected, now-fixed team. It receives the
  request/history, catalog, current team/plan, previous turns and decision audit, and
  chooses one action:

- `Discuss`: selected agents contribute sequentially with read-only capabilities and
  see earlier contributions. Real discussion text streams to Chat.
- `Assign`: schedule one selected agent to do concrete work. With a plan, assignments
  must reference an unfinished, unblocked task/subtask whose dependencies are Done.
- `RevisePlan`: add or revise pending work using existing Plan/Task/Subtask models.
  Graphs must be acyclic; completed work cannot be removed or rewritten. Work can be
  marked Done only after an associated assignment finishes (or all child subtasks
  are Done). This is an agent assessment, not proof of correctness or test execution.
- `Clarify`: save `NeedsInput` with a question. Answer through a new interactive
  request with chat context; this does not resume a suspended execution.
- `Complete`: close only after execution work occurred, required plan work is Done,
  and there is no outstanding rejected review. Reviews are optional explicit assignments.

The Orchestrator must use team contributions and actual results to elaborate the work,
not assume a complete design upfront. Plans and discussion are optional for small work.
The default agent instructions favor one direct assignment and a completion decision
for clear, small requests (including a minimal Hello World app). Routine file inspection
belongs in execution; extra review needs a request-specific reason, not just a completed
implementation. Discussion addresses a concrete unresolved question with brief contributions.
These are prompt guidelines, not a latency guarantee or a new engine branch; complex
requests can still use the existing discussion, planning and review capabilities.
Discussion assignments carry the orchestrator's specific unresolved question rather than
a generic request to revisit the entire project. Contributions should be one or two short
sentences; decision rationales should normally be one sentence. The default Developer
reports changes, saved files and verification limitations in at most three short bullets
unless more detail is requested. Resolved work should not trigger another discussion about
whether to finish or perform optional checks. These are model instructions, not enforced
output-length limits; responses are not hidden or truncated by the renderer.
Unless TeamBuilder supplied a direct assignment, a team discussion is required before
assigning work or adopting a plan; even the direct path must discuss before introducing
a plan. Execution is sequential in this version. The engine is role-independent.

`Workflow` in a progressive result is an audit of scheduled assignments/discussion,
not a forecast of the remaining flow. `Orchestration` preserves selection rationale,
decisions and plan revisions. `Plan` holds the latest validated plan.
The repository atomically replaces the same run document at selection, validated
decision, scheduled assignment and validated-response boundaries. These snapshots use
`InProgress`; only a final saved result emits `WorkflowFinished`/`RUN_FINISHED`.
A crash, cancellation or error can leave the last `InProgress` checkpoint; it is not
a completed result and there is no restart/resume or file rollback yet. `FinishedAt`
on an `InProgress` snapshot is its checkpoint time, not an execution completion time.

Budgets are independent and configurable under `Workflow`:

| Setting | Default | Allowed | Counts |
|---|---:|---|---|
| `MaximumTurns` | 6 | 1-20 | Execution assignments |
| `MaximumDiscussionTurns` | 12 | 1-100 | Individual planning-agent contributions |
| `MaximumDecisions` | 20 | 1-100 | Applied decisions, including a direct initial assignment |
| `MaximumTotalTurns` | 20 | 1-20 | Discussion plus execution assignments |

Selection is one TeamBuilder call; each decision needs at most one Orchestrator
call. Discussion also consumes the total-turn budget. Exhaustion saves
`TurnLimitReached`, never `Completed`. Set larger budgets deliberately for complex
requests. Neither agent can increase them through its response.

Selection and decision calls request separate, schema-constrained JSON response
formats through Agent Framework/Azure OpenAI. Both the TeamBuilder and Orchestrator
deployments must support JSON-schema structured outputs. Discussion and ordinary
execution remain text streams.
Application still parses and validates the returned values; invalid, empty, null,
or Markdown-wrapped output fails explicitly, never becomes a default
decision. Parse errors identify the phase and expected contract without logging the
response body. Unsupported deployments fail rather than silently reverting to prompt-only JSON.

## Streaming clients

The CLI consumes AG-UI events **in process**, with no HTTP server:
`IWorkflowRunner` / `WorkflowEngine` -> `AgUIWorkflowAdapter` / `IAgUIRunner` -> CLI rendering.
Application updates and Domain models have no Microsoft Agent Framework or AG-UI dependency.
Infrastructure translates actual Agent Framework streaming text into application text deltas.
The existing `WorkflowEngine.RunAsync` API still returns a persisted result by consuming the same execution stream; it does not run the workflow twice.

The adapter implements a small outbound subset of [AG-UI 1.0](https://docs.ag-ui.com/spec/1.0/index.md):
`RUN_STARTED`, `STEP_STARTED` / `STEP_FINISHED`, `TEXT_MESSAGE_START` /
`TEXT_MESSAGE_CONTENT` / `TEXT_MESSAGE_END`, `RUN_FINISHED`, `RUN_ERROR`, and `CUSTOM`.
`AgUIJson.Serialize` produces protocol JSON with a `type` discriminator and camel-case fields.
Each invocation currently gets its own thread ID (equal to its run ID); there is no conversation resume support.
Interactive mode uses Application's `ChatSession` to attach earlier runs as request
context; it does not reuse an Agent Framework session or an AG-UI thread.
Step invocations and text messages have distinct IDs even when review loops revisit a step.
Selection and orchestration are shown through `CUSTOM` events named `swfactory.phase`;
structured orchestrator JSON is not dumped into Chat. Selection rationale, planning
decisions and clarification questions are rendered as readable messages.
Text is provisional: review JSON is validated only after all of its text arrives.
Tool execution still works, but tool-call arguments/results and reasoning are not exposed in this initial stream.

In an interactive terminal, Spectre.Console displays a centered `SWFactory` title on
a single muted-blue header row, followed by a conversation panel and a compact
status footer (four rows including its borders at all supported widths). Panels have
no area titles. On empty startup, the conversation shows a centered
`Welcome to SWFactory` with a factory emoji when the terminal reports Unicode support
(plain text otherwise), and `What would you like to build or change?` when space allows.
The welcome disappears after the first message; startup does not imply agents are working.
Emoji appearance depends on the terminal font. The footer omits the
run ID; IDs remain in run summaries, diagnostics, and saved results. Interactive mode adds an
editable three-line input panel between the conversation and footer.
Empty input shows the dim placeholder `Type your message...`, or
`Draft your next message...` while busy; the placeholder is not submitted as text.
Dim shortcut hints and notices occupy a separate bottom row inside the input border,
below its three editable lines. Colored agent headings, review decisions, and panel borders distinguish
conversation from run state; errors are red, successful completion green, and stops yellow.
The footer has two content lines: `Elapsed 00:02:47  Turns 1  Agent Developer`,
then the current status. Long agent names and statuses are clipped to fit the terminal.
An ASCII line spinner animates beside the status while active and disappears when idle or finished.
The CLI uses UTF-8 output, but the spinner does not depend on Unicode font support or terminal detection.
Elapsed time and the spinner refresh during silent model/tool work; neither proves tool activity.
The conversation window follows the latest text; older content remains in the saved transcript.
Review responses are buffered until validated and displayed as `Approved` or
`Changes requested` plus feedback, rather than raw JSON. Display metadata comes from the
AG-UI `CUSTOM` event `swfactory.step`; the renderer does not recognize hard-coded agent roles.
Execution does not print raw workflow/result JSON; it ends with status, duration, workflow
run ID. Saved-result paths are not displayed in the conversation or summaries.
Use `--show-workorder` to inspect the order and its results.
Redirected output, non-interactive terminals, and terminals smaller than 45 columns by
14 rows use a plain-text conversation and summary without live redraws.
The protocol result uses camel-case property names and string enum values; existing
on-disk result property names are retained; progressive audit fields
and additional statuses are additive.
`RUN_FINISHED` is emitted only after persistence succeeds. A normal terminal step has a `success`
protocol outcome, which does not imply code approval, testing, or deployment.
A turn-limit or clarification stop first emits `CUSTOM` named `swfactory.result` containing
the saved `TurnLimitReached` or `NeedsInput` result, then `RUN_FINISHED` with outcome `{ "type": "cancelled" }`
and no `result`, as required by the AG-UI 1.0 cancelled-outcome contract.

In interactive mode, Ctrl+C cancels only the active run and keeps the session open;
when idle, Ctrl+C exits. One-shot execution still cancels and exits with code 130.
Cancellation that aborts execution,
invalid review responses, and provider/persistence failures terminate the protocol stream with
`RUN_ERROR`, not a successful finish. Provider error details are not sent over AG-UI.
The adapter logs failures through its required `ILogger<AgUIWorkflowAdapter>`.
After the live display closes, the CLI writes the exception, inner exceptions, and stack trace to local stderr, together
with the run ID, phase, step, and agent context. The configured Azure API key is redacted.
Cancellation is reported without an unexpected-error stack trace. To retain diagnostics,
redirect stderr to a private file; exception details may contain paths or project information.
Stopping enumeration disposes upstream streams; no background execution, replay, or rollback of
files already written is provided. Consumers must read to a terminal event; abandoning the stream
does not mean completion. A future HTTP/SSE host can serialize these same events for React;
this change does not add an HTTP endpoint or a full AG-UI request/history API.

## Run

When `read_file` cannot find a file or its parent directory, it returns an explicit
`ERROR` response to the agent instead of aborting the workflow. The agent can correct
the path or, if granted `write_file`, create the requested file. Missing files are
not treated as empty content. Workspace-safety violations, permission errors, other
I/O failures, and cancellation still propagate.

Requires .NET 10 and an Azure OpenAI chat deployment. Set `AzureOpenAI:Endpoint` and `AzureOpenAI:Deployment` in `src/SWFactory.CLI/appsettings.json` (or via environment variables `AzureOpenAI__Endpoint` and `AzureOpenAI__Deployment`). Keep the API key outside source control:

```powershell
$env:AzureOpenAI__ApiKey = "<your-key>"
New-Item -ItemType Directory -Force -Path testdata\workspaces\example-project
dotnet run --project src\SWFactory.CLI -- --workspace "testdata\workspaces\example-project"
dotnet run --project src\SWFactory.CLI -- --workspace "C:\path\to\existing-workspace"
dotnet run --project src\SWFactory.CLI -- --new-workorder "Add an audit trail to the order API" --workspace "C:\path\to\existing-workspace"
dotnet run --project src\SWFactory.CLI -- --show-workorder "<work-order-guid>"
dotnet run --project src\SWFactory.CLI -- --continue-workorder "<work-order-guid>"
dotnet run --project src\SWFactory.CLI -- --continue-workorder "<work-order-guid>" --message "Use PostgreSQL"
dotnet run --project src\SWFactory.CLI -- --help
dotnet test SWFactory.sln
```

The workspace must already exist. The CLI resolves it to an absolute path on the new
`WorkOrder`; the runtime supplies it to internal workflow requests and workspace-scoped
tools. Launching `swfactory --workspace "directory"` without a work-order command opens
an empty interactive prompt. Starting without an explicit workspace is rejected; the CLI
never defaults to the current directory.

For local experiments, the supplied CLI configuration stores repositories in
`testdata\repositories`, alongside disposable workspaces in `testdata\workspaces`.
The entire `testdata` directory is Git-ignored. These paths are relative to the working
directory; launch from the repository root for this layout. A workspace must still be
selected explicitly. Other hosts can choose different paths; the runtime's unconfigured
repository-directory fallback remains `repositories`.

No work order is created or executed until the first request is submitted. Follow-ups
continue that same order, and its ID is printed when leaving the interactive view.
Empty start requires an interactive terminal; redirected or undersized terminals receive
an explicit error instead of starting work.
`--workspace` remains required with `--new-workorder` and is rejected with show/continue
commands, because existing orders own their workspace. `--message` is optional and valid
only with `--continue-workorder`. Explicit work-order commands are mutually exclusive;
unknown, duplicate, or incompatible options fail with exit code 2.
**Use a disposable workspace for experiments:** an agent with `write_file` can create
directories and overwrite files within it, including existing source files. No command
execution or automatic build/test is available.

New and continued orders start executing immediately. With unredirected terminal input
and output, interactive support, and at least 45 columns by 14 rows, the CLI stays open
for follow-ups on the same work order. Otherwise it executes once and exits, including
when output is redirected for scripts. There is no separate interactive command.

In the interactive view, type a follow-up into the three-line middle prompt panel and
press Enter to start another workflow execution. Shift+Enter inserts a newline; long
drafts wrap and scroll to keep the cursor visible. Left/Right, Home/End, Backspace/Delete edit the request; Esc
clears the draft. You may draft the next request while a run is active, but submission is
disabled until it finishes. Press Ctrl+C to cancel the active run without leaving the
session, or to exit when idle; `/exit` remains available while idle. Cancellation is
cooperative: the active stream is drained and disposed before another request can start,
and files already written are not rolled back. Requests execute serially in the same workspace.
The interactive dashboard uses the terminal's alternate screen on ANSI-capable terminals,
restoring the previous screen when the session exits, including on errors. The full dashboard
and run summary are not left in shell output; the work-order ID is retained for later use.
Without ANSI support, exact previous-screen restoration is unavailable.
The CLI also restores its previous output encoding on exit.
Each gets a separate workflow and result, but the full session history is supplied to
both orchestration and every step agent, so follow-ups such as "now add tests
for that" can refer to previous prompts and responses.
History contains earlier prompts, planning notes, validated completed agent turns, run IDs, and actual
workflow statuses. Runs without a persisted result have a null status and an error code;
unvalidated partial responses are not included. History is untrusted context, never a
tool/permission grant or proof of testing, approval, or deployment.
The conversation window retains earlier prompts and completed messages while the footer
tracks the current run. Enter `/clear` while idle to reset both context and the visible
conversation, while retaining the same work order. This does not delete workspace files
or previously saved results.
History lasts only for this process. `--continue-workorder` in a new process loads the
saved order's description, workspace, and workflow-run IDs, but starts a fresh conversation.
It does not replay prior messages, reconstruct plans, or resume a suspended workflow.
Supply enough context in `--message` when continuing across processes. Without a message,
the runtime asks to continue working on the order's original description.
Saved results include the request's history snapshot, so keep them private.
No automatic truncation or summarization is applied: long sessions use more model context,
can reach the provider's context limit, and may need `/clear`. One-shot execution starts
without previous history. Recorded results remain available through `--show-workorder`.
Error diagnostics are printed after leaving the live display.
Redirection and smaller terminals automatically use one-shot plain-text output.

Define one agent per `.yml` or `.yaml` file in `src/SWFactory.Infrastructure/Agents/Definitions/`.
The CLI copies them to output. Each has a matching `role`, a descriptive `description`
(used for team selection), multiline `instructions`, optional `deployment`, and trusted
`tools` IDs. Two reserved role names identify structurally privileged agents instead of
a per-agent flag: exactly one definition must have `role: TeamBuilder` (selects the team;
no tools) and exactly one must have `role: Orchestrator` (facilitates the fixed team; no
file tools). Both are excluded from selectable work agents. `AgentDefinitionLoader`
already requires each role to be unique and match its file name, so duplicates of either
reserved role are structurally impossible. Explicit review assignments return
JSON `{ "approved": true|false, "feedback": "..." }`. Responses are validated before
being recorded as completed turns. No run status implies human approval or deployment.

Agents opt into registered tools through YAML. `AgentToolRegistry` registers
`current_utc_time`, `read_file`, `list_files`, and `write_file`. The default Developer
can inspect/write files, Reviewer can inspect, Orchestrator has no file tools, and
TeamBuilder has no tools at all.
`list_files` lists one directory level (use `.` for root), at most 2000 entries.
Paths must remain relative to the workspace; escapes and existing reparse points are
rejected. Unknown/duplicate tools fail at startup. During selection, orchestration
and discussion, `IAgentFactory.CreateOrchestration` exposes only the intersection of an agent's
configured tools and Infrastructure's trusted read-only allowlist. Writes and new
unclassified capabilities are excluded even when the agent normally has them.
To add a tool, register it before naming it in YAML; explicitly classify it in the
read-only policy only if safe for planning. Model decisions cannot grant capabilities.
There is **no MCP access** or write-approval gate in this PoC.

The progressive loop reuses Domain's `Plan` with `Task` and optional `Subtask` entries.
Each has an ID, title, status (`Planned`, `ToDo`, `InProgress`, `Done`, `Blocked`),
description, and dependencies. Task dependencies refer to tasks in the same plan;
subtask dependencies refer to siblings. IDs must be unique and dependencies acyclic.
The plan also records validation intentions and risks; they do not mean validation ran.

Workflow results are stored as JSON in the configured `RepositoriesDirectory`'s `workflows` subdirectory (default `repositories/workflows` relative to the working directory). Earlier results without `Status` cannot be loaded as completed runs. Earlier standalone plan and collaboration runs are unsupported. Keep this directory private: requests, workflows and discussion may contain sensitive project information. The API key is never written to results. Never add keys to `appsettings.json`.

The former `RunDirectory` setting is replaced by `RepositoriesDirectory`. To retain existing
data, move the contents of the old storage directory into the new one and rename its
`orders` subdirectory to `workorders`. No documents or execution identifiers need changing.
Storage migration is manual, not performed automatically at startup.

A `WorkOrder` represents the higher-level unit of work the factory was asked to do; it can
span multiple workflow runs (for example, follow-up prompts in an interactive session all
belong to one order). It has an explicit identity, description, workspace, and
`WorkflowRunIds`. The CLI creates it before passing it to the runtime.
`WorkOrderTrackingRunner` tracks the supplied order, records each execution's ID, and maps
that execution's `WorkflowStatus` onto `WorkOrderStatus`
(`NeedsInput` -> `PausedForInput`, `TurnLimitReached` -> `Failed`, an unhandled exception ->
`Failed`, cancellation -> `Cancelled`). Only one run may be active per order at a time;
starting a run while the order's last known status is `InProgress` throws instead of starting
a second, overlapping run. The runtime holds a repository execution lease throughout the
stream; JSON storage uses an exclusive, automatically released lock file so separate CLI
processes cannot execute the same order concurrently. Each continuation reloads the saved
order under that lease to preserve runs added by other hosts. A stale `InProgress` order
is rejected explicitly; crash/checkpoint recovery is not implemented. Orders are
stored as JSON in the `RepositoriesDirectory`'s `workorders` subdirectory (default `repositories/workorders`),
alongside and independent of the `workflows` subdirectory. `--show-workorder "<workOrderId>"` asks
the runtime for the order and its workflow results, reporting absent run documents
explicitly in `MissingWorkflowRunIds` (for example, failure before the first checkpoint).
Code uses `WorkflowRunResult` and `WorkflowRunId`; AG-UI retains its required `runId`
wire name. The order's on-disk `RunIds` field is retained for compatibility while its C#
property is `WorkflowRunIds`. Older orders without a workspace cannot be continued;
the runtime rejects them rather than guessing a directory.
