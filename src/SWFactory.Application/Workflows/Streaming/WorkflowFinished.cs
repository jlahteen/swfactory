using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows.Streaming;

public sealed record WorkflowFinished(Guid WorkflowRunId, DateTimeOffset At, WorkflowRunResult Result)
    : WorkflowUpdate(WorkflowRunId, At);
