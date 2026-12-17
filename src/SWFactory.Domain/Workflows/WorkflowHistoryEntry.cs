using System.Text.Json.Serialization;

namespace SWFactory.Domain.Workflows;

public sealed record WorkflowHistoryEntry(
    Guid RunId,
    string Prompt,
    [property: JsonConverter(typeof(JsonStringEnumConverter<WorkflowStatus>))] WorkflowStatus? Status,
    IReadOnlyList<WorkflowTurn> Turns,
    string? ErrorCode = null)
{
    public IReadOnlyList<string> PlanningNotes { get; init; } = [];
}
