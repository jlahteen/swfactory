using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

public sealed record AgUIRunOutcome([property: JsonPropertyName("type")] string Type);
