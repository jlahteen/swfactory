using System.Text.Json;
using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

public sealed record AgUIRunFinished(
    [property: JsonPropertyName("threadId")] string ThreadId,
    [property: JsonPropertyName("runId")] string RunId,
    [property: JsonPropertyName("outcome")] AgUIRunOutcome Outcome) : AgUIEvent
{
    [JsonPropertyName("result")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Result { get; init; }
}
