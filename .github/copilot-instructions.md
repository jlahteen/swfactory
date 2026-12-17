# SW Factory contributor instructions

SW Factory is a .NET 10/C# proof of concept for a simple, extensible software factory. Keep the core small: a request, a discoverable agent catalog, a dynamically built workflow, a bounded engine, and a reviewable result. Do not hard-code Developer, Reviewer, Test, Deploy, or other agent roles into the engine.

## Architecture

- Follow Clean Architecture: `Domain` owns workflow and planning concepts and their intrinsic rules; `Application` owns orchestration and ports; `Infrastructure` owns Azure OpenAI, YAML loading, tools, and persistence; `CLI` is a thin composition root. Dependencies point inward.
- Keep public concepts in their own files and use logical feature folders. Planning uses `Plan`, `Task`, and `Subtask` in `SWFactory.Domain.Planning`.
- Prefer the simplest change that preserves the generic workflow model. Do not introduce role-specific pipelines, unnecessary abstractions, or AutoMapper.
- Treat model-generated workflows and agent responses as untrusted. Validate graph structure, agent IDs, transitions, review responses, and turn limits before or during execution. A generated workflow may choose configured agents, but must never grant tools or permissions.
- `WorkflowStatus.Completed` means execution reached a terminal state, not that code was tested, approved by a human, or deployed. Report actual actions and results; do not infer them from agent claims.
- Keep streaming updates framework-independent in Application. Map them to AG-UI in Infrastructure; clients render protocol events, not Agent Framework types. Stream real text deltas, validate complete responses before completing steps, and report a finished run only after saving succeeds. Cancellation and errors must not appear as successful completion.
- The runtime uses progressive orchestration: select a fixed team from descriptions, optionally discuss, then schedule work and revise plans from actual results. Small requests may use one direct assignment. Never require a role-specific lifecycle or a complete upfront graph.
- Preserve orchestration and plan revisions; completed work must not be rewritten. Respect execution, discussion, decision and total budgets independently. `InProgress` checkpoints are not completed results; `NeedsInput` is a saved clarification outcome, not success.
- Hosts pass an explicit `WorkOrder` to `SWFactoryRuntime`; the order owns its workspace. Use `workOrder` for variables. Keep CLI `Main`, option parsing and command handlers separate; the CLI uses runtime operations, not repositories or engine internals.
- Use `WorkflowRunResult` for execution results and `WorkflowRunId`/`WorkflowRunIds` for execution identifiers. Preserve AG-UI's `runId` protocol field and the order's existing `RunIds` storage field.
- Continuation reloads the order under an exclusive repository execution lease. Preserve its identity, workspace and workflow-run lineage; cross-process conversation replay and stale-checkpoint recovery are not implemented.

## Agents and tools

- Define one agent per `.yml` or `.yaml` file in `src/SWFactory.Infrastructure/Agents/Definitions/`. The `role` must match the file name. Use YAML block scalars for multiline instructions; `deployment` is optional and `tools` lists trusted tool IDs. Two reserved role names identify structurally privileged agents instead of a per-agent flag: exactly one definition must have `role: TeamBuilder` (selects the team once; the team is then fixed) and exactly one must have `role: Orchestrator` (facilitates the fixed team).
- Load definitions through `AgentDefinitionLoader`. Register tool implementations in Infrastructure's `AgentToolRegistry`, not in the CLI or model-generated workflows. Grant capabilities through each agent's own `tools` list; reject unknown tool IDs explicitly.
- Selection, orchestration and discussion must use `IAgentFactory.CreateOrchestration`: configured capabilities intersected with the trusted read-only allowlist. Never grant write or unclassified tools during orchestration merely because an agent has them for execution.
- New agents such as Test or Deploy should normally require an agent definition and explicitly registered capabilities, not edits to `WorkflowEngine`. Dangerous actions need narrow permissions and explicit approval controls before use.
- File tools are scoped to `WorkflowRequest.Workspace`. Keep paths relative to that existing workspace, reject escapes and reparse points, and do not weaken these checks. `write_file` can overwrite files; use a disposable workspace for experiments. There is currently no command-execution, MCP, or human-approval tool.

## Working and verification

- Use the existing .NET solution and focused tests. Build with `dotnet build SWFactory.sln` and run relevant tests with `dotnet test SWFactory.sln` (or a narrower project/filter). Add focused tests for new behavior and safety boundaries.
- Never put Azure credentials in source, YAML, logs, or saved workflow results. Supply `AzureOpenAI__ApiKey` through the environment. Do not claim a live Azure exchange, file write, build, test, or deployment occurred unless it was verified.
- Keep generated workspaces and workflow results private; they can contain user requests and code. Explain limitations clearly rather than treating an agent's approval or a terminal workflow status as a delivery guarantee.
