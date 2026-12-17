using System.Text.Json.Serialization;

namespace SWFactory.Domain.Workflows;

public sealed record AgentSelection(
    [property: JsonRequired] IReadOnlyList<string> AgentIds,
    [property: JsonRequired] string Rationale,
    WorkItem? DirectAssignment = null);
