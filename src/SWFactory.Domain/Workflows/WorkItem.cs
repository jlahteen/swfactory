using System.Text.Json.Serialization;

namespace SWFactory.Domain.Workflows;

public sealed record WorkItem(
    [property: JsonRequired] string AgentId,
    [property: JsonRequired] string Task,
    string? PlanTaskId = null,
    bool IsReview = false);
