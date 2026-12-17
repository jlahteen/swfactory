using System.Runtime.CompilerServices;
using SWFactory.Application.Workflows;
using SWFactory.Application.Workflows.Streaming;
using SWFactory.Domain.Workflows;
using SWFactory.Domain.WorkOrders;

namespace SWFactory.Application.WorkOrders;

/// <summary>
/// Persists an explicitly supplied work order as its workflow runs start, finish, fail or cancel.
/// </summary>
public sealed class WorkOrderTrackingRunner(
    IWorkflowRunner inner, IWorkOrderRepository orders, TimeProvider clock, WorkOrder workOrder)
    : IWorkflowRunner
{
    public WorkOrder WorkOrder { get; private set; } = workOrder;
    private bool running;

    public async IAsyncEnumerable<WorkflowUpdate> RunStreamingAsync(
        WorkflowRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!string.Equals(request.Workspace, WorkOrder.Workspace, StringComparison.Ordinal))
        {
            throw new ArgumentException("The workflow workspace must match the work order.", nameof(request));
        }

        var current = WorkOrder;
        if (running || current.Status == WorkOrderStatus.InProgress)
        {
            throw new InvalidOperationException(
                $"Work order {current.Id:D} already has a workflow in progress; only one run may be active at a time.");
        }

        running = true;
        try
        {
            await using var updates = inner.RunStreamingAsync(request, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);

            // MoveNextAsync is isolated because C# forbids yielding inside a try/catch.
            while (true)
            {
                WorkflowUpdate update;
                try
                {
                    if (!await updates.MoveNextAsync())
                    {
                        break;
                    }

                    update = updates.Current;
                }
                catch (OperationCanceledException)
                {
                    await SaveAsync(current with { Status = WorkOrderStatus.Cancelled }, CancellationToken.None);
                    throw;
                }
                catch
                {
                    await SaveAsync(current with { Status = WorkOrderStatus.Failed }, CancellationToken.None);
                    throw;
                }

                if (update is WorkflowStarted started)
                {
                    current = await SaveAsync(current with
                    {
                        Status = WorkOrderStatus.InProgress,
                        WorkflowRunIds = [.. current.WorkflowRunIds, started.WorkflowRunId]
                    }, cancellationToken);
                }
                else if (update is WorkflowFinished finished)
                {
                    current = await SaveAsync(current with { Status = ToOrderStatus(finished.Result.Status) },
                        cancellationToken);
                }

                yield return update;
            }
        }
        finally
        {
            running = false;
        }
    }

    private async Task<WorkOrder> SaveAsync(WorkOrder updated, CancellationToken cancellationToken)
    {
        updated = updated with { UpdatedAt = clock.GetUtcNow() };
        await orders.SaveAsync(updated, cancellationToken);
        WorkOrder = updated;
        return updated;
    }

    private static WorkOrderStatus ToOrderStatus(WorkflowStatus status) => status switch
    {
        WorkflowStatus.Completed => WorkOrderStatus.Completed,
        WorkflowStatus.NeedsInput => WorkOrderStatus.PausedForInput,
        WorkflowStatus.InProgress => WorkOrderStatus.InProgress,
        WorkflowStatus.TurnLimitReached => WorkOrderStatus.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unrecognized workflow status.")
    };
}
