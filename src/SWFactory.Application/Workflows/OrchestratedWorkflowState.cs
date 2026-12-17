using SWFactory.Domain.Agents;
using SWFactory.Domain.Planning;
using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows;

internal sealed class OrchestratedWorkflowState(
    Guid id, WorkflowRequest request, IReadOnlyList<AgentDescriptor> catalog, DateTimeOffset started)
{
    private readonly HashSet<string> executedTasks = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Team { get; } = [];
    public List<WorkflowTurn> Turns { get; } = [];
    public List<WorkflowStep> Steps { get; } = [];
    public List<OrchestrationRecord> Records { get; } = [];
    public Plan? Plan { get; private set; }
    public int DiscussionTurns { get; set; }
    public int ExecutionTurns { get; set; }
    private bool unresolvedReview;
    private bool discussionRequired;

    public void Select(AgentSelection selection)
    {
        discussionRequired = selection.DirectAssignment is null;
        if (selection.AgentIds is null || selection.AgentIds.Count == 0 ||
            selection.AgentIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != selection.AgentIds.Count ||
            string.IsNullOrWhiteSpace(selection.Rationale))
        {
            throw new InvalidDataException("Agent selection requires a unique, nonempty team and rationale.");
        }

        foreach (var agent in selection.AgentIds)
        {
            RequireKnownAgent(agent);
            Team.Add(agent);
        }
    }

    public void Validate(OrchestrationDecision decision)
    {
        if (!Enum.IsDefined(decision.Action) || string.IsNullOrWhiteSpace(decision.Rationale) ||
            (decision.Assignment is not null && decision.Action != OrchestrationAction.Assign) ||
            (decision.Plan is not null && decision.Action != OrchestrationAction.RevisePlan) ||
            (decision.Question is not null && decision.Action != OrchestrationAction.Clarify))
        {
            throw new InvalidDataException("Orchestration decision has an invalid action, rationale or payload.");
        }

        if (discussionRequired && decision.Action is OrchestrationAction.Assign or OrchestrationAction.RevisePlan ||
            decision.Action == OrchestrationAction.RevisePlan && DiscussionTurns == 0)
        {
            throw new InvalidDataException("The selected team must discuss before planning or assigning this work.");
        }

        switch (decision.Action)
        {
            case OrchestrationAction.Assign:
                ValidateAssignment(decision.Assignment);
                break;
            case OrchestrationAction.RevisePlan:
                Plan = Plan.ValidateRevision(Plan, decision.Plan, executedTasks);
                break;
            case OrchestrationAction.Clarify when string.IsNullOrWhiteSpace(decision.Question):
                throw new InvalidDataException("Clarification requires a question.");
            case OrchestrationAction.Complete:
                if (ExecutionTurns == 0 || unresolvedReview || Plan is not null && Plan.Tasks.Any(task =>
                    task.Status != WorkStatus.Done || task.Subtasks.Any(subtask => subtask.Status != WorkStatus.Done)))
                {
                    throw new InvalidDataException("Cannot finish with no executed work or unresolved plan tasks.");
                }
                break;
        }
    }

    public void FinishDiscussion() => discussionRequired = false;

    public void FinishAssignment(WorkItem work, bool? approved)
    {
        if (approved is { } reviewed)
        {
            unresolvedReview = !reviewed;
        }

        if (work.PlanTaskId is not null)
        {
            executedTasks.Add(work.PlanTaskId);
        }
    }

    public WorkflowOrchestrationContext Context() =>
        new(request, catalog, Team.ToArray(), Plan, Turns.ToArray(), Records.ToArray());

    public void Record(string phase, string rationale, OrchestrationDecision? decision, DateTimeOffset at) =>
        Records.Add(new OrchestrationRecord(Records.Count + 1, phase, rationale, Team.ToArray(), Plan, decision, at));

    public WorkflowRunResult Snapshot(WorkflowStatus status, DateTimeOffset at, string? question = null)
    {
        // This graph is an audit of assignments already scheduled, not a prediction of future work.
        var steps = Steps.Count == 0
            ? new[] { new WorkflowStep("orchestration", Team[0], "Orchestrate the request") }
            : Steps.ToArray();
        return new WorkflowRunResult(id, request,
            new WorkflowDefinition("Progressive workflow", steps[0].Id, Math.Min(20, steps.Length), steps),
            status, Turns.ToArray(), started, at)
        {
            Orchestration = Records.ToArray(),
            Plan = Plan,
            Question = question
        };
    }

    private void RequireKnownAgent(string? agent)
    {
        if (string.IsNullOrWhiteSpace(agent) ||
            !catalog.Any(item => string.Equals(item.Id, agent, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException($"Unknown agent '{agent}'.");
        }
    }

    private void ValidateAssignment(WorkItem? work)
    {
        if (work is null || string.IsNullOrWhiteSpace(work.Task) ||
            !Team.Contains(work.AgentId, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Assignments require a task and an agent selected for the team.");
        }

        if (Plan is null)
        {
            if (work.PlanTaskId is not null)
            {
                throw new InvalidDataException("An assignment references a missing plan.");
            }
            return;
        }

        Plan.RequireReadyWork(work.PlanTaskId);
    }
}
