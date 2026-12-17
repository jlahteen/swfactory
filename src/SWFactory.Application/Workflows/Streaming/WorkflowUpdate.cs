namespace SWFactory.Application.Workflows.Streaming;

public abstract record WorkflowUpdate(Guid WorkflowRunId, DateTimeOffset At);
