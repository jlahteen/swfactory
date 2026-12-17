namespace SWFactory.Application.Workflows.Streaming;

public sealed record WorkflowTextDelta(Guid WorkflowRunId, DateTimeOffset At, int Sequence, string Text)
    : WorkflowUpdate(WorkflowRunId, At);
