using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SWFactory.Application.Workflows;
using SWFactory.Application.Workflows.Streaming;
using SWFactory.Domain.Workflows;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;
using SWFactory.Infrastructure.Diagnostics;

namespace SWFactory.Infrastructure.Tests;

public class AgUIWorkflowAdapterTests
{
    [Fact]
    public async Task Streams_planning_phases_and_reports_clarification_without_success()
    {
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var definition = new WorkflowDefinition("Progressive", "coordinate", 1,
            [new WorkflowStep("coordinate", "Writer", "Coordinate")]);
        var result = new WorkflowRunResult(id, Request(), definition, WorkflowStatus.NeedsInput, [], at, at)
        {
            Question = "Which project?"
        };
        var events = await Collect(CreateAdapter(new Runner(new WorkflowStarted(id, at),
            new WorkflowPhaseChanged(id, at, "Clarify", "Which project?"), new WorkflowFinished(id, at, result))));

        var phase = Assert.Single(events.OfType<AgUICustomEvent>(), item => item.Name == "swfactory.phase");
        Assert.Equal("Which project?", phase.Value.GetProperty("message").GetString());
        Assert.Equal("Orchestrator", phase.Value.GetProperty("agent").GetString());
        var saved = Assert.Single(events.OfType<AgUICustomEvent>(), item => item.Name == "swfactory.result");
        Assert.Equal("NeedsInput", saved.Value.GetProperty("status").GetString());
        Assert.Equal("Which project?", saved.Value.GetProperty("question").GetString());
        Assert.Equal("cancelled", Assert.IsType<AgUIRunFinished>(events[^1]).Outcome.Type);
    }

    [Fact]
    public async Task Maps_live_text_to_ordered_serializable_AG_UI_events()
    {
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var step = new WorkflowStep("draft", "Writer", "Draft");
        var definition = new WorkflowDefinition("Draft", "draft", 1, [step]);
        var turn = new WorkflowTurn(1, step.Id, step.AgentId, "Hello", at);
        var result = new WorkflowRunResult(id, Request(), definition, WorkflowStatus.Completed, [turn], at, at);
        var runner = new Runner(
            new WorkflowStarted(id, at),
            new WorkflowDesigned(id, at, definition),
            new WorkflowStepStarted(id, at, 1, step),
            new WorkflowTextDelta(id, at, 1, "Hel"),
            new WorkflowTextDelta(id, at, 1, "lo"),
            new WorkflowStepFinished(id, at, turn),
            new WorkflowFinished(id, at, result))
        {
            PauseAfterText = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var events = new List<AgUIEvent>();
        await using var updates = CreateAdapter(runner)
            .RunStreamingAsync(Request()).GetAsyncEnumerator();
        while (await updates.MoveNextAsync())
        {
            events.Add(updates.Current);
            if (updates.Current is AgUITextMessageContent)
            {
                break;
            }
        }

        Assert.Equal("Hel", Assert.IsType<AgUITextMessageContent>(events[^1]).Delta);
        var next = updates.MoveNextAsync().AsTask();
        Assert.False(next.IsCompleted);
        runner.PauseAfterText.SetResult();
        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        events.Add(updates.Current);
        while (await updates.MoveNextAsync())
        {
            events.Add(updates.Current);
        }

        var json = events.Select(update => JsonSerializer.SerializeToElement(update,
            new JsonSerializerOptions { WriteIndented = false })).ToArray();
        Assert.Equal(new[]
        {
            "RUN_STARTED", "STEP_STARTED", "STEP_FINISHED", "CUSTOM", "STEP_STARTED", "TEXT_MESSAGE_START",
            "TEXT_MESSAGE_CONTENT", "TEXT_MESSAGE_CONTENT", "TEXT_MESSAGE_END", "STEP_FINISHED", "RUN_FINISHED"
        }, json.Select(item => item.GetProperty("type").GetString()));
        Assert.Equal("Hello", string.Concat(events.OfType<AgUITextMessageContent>().Select(item => item.Delta)));
        var messageId = Assert.Single(events.OfType<AgUITextMessageStart>()).MessageId;
        Assert.All(events.OfType<AgUITextMessageContent>(), item => Assert.Equal(messageId, item.MessageId));
        Assert.Equal(messageId, Assert.Single(events.OfType<AgUITextMessageEnd>()).MessageId);
        Assert.Equal(events.OfType<AgUIStepStarted>().Select(item => item.StepName),
            events.OfType<AgUIStepFinished>().Select(item => item.StepName));
        Assert.Equal(id.ToString("D"), json[0].GetProperty("runId").GetString());
        Assert.Equal("1.0", json[0].GetProperty("protocolVersion").GetString());
        var stepInfo = Assert.Single(events.OfType<AgUICustomEvent>(), item => item.Name == "swfactory.step");
        Assert.Equal(1, stepInfo.Value.GetProperty("turn").GetInt32());
        Assert.Equal(1, stepInfo.Value.GetProperty("maxTurns").GetInt32());
        Assert.False(stepInfo.Value.GetProperty("isReview").GetBoolean());
        Assert.Equal("Writer", stepInfo.Value.GetProperty("agentId").GetString());
        var finished = Assert.IsType<AgUIRunFinished>(events[^1]);
        Assert.Equal("success", finished.Outcome.Type);
        Assert.Equal("Completed", finished.Result!.Value.GetProperty("status").GetString());
        Assert.True(runner.Disposed);
    }

    [Fact]
    public async Task Failure_ends_with_RUN_ERROR_without_leaking_provider_details_or_reporting_success()
    {
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        const string apiKey = "test-secret-value";
        var failure = new IOException($"private provider details {apiKey}",
            new InvalidOperationException("underlying SDK error"));
        var runner = new Runner(new WorkflowStarted(id, at),
            new WorkflowStepStarted(id, at, 1, new WorkflowStep("implement", "Developer", "Write code")))
        {
            Failure = failure
        };
        using var diagnostics = new StringWriter();
        var events = await Collect(new AgUIWorkflowAdapter(runner, TimeProvider.System,
            new WorkflowDiagnosticLogger(diagnostics, apiKey)));

        var error = Assert.IsType<AgUIRunError>(events[^1]);
        Assert.Equal("WORKFLOW_ERROR", error.Code);
        Assert.DoesNotContain("private provider details", AgUIJson.Serialize(error));
        Assert.DoesNotContain(events, update => update is AgUIRunFinished);
        Assert.True(runner.Disposed);
        var log = diagnostics.ToString();
        Assert.Contains(id.ToString(), log);
        Assert.Contains("implement", log);
        Assert.Contains("Developer", log);
        Assert.Contains("private provider details", log);
        Assert.Contains("System.IO.IOException", log);
        Assert.Contains("underlying SDK error", log);
        Assert.Contains(nameof(Runner.RunStreamingAsync), log);
        Assert.Contains("[REDACTED]", log);
        Assert.DoesNotContain(apiKey, log);
    }

    [Fact]
    public async Task Turn_limit_reports_saved_result_then_a_cancelled_protocol_outcome()
    {
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var result = new WorkflowRunResult(id, Request(),
            new WorkflowDefinition("Draft", "draft", 1, [new WorkflowStep("draft", "Writer", "Draft")]),
            WorkflowStatus.TurnLimitReached, [], at, at);
        var runner = new Runner(new WorkflowStarted(id, at),
            new WorkflowDesigned(id, at, result.Workflow), new WorkflowFinished(id, at, result));
        var events = await Collect(CreateAdapter(runner));

        var saved = Assert.Single(events.OfType<AgUICustomEvent>());
        Assert.Equal("swfactory.result", saved.Name);
        Assert.Equal("TurnLimitReached", saved.Value.GetProperty("status").GetString());
        var finished = Assert.IsType<AgUIRunFinished>(events[^1]);
        Assert.Equal("cancelled", finished.Outcome.Type);
        Assert.Null(finished.Result);
        using var json = JsonDocument.Parse(AgUIJson.Serialize(finished));
        Assert.False(json.RootElement.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task Cancellation_terminates_with_an_error_and_disposes_upstream()
    {
        using var cancellation = new CancellationTokenSource();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var step = new WorkflowStep("draft", "Writer", "Draft");
        var runner = new Runner(new WorkflowStarted(id, at),
            new WorkflowDesigned(id, at, new WorkflowDefinition("Draft", "draft", 1, [step])),
            new WorkflowStepStarted(id, at, 1, step), new WorkflowTextDelta(id, at, 1, "Hi"))
        {
            PauseAfterText = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        using var diagnostics = new StringWriter();
        await using var events = new AgUIWorkflowAdapter(runner, TimeProvider.System,
            new WorkflowDiagnosticLogger(diagnostics, ""))
            .RunStreamingAsync(Request(), cancellation.Token).GetAsyncEnumerator();
        while (await events.MoveNextAsync() && events.Current is not AgUITextMessageContent) { }
        var next = events.MoveNextAsync().AsTask();
        cancellation.Cancel();

        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("CANCELLED", Assert.IsType<AgUIRunError>(events.Current).Code);
        Assert.False(await events.MoveNextAsync());
        Assert.True(runner.Disposed);
        Assert.Equal("", diagnostics.ToString());
    }

    [Fact]
    public async Task Disposing_a_partially_consumed_stream_disposes_upstream()
    {
        var runner = new Runner(new WorkflowStarted(Guid.NewGuid(), DateTimeOffset.UtcNow));
        var events = CreateAdapter(runner)
            .RunStreamingAsync(Request()).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());

        await events.DisposeAsync();

        Assert.True(runner.Disposed);
    }

    [Fact]
    public async Task Unexpected_end_is_an_error_not_an_implicitly_successful_run()
    {
        var runner = new Runner(new WorkflowStarted(Guid.NewGuid(), DateTimeOffset.UtcNow));
        var events = await Collect(CreateAdapter(runner));

        Assert.Equal("INCOMPLETE_STREAM", Assert.IsType<AgUIRunError>(events[^1]).Code);
        Assert.DoesNotContain(events, update => update is AgUIRunFinished);
    }

    [Fact]
    public async Task Revisited_steps_have_distinct_message_ids_and_matching_step_boundaries()
    {
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var step = new WorkflowStep("revise", "Writer", "Revise");
        var definition = new WorkflowDefinition("Revise", "revise", 2, [step]);
        var first = new WorkflowTurn(1, step.Id, step.AgentId, "First", at);
        var second = new WorkflowTurn(2, step.Id, step.AgentId, "Second", at);
        var result = new WorkflowRunResult(id, Request(), definition, WorkflowStatus.Completed,
            [first, second], at, at);
        var runner = new Runner(new WorkflowStarted(id, at), new WorkflowDesigned(id, at, definition),
            new WorkflowStepStarted(id, at, 1, step), new WorkflowTextDelta(id, at, 1, first.Content),
            new WorkflowStepFinished(id, at, first),
            new WorkflowStepStarted(id, at, 2, step), new WorkflowTextDelta(id, at, 2, second.Content),
            new WorkflowStepFinished(id, at, second), new WorkflowFinished(id, at, result));
        var events = await Collect(CreateAdapter(runner));

        Assert.Equal(2, events.OfType<AgUITextMessageStart>().Select(item => item.MessageId).Distinct().Count());
        Assert.Equal(events.OfType<AgUIStepStarted>().Select(item => item.StepName),
            events.OfType<AgUIStepFinished>().Select(item => item.StepName));
    }

    [Theory]
    [InlineData("Selecting agents", "TeamBuilder")]
    [InlineData("Orchestrating", "Orchestrator")]
    [InlineData("Team selected", "TeamBuilder")]
    [InlineData("Discuss", "Orchestrator")]
    [InlineData("Assign", "Orchestrator")]
    [InlineData("RevisePlan", "Orchestrator")]
    [InlineData("Complete", "Orchestrator")]
    public async Task Phase_narration_attributes_every_phase_to_its_structural_role(
        string phase, string expectedAgent)
    {
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var runner = new Runner(new WorkflowStarted(id, at), new WorkflowPhaseChanged(id, at, phase, "Message"));
        var events = new List<AgUIEvent>();
        await using var enumerator = CreateAdapter(runner).RunStreamingAsync(Request()).GetAsyncEnumerator();
        while (await enumerator.MoveNextAsync() && events.Count(item => item is AgUICustomEvent { Name: "swfactory.phase" }) == 0)
        {
            events.Add(enumerator.Current);
        }

        var custom = Assert.IsType<AgUICustomEvent>(Assert.Single(events, item => item is AgUICustomEvent { Name: "swfactory.phase" }));
        Assert.Equal("swfactory.phase", custom.Name);
        Assert.Equal(expectedAgent, custom.Value.GetProperty("agent").GetString());
    }

    private static AgUIWorkflowAdapter CreateAdapter(IWorkflowRunner runner) =>
        new(runner, TimeProvider.System, NullLogger<AgUIWorkflowAdapter>.Instance);

    private static WorkflowRequest Request() => new("Task") { Workspace = Environment.CurrentDirectory };

    private static async Task<List<AgUIEvent>> Collect(IAgUIRunner runner)
    {
        var events = new List<AgUIEvent>();
        await foreach (var update in runner.RunStreamingAsync(Request()))
        {
            events.Add(update);
        }

        return events;
    }

    private sealed class Runner(params WorkflowUpdate[] updates) : IWorkflowRunner
    {
        public Exception? Failure { get; init; }
        public TaskCompletionSource? PauseAfterText { get; init; }
        public bool Disposed { get; private set; }

        public async IAsyncEnumerable<WorkflowUpdate> RunStreamingAsync(WorkflowRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            try
            {
                foreach (var update in updates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return update;
                    if (update is WorkflowTextDelta && PauseAfterText is not null)
                    {
                        await PauseAfterText.Task.WaitAsync(cancellationToken);
                    }
                }

                if (Failure is not null)
                {
                    throw Failure;
                }
            }
            finally
            {
                Disposed = true;
            }
        }
    }
}
