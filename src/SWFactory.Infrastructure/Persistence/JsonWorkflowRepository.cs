using SWFactory.Application.Workflows;
using SWFactory.Domain.Workflows;

namespace SWFactory.Infrastructure.Persistence;

public sealed class JsonWorkflowRepository(string directory) : IWorkflowRepository
{
    private readonly JsonDocumentStore<WorkflowRunResult> store = new(directory);

    public Task SaveAsync(WorkflowRunResult result, CancellationToken cancellationToken) =>
        store.SaveAsync(result.Id, result, cancellationToken);

    public Task<WorkflowRunResult?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        store.FindAsync(id, cancellationToken);
}
