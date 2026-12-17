using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using SWFactory.Application.Agents;
using SWFactory.Application.Workflows.Streaming;
using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows;

public sealed class WorkflowEngine(
    IAgentFactory agents,
    IWorkflowRepository repository,
    TimeProvider clock,
    OrchestrationOptions orchestration,
    int maximumTurns = 6) : IWorkflowRunner
{
    public async Task<WorkflowRunResult> RunAsync(
        WorkflowRequest request, CancellationToken cancellationToken = default)
    {
        await foreach (var update in RunStreamingAsync(request, cancellationToken))
        {
            if (update is WorkflowFinished finished)
            {
                return finished.Result;
            }
        }

        throw new InvalidOperationException("The workflow ended without a result.");
    }

    public async IAsyncEnumerable<WorkflowUpdate> RunStreamingAsync(
        WorkflowRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            throw new ArgumentException("A software request is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.Workspace))
        {
            throw new ArgumentException("A workspace directory is required.", nameof(request));
        }

        if (maximumTurns is < 1 or > 20)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumTurns));
        }

        if (orchestration.MaximumDecisions is < 1 or > 100 ||
            orchestration.MaximumDiscussionTurns is < 1 or > 100 ||
            orchestration.MaximumTotalTurns is < 1 or > 20)
        {
            throw new InvalidOperationException("Orchestration limits must be between 1 and 100.");
        }

        var id = Guid.NewGuid();
        var started = clock.GetUtcNow();
        yield return new WorkflowStarted(id, started);
        yield return new WorkflowPhaseChanged(id, clock.GetUtcNow(), "Selecting agents", "Choosing the initial team.");
        var catalog = agents.Discover();
        if (catalog.Count == 0 || catalog.Any(item =>
                string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Description)) ||
            catalog.Select(item => item.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != catalog.Count)
        {
            throw new InvalidDataException("Agent catalog must contain unique, described agents.");
        }

        var state = new OrchestratedWorkflowState(id, request, catalog, started);
        var selection = await orchestration.Orchestrator.SelectAsync(request, catalog, cancellationToken);
        state.Select(selection);
        state.Record("Selection", selection.Rationale, null, clock.GetUtcNow());
        await repository.SaveAsync(state.Snapshot(WorkflowStatus.InProgress, clock.GetUtcNow()), cancellationToken);
        yield return new WorkflowDesigned(id, clock.GetUtcNow(),
            state.Snapshot(WorkflowStatus.InProgress, clock.GetUtcNow()).Workflow with
            {
                MaxTurns = orchestration.MaximumTotalTurns
            });
        yield return new WorkflowPhaseChanged(id, clock.GetUtcNow(), "Team selected",
            $"{string.Join(", ", state.Team)}: {selection.Rationale}");

        OrchestrationDecision? pending = selection.DirectAssignment is null ? null
            : new OrchestrationDecision(OrchestrationAction.Assign, selection.Rationale, selection.DirectAssignment);
        var terminalStatus = WorkflowStatus.TurnLimitReached;
        string? question = null;
        for (var decisions = 0; decisions < orchestration.MaximumDecisions; decisions++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new WorkflowPhaseChanged(id, clock.GetUtcNow(), "Orchestrating",
                "Evaluating current evidence and deciding the next work.");
            var decision = pending ?? await orchestration.Orchestrator.DecideAsync(Context(decisions), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            pending = null;
            state.Validate(decision);
            state.Record(decision.Action.ToString(), decision.Rationale, decision, clock.GetUtcNow());
            await repository.SaveAsync(state.Snapshot(WorkflowStatus.InProgress, clock.GetUtcNow()), cancellationToken);
            var explanation = decision.Action switch
            {
                OrchestrationAction.Clarify => decision.Question!,
                OrchestrationAction.Assign => $"{decision.Assignment!.AgentId}: {decision.Assignment.Task}\n{decision.Rationale}",
                OrchestrationAction.RevisePlan => $"{decision.Rationale}\n{state.Plan!.Summary}\n" +
                    string.Join("\n", state.Plan.Tasks.SelectMany(task =>
                        new[] { $"{task.Id} [{task.Status}] {task.Title}" +
                            (task.Dependencies.Count == 0 ? "" : $" (after {string.Join(", ", task.Dependencies)})") }
                        .Concat(task.Subtasks.Select(subtask => $"  {subtask.Id} [{subtask.Status}] {subtask.Title}" +
                            (subtask.Dependencies.Count == 0 ? "" : $" (after {string.Join(", ", subtask.Dependencies)})"))))),
                _ => decision.Rationale
            };
            yield return new WorkflowPhaseChanged(id, clock.GetUtcNow(), decision.Action.ToString(), explanation);

            if (decision.Action == OrchestrationAction.Complete)
            {
                terminalStatus = WorkflowStatus.Completed;
                break;
            }

            if (decision.Action == OrchestrationAction.Clarify)
            {
                terminalStatus = WorkflowStatus.NeedsInput;
                question = decision.Question;
                break;
            }

            var discussion = decision.Action == OrchestrationAction.Discuss;
            var assignments = discussion
                ? state.Team.Select(agent => new WorkItem(agent,
                    $"Address this unresolved question: {decision.Rationale}\n" +
                    "Give a recommendation and any concrete blocker in at most two short sentences. " +
                    "Do not repeat known context, list optional checks, or execute changes.")).ToArray()
                : decision.Action == OrchestrationAction.Assign ? new[] { decision.Assignment! } : [];
            var exhausted = false;
            foreach (var work in assignments)
            {
                if (state.Turns.Count >= orchestration.MaximumTotalTurns ||
                    state.ExecutionTurns >= maximumTurns && !discussion ||
                    discussion && state.DiscussionTurns >= orchestration.MaximumDiscussionTurns)
                {
                    exhausted = true;
                    break;
                }

                if (discussion)
                {
                    state.DiscussionTurns++;
                }
                else
                {
                    state.ExecutionTurns++;
                }

                var sequence = state.Turns.Count + 1;
                var step = new WorkflowStep($"work-{sequence}", work.AgentId, work.Task, IsReview: !discussion && work.IsReview);
                state.Steps.Add(step);
                await repository.SaveAsync(state.Snapshot(WorkflowStatus.InProgress, clock.GetUtcNow()), cancellationToken);
                yield return new WorkflowStepStarted(id, clock.GetUtcNow(), sequence, step);
                var agent = discussion ? orchestration.AgentFactory.CreateOrchestration(work.AgentId) : agents.Create(work.AgentId);
                var text = new StringBuilder();
                await foreach (var delta in agent.RespondStreamingAsync(JsonSerializer.Serialize(new
                {
                    Mode = discussion ? "Discussion" : "Execution",
                    Context = Context(decisions + 1),
                    work.Task,
                    work.PlanTaskId,
                    work.IsReview,
                    ResponseContract = work.IsReview
                        ? "Return only JSON with boolean approved and nonempty string feedback."
                        : discussion
                        ? "Answer the stated question concisely with your recommendation and any concrete blocker. " +
                          "Do not claim unperformed actions."
                        : "Respond with your contribution, evidence, and any blockers. Do not claim unperformed actions."
                }), cancellationToken).WithCancellation(cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    text.Append(delta);
                    yield return new WorkflowTextDelta(id, clock.GetUtcNow(), sequence, delta);
                }

                var answer = text.ToString();
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(answer))
                {
                    throw new InvalidDataException($"Agent '{work.AgentId}' returned an empty response.");
                }

                bool? approved = null;
                if (step.IsReview)
                {
                    try
                    {
                        var review = JsonSerializer.Deserialize<ReviewDecision>(answer,
                            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (review?.Approved is null || string.IsNullOrWhiteSpace(review.Feedback))
                        {
                            throw new InvalidDataException("Review requires approved and feedback.");
                        }
                        approved = review.Approved;
                    }
                    catch (JsonException exception)
                    {
                        throw new InvalidDataException("Review must be valid JSON.", exception);
                    }
                }

                state.Turns.Add(new WorkflowTurn(sequence, step.Id, work.AgentId, answer, clock.GetUtcNow()));
                if (!discussion)
                {
                    state.FinishAssignment(work, approved);
                }

                await repository.SaveAsync(state.Snapshot(WorkflowStatus.InProgress, clock.GetUtcNow()), cancellationToken);
                yield return new WorkflowStepFinished(id, clock.GetUtcNow(), state.Turns[^1]);
            }

            if (exhausted)
            {
                break;
            }

            if (discussion)
            {
                state.FinishDiscussion();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var result = state.Snapshot(terminalStatus, clock.GetUtcNow(), question);
        await repository.SaveAsync(result, cancellationToken);
        yield return new WorkflowFinished(id, clock.GetUtcNow(), result);

        WorkflowOrchestrationContext Context(int appliedDecisions) => state.Context() with
        {
            RemainingDecisions = orchestration.MaximumDecisions - appliedDecisions,
            RemainingExecutionTurns = maximumTurns - state.ExecutionTurns,
            RemainingDiscussionTurns = orchestration.MaximumDiscussionTurns - state.DiscussionTurns,
            RemainingTotalTurns = orchestration.MaximumTotalTurns - state.Steps.Count
        };
    }

    private sealed record ReviewDecision(bool? Approved, string? Feedback);
}
