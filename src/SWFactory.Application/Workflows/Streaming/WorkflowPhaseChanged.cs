namespace SWFactory.Application.Workflows.Streaming;

public sealed record WorkflowPhaseChanged(Guid WorkflowRunId, DateTimeOffset At, string Phase, string Message)
    : WorkflowUpdate(WorkflowRunId, At);
