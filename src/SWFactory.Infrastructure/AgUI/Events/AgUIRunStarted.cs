using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

public sealed record AgUIRunStarted(
    [property: JsonPropertyName("threadId")] string ThreadId,
    [property: JsonPropertyName("runId")] string RunId) : AgUIEvent
{
    [JsonPropertyName("protocolVersion")]
    public string ProtocolVersion => "1.0";
}
