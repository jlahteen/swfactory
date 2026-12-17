using System.Text.Json;
using Spectre.Console.Rendering;
using SWFactory.Domain;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.CLI.Rendering;

public sealed class AgUIConsoleState(string resultDirectory, TimeProvider clock, bool supportsUnicode = true)
{
    private readonly long started = clock.GetTimestamp();
    private readonly List<ChatMessage> messages = [];
    private TimeSpan? finishedElapsed;
    private bool reviewStep;
    private TimeSpan lastActivity;

    public string RunId { get; private set; } = "-";
    public string Agent { get; private set; } = "-";
    public string Status { get; private set; } = "Ready";
    public string Step { get; private set; } = "Design workflow";
    public int Turn { get; private set; }
    public int? MaxTurns { get; private set; }
    public bool Terminal { get; private set; }
    public int ExitCode { get; private set; }
    public string? ResultPath { get; private set; }
    public string? Error { get; private set; }
    public IReadOnlyList<ChatMessage> Messages => messages;
    public TimeSpan Elapsed => finishedElapsed ?? clock.GetElapsedTime(started);
    public TimeSpan QuietTime => Elapsed - lastActivity;

    public AgUIConsoleState StartNextRun(string request)
    {
        var next = new AgUIConsoleState(resultDirectory, clock, supportsUnicode);
        next.messages.AddRange(messages.Where(message => message.Complete));
        if (Terminal)
        {
            next.AddCompletedMessage($"outcome:{RunId}", ProductInfo.Name, Summary());
        }

        next.AddCompletedMessage($"request:{Guid.NewGuid():N}", "You", Clean(request));
        return next;
    }

    public void Apply(AgUIEvent update)
    {
        lastActivity = Elapsed;
        switch (update)
        {
            case AgUICustomEvent { Name: "swfactory.phase" } phase:
                ApplyPhase(phase.Value);
                break;
            case AgUIRunStarted run:
                RunId = run.RunId;
                Status = "Designing workflow";
                break;
            case AgUICustomEvent { Name: "swfactory.step" } step:
                ApplyStepMetadata(step.Value);
                break;
            case AgUIStepStarted step:
                Step = step.StepName;
                Status = Turn == 0 ? "Designing workflow" : "Working...";
                if (Turn == 0)
                {
                    Agent = "TeamBuilder";
                }
                break;
            case AgUITextMessageStart message:
                Agent = message.Name;
                messages.Add(new ChatMessage(message.MessageId, message.Name, reviewStep ? RenderReview : null));
                Status = reviewStep ? "Reviewing" : "Working...";
                break;
            case AgUITextMessageContent text:
                FindMessage(text.MessageId).Append(Clean(text.Delta));
                Status = reviewStep ? "Reviewing" : "Streaming response";
                break;
            case AgUITextMessageEnd end:
                FindMessage(end.MessageId).Finish();
                Status = "Finalizing step";
                break;
            case AgUIStepFinished:
                Agent = "-";
                Status = "Preparing next step / saving";
                break;
            case AgUICustomEvent { Name: "swfactory.result" } saved:
                SetResult(saved.Value);
                break;
            case AgUIRunFinished finished:
                ApplyRunFinished(finished);
                break;
            case AgUIRunError error:
                ApplyRunError(error);
                break;
        }
    }

    public IRenderable BuildView(int width, int height, ChatMessageEditor? prompt = null, bool busy = false) =>
        AgUIConsoleView.Build(this, width, height, prompt, busy, supportsUnicode);

    public string Summary() =>
        $"{Status} | Elapsed {Elapsed:c} | Run {RunId}" +
        (ResultPath is null ? "" : $"\nSaved result: {ResultPath}") +
        (Error is null ? "" : $"\n{Error}");

    private void ApplyPhase(JsonElement phase)
    {
        var phaseName = Clean(phase.GetProperty("phase").GetString() ?? "");
        Status = phaseName;
        if (phase.TryGetProperty("agent", out var agentProperty) &&
            agentProperty.ValueKind == JsonValueKind.String)
        {
            Agent = Clean(agentProperty.GetString()!);
        }

        if (phaseName is not ("Selecting agents" or "Orchestrating"))
        {
            AddCompletedMessage($"phase:{messages.Count}", Agent,
                Clean(phase.GetProperty("message").GetString() ?? ""));
        }
    }

    private void ApplyStepMetadata(JsonElement step)
    {
        Turn = step.GetProperty("turn").GetInt32();
        var limit = step.GetProperty("maxTurns");
        MaxTurns = limit.ValueKind == JsonValueKind.Number ? limit.GetInt32() : null;
        reviewStep = step.GetProperty("isReview").GetBoolean();
        Agent = step.GetProperty("agentId").GetString() ?? "-";
    }

    private void ApplyRunFinished(AgUIRunFinished finished)
    {
        if (finished.Result is { } result)
        {
            SetResult(result);
        }

        if (ResultPath is null)
        {
            Status = finished.Outcome.Type == "cancelled" ? "Stopped" : "Finished";
        }

        Stop();
    }

    private void ApplyRunError(AgUIRunError error)
    {
        Error = $"{error.Code}: {Clean(error.Message)}";
        Status = error.Code == "CANCELLED" ? "Cancelled" : "Failed";
        ExitCode = error.Code == "CANCELLED" ? 130 : 1;
        Stop();
    }

    private void AddCompletedMessage(string id, string name, string text)
    {
        var message = new ChatMessage(id, name);
        message.Append(text);
        message.Finish();
        messages.Add(message);
    }

    private void SetResult(JsonElement result)
    {
        var id = result.GetProperty("id").GetGuid();
        ResultPath = Path.GetFullPath(Path.Combine(resultDirectory, $"{id:D}.json"));
        Status = result.GetProperty("status").GetString() ?? throw new InvalidDataException("Missing workflow status.");
    }

    private void Stop()
    {
        finishedElapsed = Elapsed;
        Terminal = true;
        Agent = "-";
    }

    private ChatMessage FindMessage(string id) =>
        messages.LastOrDefault(message => message.Id == id)
        ?? throw new InvalidDataException($"Text arrived for an unknown message '{id}'.");

    internal static string Clean(string text) =>
        new string(text.ReplaceLineEndings("\n")
            .Where(character => !char.IsControl(character) || character is '\n' or '\t').ToArray())
            .Replace("\t", "    ", StringComparison.Ordinal);

    private static string RenderReview(string json)
    {
        var review = JsonSerializer.Deserialize<ReviewFeedback>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (review?.Approved is null || string.IsNullOrWhiteSpace(review.Feedback))
        {
            throw new InvalidDataException("A completed review message requires approval and feedback.");
        }

        return $"{(review.Approved.Value ? "Approved" : "Changes requested")}. {review.Feedback}";
    }

    private sealed record ReviewFeedback(bool? Approved, string? Feedback);
}
