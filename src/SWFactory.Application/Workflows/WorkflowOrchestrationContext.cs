using SWFactory.Domain.Agents;
using SWFactory.Domain.Planning;
using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows;

public sealed record WorkflowOrchestrationContext(
    WorkflowRequest Request,
    IReadOnlyList<AgentDescriptor> AvailableAgents,
    IReadOnlyList<string> Team,
    Plan? Plan,
    IReadOnlyList<WorkflowTurn> PreviousTurns,
    IReadOnlyList<OrchestrationRecord> Decisions)
{
    public int? RemainingDecisions { get; init; }
    public int? RemainingExecutionTurns { get; init; }
    public int? RemainingDiscussionTurns { get; init; }
    public int? RemainingTotalTurns { get; init; }
}
