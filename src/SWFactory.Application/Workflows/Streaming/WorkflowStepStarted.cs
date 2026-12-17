using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows.Streaming;

public sealed record WorkflowStepStarted(Guid WorkflowRunId, DateTimeOffset At, int Sequence, WorkflowStep Step)
    : WorkflowUpdate(WorkflowRunId, At);
