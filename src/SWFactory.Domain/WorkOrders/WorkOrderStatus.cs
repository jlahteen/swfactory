namespace SWFactory.Domain.WorkOrders;

public enum WorkOrderStatus
{
    NotStarted,

    /// <summary>
    /// Reserved for a future queued/asynchronous execution model. Nothing in this codebase
    /// currently produces this status; a work order goes straight to <see cref="InProgress"/>.
    /// </summary>
    Pending,
    InProgress,
    PausedForInput,
    Cancelled,
    Failed,
    Completed
}
