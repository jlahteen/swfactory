using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows.Streaming;

public sealed record WorkflowDesigned(Guid WorkflowRunId, DateTimeOffset At, WorkflowDefinition Definition)
    : WorkflowUpdate(WorkflowRunId, At);
