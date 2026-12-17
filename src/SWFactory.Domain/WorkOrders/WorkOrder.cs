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
    [JsonPropertyName("RunIds")]
    public IReadOnlyList<Guid> WorkflowRunIds { get; init; } = [];
}
