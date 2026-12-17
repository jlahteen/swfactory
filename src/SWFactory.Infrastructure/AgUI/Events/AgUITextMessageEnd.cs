using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

public sealed record AgUITextMessageEnd(
    [property: JsonPropertyName("messageId")] string MessageId) : AgUIEvent;
