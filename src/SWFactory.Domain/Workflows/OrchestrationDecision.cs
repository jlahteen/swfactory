using SWFactory.Domain.Planning;
using System.Text.Json.Serialization;

namespace SWFactory.Domain.Workflows;

public sealed record OrchestrationDecision(
    [property: JsonRequired] OrchestrationAction Action,
    [property: JsonRequired] string Rationale,
    WorkItem? Assignment = null,
    Plan? Plan = null,
    string? Question = null);
