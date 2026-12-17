using System.Text.Json.Serialization;

namespace SWFactory.Domain.Workflows;

[JsonConverter(typeof(JsonStringEnumConverter<OrchestrationAction>))]
public enum OrchestrationAction
{
    Discuss,
    Assign,
    RevisePlan,
    Clarify,
    Complete
}
