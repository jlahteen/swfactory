namespace SWFactory.Domain.Workflows;

public sealed record WorkflowStep(
    string Id,
    string AgentId,
    string Task,
    bool IsReview = false);
