using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows;

public interface IWorkflowRepository
{
    Task SaveAsync(WorkflowRunResult result, CancellationToken cancellationToken);
    Task<WorkflowRunResult?> FindAsync(Guid id, CancellationToken cancellationToken);
}
