using SWFactory.Application.WorkOrders;
using SWFactory.Domain.WorkOrders;

namespace SWFactory.Infrastructure.Persistence;

public sealed class JsonWorkOrderRepository(string directory) : IWorkOrderRepository
{
    private readonly JsonDocumentStore<WorkOrder> store = new(directory);

    public ValueTask<IAsyncDisposable> AcquireExecutionAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        try
        {
            IAsyncDisposable lease = new FileStream(Path.Combine(directory, $"{id:D}.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return ValueTask.FromResult(lease);
        }
        catch (IOException exception)
        {
            throw new IOException(
                $"Could not acquire exclusive execution access for work order {id:D}: {exception.Message}", exception);
        }
    }

    public Task SaveAsync(WorkOrder workOrder, CancellationToken cancellationToken) =>
        store.SaveAsync(workOrder.Id, workOrder, cancellationToken);

    public Task<WorkOrder?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        store.FindAsync(id, cancellationToken);
}
