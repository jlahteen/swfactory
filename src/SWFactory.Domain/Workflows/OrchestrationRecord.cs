using SWFactory.Domain.Planning;

namespace SWFactory.Domain.Workflows;

public sealed record OrchestrationRecord(
    int Sequence,
    string Phase,
    string Rationale,
    IReadOnlyList<string> Team,
    Plan? Plan,
    OrchestrationDecision? Decision,
    DateTimeOffset At);
