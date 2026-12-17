using System.Text.Json.Serialization;
using SWFactory.Domain.Planning;

namespace SWFactory.Domain.Workflows;

public sealed record WorkflowRunResult(
    Guid Id,
    WorkflowRequest Request,
    WorkflowDefinition Workflow,
    [property: JsonRequired] WorkflowStatus Status,
    IReadOnlyList<WorkflowTurn> Turns,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt)
{
    public IReadOnlyList<OrchestrationRecord> Orchestration { get; init; } = [];
    public Plan? Plan { get; init; }
    public string? Question { get; init; }
}
