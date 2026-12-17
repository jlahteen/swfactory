using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

public sealed record AgUITextMessageStart(
    [property: JsonPropertyName("messageId")] string MessageId,
    [property: JsonPropertyName("name")] string Name) : AgUIEvent
{
    [JsonPropertyName("role")]
    public string Role => "assistant";
}
