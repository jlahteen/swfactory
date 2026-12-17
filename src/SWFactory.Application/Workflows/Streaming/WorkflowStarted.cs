namespace SWFactory.Application.Workflows.Streaming;

public sealed record WorkflowStarted(Guid WorkflowRunId, DateTimeOffset At) : WorkflowUpdate(WorkflowRunId, At);
