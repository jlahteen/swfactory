using SWFactory.Domain.Workflows;
using SWFactory.Domain.WorkOrders;

namespace SWFactory.Application.WorkOrders;

public sealed record WorkOrderDetails(
    WorkOrder WorkOrder,
    IReadOnlyList<WorkflowRunResult> WorkflowRuns,
    IReadOnlyList<Guid> MissingWorkflowRunIds);
