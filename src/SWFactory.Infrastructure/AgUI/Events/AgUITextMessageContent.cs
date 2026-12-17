using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

public sealed record AgUITextMessageContent(
    [property: JsonPropertyName("messageId")] string MessageId,
    [property: JsonPropertyName("delta")] string Delta) : AgUIEvent;
