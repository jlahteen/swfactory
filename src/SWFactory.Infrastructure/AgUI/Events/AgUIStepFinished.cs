using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

public sealed record AgUIStepFinished(
    [property: JsonPropertyName("stepName")] string StepName) : AgUIEvent;
