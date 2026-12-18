using System.Text.Json;
using SWFactory.CLI.Rendering;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.CLI.Tests;

public class ConsoleStateTests
{
    [Fact]
    public void Pre_call_phase_narration_updates_status_and_agent_but_is_not_added_to_the_conversation()
    {
        var state = new ConsoleState(Environment.CurrentDirectory, TimeProvider.System);
        state.Apply(new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
        {
            phase = "Orchestrating",
            message = "Evaluating current evidence and deciding the next work.",
            agent = "Orchestrator"
        })));

        Assert.Equal("Orchestrating", state.Status);
        Assert.Equal("Orchestrator", state.Agent);
        Assert.Empty(state.Messages);

        state.Apply(new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
        {
            phase = "Team selected",
            message = "Writer: direct assignment",
            agent = "TeamBuilder"
        })));

        Assert.Equal("Team selected", state.Status);
        Assert.Equal("TeamBuilder", state.Agent);
        var note = Assert.Single(state.Messages);
        Assert.Equal("TeamBuilder", note.Name);
        Assert.Equal("Writer: direct assignment", note.DisplayText);
    }

    [Fact]
    public void Phase_narration_with_a_missing_agent_value_leaves_agent_unchanged()
    {
        var state = new ConsoleState(Environment.CurrentDirectory, TimeProvider.System);
        state.Apply(new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
        {
            phase = "Orchestrating",
            message = "Evaluating current evidence and deciding the next work.",
            agent = (string?)null
        })));

        Assert.Equal("Orchestrating", state.Status);
        Assert.Equal("-", state.Agent);
        Assert.Empty(state.Messages);
    }

    [Fact]
    public void Follow_up_keeps_prior_requests_and_completed_agent_messages_in_the_conversation()
    {
        var state = new ConsoleState(Environment.CurrentDirectory, TimeProvider.System)
            .StartNextRun("Create the client");
        state.Apply(new AgUIRunStarted("thread", Guid.NewGuid().ToString()));
        state.Apply(Step(false));
        state.Apply(new AgUITextMessageStart("message", "Implementer"));
        state.Apply(new AgUITextMessageContent("message", "Created the client."));
        state.Apply(new AgUITextMessageEnd("message"));
        state.Apply(new AgUIRunFinished("thread", state.WorkflowRunId, new AgUIRunOutcome("success")));

        var followUp = state.StartNextRun("Now test that");

        Assert.Contains(followUp.Messages, message => message.DisplayText == "Create the client");
        Assert.Contains(followUp.Messages, message => message.DisplayText == "Created the client.");
        Assert.Contains(followUp.Messages, message => message.DisplayText == "Now test that");
    }

    [Theory]
    [InlineData(true, "Approved")]
    [InlineData(false, "Changes requested")]
    public void Buffers_review_JSON_and_displays_only_the_decision_and_feedback(bool approved, string decision)
    {
        var state = new ConsoleState(Environment.CurrentDirectory, TimeProvider.System);
        state.Apply(Step(true));
        state.Apply(new AgUITextMessageStart("review", "QualityGate"));
        state.Apply(new AgUITextMessageContent("review", $"{{\"approved\":{approved.ToString().ToLowerInvariant()},"));
        Assert.Equal("Working...", state.Messages[0].DisplayText);
        state.Apply(new AgUITextMessageContent("review", "\"feedback\":\"Check cancellation.\"}"));
        state.Apply(new AgUITextMessageEnd("review"));

        Assert.Equal($"{decision}. Check cancellation.", state.Messages[0].DisplayText);
        Assert.DoesNotContain("\"approved\"", state.Messages[0].DisplayText);
    }

    [Fact]
    public void Saved_result_paths_are_retained_in_state_but_omitted_from_summaries_and_history()
    {
        var state = new ConsoleState(Environment.CurrentDirectory, TimeProvider.System);
        var workflowRunId = Guid.NewGuid();
        state.Apply(new AgUIRunFinished("thread", workflowRunId.ToString(), new AgUIRunOutcome("success"))
        {
            Result = JsonSerializer.SerializeToElement(new { id = workflowRunId, status = "Completed" })
        });

        Assert.NotNull(state.ResultPath);
        Assert.DoesNotContain("Saved result:", state.Summary());
        var followUp = state.StartNextRun("Now add tests");
        Assert.All(followUp.Messages, message =>
        {
            Assert.DoesNotContain("Saved result:", message.DisplayText);
            Assert.DoesNotContain(".json", message.DisplayText);
        });
    }

    [Fact]
    public void Turn_limit_is_distinct_from_completion_and_elapsed_stops_at_the_end()
    {
        var clock = new Clock();
        var state = new ConsoleState(Environment.CurrentDirectory, clock);
        var workflowRunId = Guid.NewGuid();
        clock.Advance(TimeSpan.FromSeconds(12));
        state.Apply(new AgUICustomEvent("swfactory.result",
            JsonSerializer.SerializeToElement(new { id = workflowRunId, status = "TurnLimitReached" })));
        state.Apply(new AgUIRunFinished("thread", workflowRunId.ToString(), new AgUIRunOutcome("cancelled")));
        clock.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal("TurnLimitReached", state.Status);
        Assert.Equal(TimeSpan.FromSeconds(12), state.Elapsed);
        Assert.Contains($"{workflowRunId:D}.json", state.ResultPath);
    }

    private static AgUICustomEvent Step(bool isReview) => new("swfactory.step",
        JsonSerializer.SerializeToElement(new { turn = 1, maxTurns = 6, isReview, agentId = "Implementer" }));

    private sealed class Clock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }
}
