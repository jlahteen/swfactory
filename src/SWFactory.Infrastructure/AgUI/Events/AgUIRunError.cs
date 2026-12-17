using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

public sealed record AgUIRunError(
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("code")] string Code) : AgUIEvent;
