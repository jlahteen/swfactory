using SWFactory.Domain.Workflows;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.Infrastructure.AgUI;

public interface IAgUIRunner
{
    IAsyncEnumerable<AgUIEvent> RunStreamingAsync(
        WorkflowRequest request, CancellationToken cancellationToken = default);
}
