using System.Text.Json.Serialization;

namespace SWFactory.Infrastructure.AgUI.Events;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(AgUIRunStarted), "RUN_STARTED")]
[JsonDerivedType(typeof(AgUIRunFinished), "RUN_FINISHED")]
[JsonDerivedType(typeof(AgUIRunError), "RUN_ERROR")]
[JsonDerivedType(typeof(AgUIStepStarted), "STEP_STARTED")]
[JsonDerivedType(typeof(AgUIStepFinished), "STEP_FINISHED")]
[JsonDerivedType(typeof(AgUITextMessageStart), "TEXT_MESSAGE_START")]
[JsonDerivedType(typeof(AgUITextMessageContent), "TEXT_MESSAGE_CONTENT")]
[JsonDerivedType(typeof(AgUITextMessageEnd), "TEXT_MESSAGE_END")]
[JsonDerivedType(typeof(AgUICustomEvent), "CUSTOM")]
public abstract record AgUIEvent
{
    [JsonPropertyName("timestamp")]
    public long Timestamp { get; init; }
}
