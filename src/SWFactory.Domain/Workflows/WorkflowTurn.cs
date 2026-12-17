namespace SWFactory.Domain.Workflows;

public sealed record WorkflowTurn(
    int Sequence,
    string StepId,
    string AgentId,
    string Content,
    DateTimeOffset At);
