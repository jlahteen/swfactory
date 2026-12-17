using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows.Streaming;

public sealed record WorkflowStepFinished(Guid WorkflowRunId, DateTimeOffset At, WorkflowTurn Turn)
    : WorkflowUpdate(WorkflowRunId, At);
