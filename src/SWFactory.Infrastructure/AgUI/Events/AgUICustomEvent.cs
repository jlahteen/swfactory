using System.Text.Json;
using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

public sealed record AgUICustomEvent(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("value")] JsonElement Value) : AgUIEvent;
