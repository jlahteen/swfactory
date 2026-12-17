using SWFactory.Domain.WorkOrders;

namespace SWFactory.Application.WorkOrders;

public interface IWorkOrderRepository
{
    /// <summary>Holds exclusive execution access across hosts until the returned lease is disposed.</summary>
    ValueTask<IAsyncDisposable> AcquireExecutionAsync(Guid id, CancellationToken cancellationToken);
    Task SaveAsync(WorkOrder workOrder, CancellationToken cancellationToken);
    Task<WorkOrder?> FindAsync(Guid id, CancellationToken cancellationToken);
}
