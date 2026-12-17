using System.Text.Json.Serialization;

namespace SWFactory.Domain.WorkOrders;

public sealed record WorkOrder(
    Guid Id,
    string Description,
    string Workspace,
    [property: JsonRequired] WorkOrderStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static WorkOrder Create(string description, string workspace, TimeProvider? clock = null)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        return new WorkOrder(Guid.NewGuid(), description, workspace, WorkOrderStatus.NotStarted, now, now);
    }

    [JsonPropertyName("RunIds")]
    public IReadOnlyList<Guid> WorkflowRunIds { get; init; } = [];
}
