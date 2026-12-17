using SWFactory.Application.Workflows.Streaming;
using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows;

public interface IWorkflowRunner
{
    IAsyncEnumerable<WorkflowUpdate> RunStreamingAsync(
        WorkflowRequest request, CancellationToken cancellationToken = default);
}
