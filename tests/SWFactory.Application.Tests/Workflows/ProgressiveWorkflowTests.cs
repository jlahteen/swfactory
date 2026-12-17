using System.Runtime.CompilerServices;
using System.Text.Json;
using SWFactory.Application.Agents;
using SWFactory.Application.Workflows;
using SWFactory.Application.Workflows.Streaming;
using SWFactory.Domain.Agents;
using SWFactory.Domain.Workflows;
using Plan = SWFactory.Domain.Planning.Plan;
using WorkStatus = SWFactory.Domain.Planning.WorkStatus;
using PlanTask = SWFactory.Domain.Planning.Task;

namespace SWFactory.Application.Tests;

public class ProgressiveWorkflowTests
{
    [Fact]
    public async Task Tiny_request_executes_one_direct_assignment_without_discussion_or_plan()
    {
        var fixture = new Fixture(new AgentSelection(["Writer"], "A small edit",
            new WorkItem("Writer", "Change two lines")), Complete());

        var result = await fixture.Engine.RunAsync(Request());

        Assert.Equal(WorkflowStatus.Completed, result.Status);
        Assert.Single(result.Turns);
        Assert.Empty(fixture.Agents.OrchestrationInputs);
        Assert.Single(fixture.Agents.ExecutionInputs);
        Assert.Null(result.Plan);
        Assert.Equal(["Selection", "Assign", "Complete"], result.Orchestration.Select(item => item.Phase));
        Assert.Contains(fixture.Repository.Saves, item => item.Status == WorkflowStatus.InProgress);
        Assert.Same(result, fixture.Repository.Saves[^1]);
        result.Workflow.Validate();
    }

    [Fact]
    public async Task Team_investigates_before_planning_then_executes_dependencies()
    {
        var fixture = new Fixture(new AgentSelection(["Writer", "Architect", "Checker"],
            "Investigation, design and independent checking are all needed"),
            new(OrchestrationAction.Discuss, "Agree what to inspect"),
            Assign("Writer", "Inspect the current repository"),
            new(OrchestrationAction.RevisePlan, "Investigation identified the required work",
                Plan: PlanWith(WorkStatus.ToDo, WorkStatus.ToDo)),
            new(OrchestrationAction.Discuss, "Discuss architecture based on investigation"),
            Assign("Architect", "Design the architecture", "design"),
            new(OrchestrationAction.RevisePlan, "Architecture assignment resolved design", Plan: PlanWith(WorkStatus.Done, WorkStatus.ToDo)),
            Assign("Writer", "Implement the agreed design", "implement"),
            new(OrchestrationAction.RevisePlan, "Implementation assignment finished", Plan: PlanWith(WorkStatus.Done, WorkStatus.Done)),
            Complete());

        var result = await fixture.Engine.RunAsync(Request());

        Assert.Equal(WorkflowStatus.Completed, result.Status);
        Assert.Equal(3, fixture.Agents.ExecutionInputs.Count);
        Assert.Equal(6, fixture.Agents.OrchestrationInputs.Count);
        using var firstDiscussion = JsonDocument.Parse(fixture.Agents.OrchestrationInputs[0]);
        using var laterDiscussion = JsonDocument.Parse(fixture.Agents.OrchestrationInputs[3]);
        Assert.Contains("Agree what to inspect", firstDiscussion.RootElement.GetProperty("Task").GetString());
        Assert.Contains("Discuss architecture based on investigation", laterDiscussion.RootElement.GetProperty("Task").GetString());
        var designInput = fixture.Agents.ExecutionInputs[1];
        Assert.Contains("Inspect the current repository", designInput);
        Assert.Contains("Design the architecture", fixture.Agents.ExecutionInputs[2]);
        Assert.Contains("Writer discussion", fixture.Agents.OrchestrationInputs[1]);
        Assert.Equal(WorkStatus.Done, result.Plan!.Tasks[1].Status);
        Assert.Equal(WorkStatus.ToDo, result.Orchestration.First(item => item.Phase == "RevisePlan").Plan!.Tasks[0].Status);
        Assert.Equal(["Writer", "Architect", "Checker"], result.Orchestration[^1].Team);
        Assert.Equal(9, result.Turns.Count);
        Assert.All(fixture.Repository.Saves.Take(fixture.Repository.Saves.Count - 1),
            item => Assert.Equal(WorkflowStatus.InProgress, item.Status));
        result.Workflow.Validate();
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("duplicate")]
    public async Task Invalid_initial_teams_are_rejected_before_agent_execution(string kind)
    {
        var fixture = new Fixture(new AgentSelection(kind == "unknown" ? ["Missing"] : ["Writer", "writer"], "Reason"));

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Engine.RunAsync(Request()));

        Assert.Empty(fixture.Agents.ExecutionInputs);
        Assert.Empty(fixture.Repository.Saves);
    }

    [Theory]
    [InlineData("unselected")]
    [InlineData("dependency")]
    [InlineData("fake-done")]
    [InlineData("unknown-action")]
    [InlineData("upfront-plan")]
    public async Task Invalid_decisions_never_execute_unapproved_work(string kind)
    {
        OrchestrationDecision[] decisions = kind switch
        {
            "unselected" => [Assign("Architect", "Not on the team")],
            "dependency" =>
            [
                new(OrchestrationAction.Discuss, "Discuss the investigation"),
                new(OrchestrationAction.RevisePlan, "Plan", Plan: PlanWith(WorkStatus.ToDo, WorkStatus.ToDo)),
                Assign("Writer", "Skip dependency", "implement")
            ],
            "fake-done" =>
            [
                new(OrchestrationAction.Discuss, "Discuss"),
                new(OrchestrationAction.RevisePlan, "Pretend it ran", Plan: PlanWith(WorkStatus.Done, WorkStatus.Done))
            ],
            "upfront-plan" => [new(OrchestrationAction.RevisePlan, "Plan without the team", Plan: PlanWith(WorkStatus.ToDo, WorkStatus.ToDo))],
            _ => [new((OrchestrationAction)999, "Invalid action")]
        };
        var fixture = new Fixture(new AgentSelection(["Writer"], "Reason"), decisions);

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Engine.RunAsync(Request()));

        Assert.Empty(fixture.Agents.ExecutionInputs);
        Assert.DoesNotContain(fixture.Repository.Saves, item => item.Status == WorkflowStatus.Completed);
    }

    [Fact]
    public async Task Completed_work_cannot_be_rewritten_by_a_later_plan_revision()
    {
        var changed = PlanWith(WorkStatus.Done, WorkStatus.ToDo);
        changed = changed with { Tasks = [changed.Tasks[0] with { Description = "Rewrite executed scope" }, changed.Tasks[1]] };
        var fixture = new Fixture(new AgentSelection(["Writer"], "Reason"),
            new(OrchestrationAction.Discuss, "Discuss"),
            new(OrchestrationAction.RevisePlan, "Plan", Plan: PlanWith(WorkStatus.ToDo, WorkStatus.ToDo)),
            Assign("Writer", "Design", "design"),
            new(OrchestrationAction.RevisePlan, "Finished design", Plan: PlanWith(WorkStatus.Done, WorkStatus.ToDo)),
            new(OrchestrationAction.RevisePlan, "Rewrite history", Plan: changed));

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Engine.RunAsync(Request()));

        Assert.Single(fixture.Agents.ExecutionInputs);
        Assert.Equal("Design the change", fixture.Repository.Saves[^1].Plan!.Tasks[0].Description);
    }

    [Fact]
    public async Task Rejected_review_cannot_be_followed_by_completion()
    {
        var fixture = new Fixture(new AgentSelection(["Checker"], "Review"),
            new(OrchestrationAction.Discuss, "Discuss"),
            new(OrchestrationAction.Assign, "Review current code", new WorkItem("Checker", "Check", IsReview: true)), Complete());
        fixture.Agents.Response = """{"approved":false,"feedback":"Missing requirement"}""";

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Engine.RunAsync(Request()));

        Assert.Single(fixture.Agents.ExecutionInputs);
        Assert.DoesNotContain(fixture.Repository.Saves, item => item.Status == WorkflowStatus.Completed);
    }

    [Fact]
    public async Task Clarification_is_saved_as_needs_input_and_history_includes_the_question()
    {
        var fixture = new Fixture(new AgentSelection(["Writer"], "Need requirements"),
            new OrchestrationDecision(OrchestrationAction.Clarify, "Ambiguous target", Question: "Which API should change?"));
        var session = new ChatSession(fixture.Engine);
        var updates = new List<WorkflowUpdate>();

        await foreach (var update in session.RunStreamingAsync(Request()))
        {
            updates.Add(update);
        }

        var result = Assert.IsType<WorkflowFinished>(updates[^1]).Result;
        Assert.Equal(WorkflowStatus.NeedsInput, result.Status);
        Assert.Equal("Which API should change?", result.Question);
        Assert.Empty(fixture.Agents.ExecutionInputs);
        fixture.Orchestrator.Decisions.Enqueue(new(OrchestrationAction.Clarify, "Confirm", Question: "Another question?"));
        await foreach (var update in session.RunStreamingAsync(Request())) { }
        var history = Assert.Single(fixture.Orchestrator.LastRequest!.History);
        Assert.Equal(WorkflowStatus.NeedsInput, history.Status);
        Assert.Contains(history.PlanningNotes, note => note.Contains("Which API should change?", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("decisions")]
    [InlineData("discussion")]
    [InlineData("execution")]
    [InlineData("overall")]
    public async Task Independent_budgets_stop_work_without_reporting_completion(string budget)
    {
        var discuss = new OrchestrationDecision(OrchestrationAction.Discuss, "Discuss");
        var fixture = new Fixture(new AgentSelection(["Writer", "Architect"], "Team"),
            (budget == "execution" ? new[] { discuss }.Concat(Enumerable.Repeat(Assign("Writer", "Work"), 10))
                : Enumerable.Repeat(discuss, 10)).ToArray());
        fixture.Engine = fixture.NewEngine(new OrchestrationOptions(fixture.Orchestrator, fixture.Agents,
            MaximumDecisions: budget == "decisions" ? 1 : 10,
            MaximumDiscussionTurns: budget == "discussion" ? 1 : 12,
            MaximumTotalTurns: budget == "overall" ? 1 : 20), maximumTurns: 1);

        var result = await fixture.Engine.RunAsync(Request());

        Assert.Equal(WorkflowStatus.TurnLimitReached, result.Status);
        Assert.Equal(budget == "decisions" ? 2 : budget == "execution" ? 3 : 1, result.Turns.Count);
    }

    [Fact]
    public async Task Checkpoint_failure_prevents_execution_and_finished_events()
    {
        var fixture = new Fixture(new AgentSelection(["Writer"], "Small edit", new WorkItem("Writer", "Edit")), Complete());
        fixture.Repository.FailOnSave = 2;
        var updates = new List<WorkflowUpdate>();

        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var update in fixture.Engine.RunStreamingAsync(Request()))
            {
                updates.Add(update);
            }
        });

        Assert.Empty(fixture.Agents.ExecutionInputs);
        Assert.DoesNotContain(updates, update => update is WorkflowFinished);
        Assert.Equal(WorkflowStatus.InProgress, Assert.Single(fixture.Repository.Saves).Status);
    }

    [Fact]
    public async Task Cancellation_during_streaming_keeps_only_the_last_checkpoint_without_a_completed_turn()
    {
        var fixture = new Fixture(new AgentSelection(["Writer"], "Small edit", new WorkItem("Writer", "Edit")), Complete());
        fixture.Agents.Pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        await using var updates = fixture.Engine.RunStreamingAsync(Request(), cancellation.Token).GetAsyncEnumerator();
        while (await updates.MoveNextAsync() && updates.Current is not WorkflowTextDelta) { }
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await updates.MoveNextAsync());

        Assert.Equal(WorkflowStatus.InProgress, fixture.Repository.Saves[^1].Status);
        Assert.Empty(fixture.Repository.Saves[^1].Turns);
    }

    [Fact]
    public async Task Run_requires_a_workspace()
    {
        var fixture = new Fixture(new AgentSelection(["Writer"], "Small edit", new WorkItem("Writer", "Edit")), Complete());

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Engine.RunAsync(new WorkflowRequest("Task")));

        Assert.Empty(fixture.Agents.ExecutionInputs);
    }

    [Fact]
    public async Task Streaming_delivers_text_before_the_run_finishes_and_saves_only_after_completion()
    {
        var fixture = new Fixture(new AgentSelection(["Writer"], "Small edit", new WorkItem("Writer", "Edit")), Complete());
        fixture.Agents.Pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var updates = fixture.Engine.RunStreamingAsync(Request()).GetAsyncEnumerator();
        while (await updates.MoveNextAsync() && updates.Current is not WorkflowTextDelta) { }

        Assert.IsType<WorkflowTextDelta>(updates.Current);
        Assert.DoesNotContain(fixture.Repository.Saves, save => save.Status == WorkflowStatus.Completed);

        var next = updates.MoveNextAsync().AsTask();
        Assert.False(next.IsCompleted);
        fixture.Agents.Pause.SetResult();
        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));

        while (updates.Current is not WorkflowFinished)
        {
            Assert.True(await updates.MoveNextAsync());
        }

        var result = Assert.IsType<WorkflowFinished>(updates.Current).Result;
        Assert.Equal(WorkflowStatus.Completed, result.Status);
        Assert.Same(result, fixture.Repository.Saves[^1]);
    }

    [Fact]
    public async Task Invalid_review_JSON_is_streamed_but_not_reported_as_a_finished_step()
    {
        var fixture = new Fixture(new AgentSelection(["Checker"], "Review"),
            new(OrchestrationAction.Discuss, "Discuss"),
            new(OrchestrationAction.Assign, "Review current code", new WorkItem("Checker", "Check", IsReview: true)));
        fixture.Agents.Response = """{"approved":""";
        var received = new List<WorkflowUpdate>();

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var update in fixture.Engine.RunStreamingAsync(Request()))
            {
                received.Add(update);
            }
        });

        Assert.Contains(received, update => update is WorkflowTextDelta);
        Assert.DoesNotContain(received, update => update is WorkflowFinished);
        Assert.True(received.Count(update => update is WorkflowStepStarted) >
            received.Count(update => update is WorkflowStepFinished),
            "The review step must never be reported as finished.");
    }

    [Fact]
    public async Task ChatSession_rejects_concurrent_requests_and_history_reset_while_a_run_is_active()
    {
        var fixture = new Fixture(new AgentSelection(["Writer"], "Small edit", new WorkItem("Writer", "Edit")), Complete());
        var session = new ChatSession(fixture.Engine);
        await using var updates = session.RunStreamingAsync(Request()).GetAsyncEnumerator();
        Assert.True(await updates.MoveNextAsync());

        Assert.Throws<InvalidOperationException>(session.ClearHistory);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var update in session.RunStreamingAsync(Request())) { }
        });

        await updates.DisposeAsync();
        session.ClearHistory();
        await foreach (var update in session.RunStreamingAsync(Request()))
        {
            if (update is WorkflowFinished finished)
            {
                Assert.Empty(finished.Result.Request.History);
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Session_records_unsuccessful_requests_without_claiming_completion_or_retaining_unvalidated_text(
        bool saveFails)
    {
        var fixture = new Fixture(new AgentSelection(["Writer"], "Small edit", new WorkItem("Writer", "Edit")),
            Complete(), Complete());
        fixture.Agents.Response = saveFails ? "Valid response" : " ";
        if (saveFails)
        {
            fixture.Repository.FailOnSave = 6;
        }

        var session = new ChatSession(fixture.Engine);

        await Assert.ThrowsAsync(saveFails ? typeof(IOException) : typeof(InvalidDataException), async () =>
        {
            await foreach (var update in session.RunStreamingAsync(Request())) { }
        });

        fixture.Repository.FailOnSave = 0;
        fixture.Agents.Response = "Next response";
        await foreach (var update in session.RunStreamingAsync(Request()))
        {
            if (update is WorkflowFinished finished)
            {
                var previous = Assert.Single(finished.Result.Request.History);
                Assert.Null(previous.Status);
                Assert.Equal("NOT_COMPLETED", previous.ErrorCode);
                Assert.Equal(saveFails ? 1 : 0, previous.Turns.Count);
                Assert.DoesNotContain("Cannot save checkpoint", JsonSerializer.Serialize(previous));
            }
        }
    }

    [Fact]
    public async Task Session_passes_full_flat_history_to_agents_until_explicitly_cleared()
    {
        var fixture = new Fixture(new AgentSelection(["Writer"], "Small edit", new WorkItem("Writer", "Edit")),
            Complete(), Complete(), Complete(), Complete());
        var session = new ChatSession(fixture.Engine);
        var results = new List<WorkflowRunResult>();

        foreach (var response in new[] { "Created the client.", "Added tests.", "Added cancellation." })
        {
            fixture.Agents.Response = response;
            await foreach (var update in session.RunStreamingAsync(Request()))
            {
                if (update is WorkflowFinished finished)
                {
                    results.Add(finished.Result);
                }
            }
        }

        Assert.Empty(results[0].Request.History);
        Assert.Single(results[1].Request.History);
        Assert.Equal(2, results[2].Request.History.Count);
        Assert.Equal(results[0].Id, results[2].Request.History[0].RunId);
        Assert.Equal(WorkflowStatus.Completed, results[2].Request.History[0].Status);
        Assert.Equal("Created the client.", results[2].Request.History[0].Turns[0].Content);
        Assert.Equal("Added tests.", results[2].Request.History[1].Turns[0].Content);

        session.ClearHistory();
        fixture.Agents.Response = "Fresh request.";
        await foreach (var update in session.RunStreamingAsync(Request()))
        {
            if (update is WorkflowFinished finished)
            {
                Assert.Empty(finished.Result.Request.History);
            }
        }

        Assert.Single(results[1].Request.History);
    }

    private static WorkflowRequest Request() => new("Modify the requested feature") { Workspace = Environment.CurrentDirectory };
    private static OrchestrationDecision Complete() => new(OrchestrationAction.Complete, "Work resolved");
    private static OrchestrationDecision Assign(string agent, string task, string? planTask = null) =>
        new(OrchestrationAction.Assign, "Next useful work", new WorkItem(agent, task, planTask));

    private static Plan PlanWith(WorkStatus design, WorkStatus implementation) => Plan.Create("Deliver the change",
    [
        new PlanTask("design", "Architecture", design, "Design the change", [], []),
        new PlanTask("implement", "Implementation", implementation, "Implement the design", ["design"], [])
    ], ["Inspect the resulting changes"], []);

    private sealed class Fixture
    {
        public readonly Orchestrator Orchestrator;
        public readonly Agents Agents = new();
        public readonly Repository Repository = new();
        public WorkflowEngine Engine;

        public Fixture(AgentSelection selection, params OrchestrationDecision[] decisions)
        {
            Orchestrator = new Orchestrator(selection, decisions);
            Engine = NewEngine(new OrchestrationOptions(Orchestrator, Agents));
        }

        public WorkflowEngine NewEngine(OrchestrationOptions orchestration, int maximumTurns = 6) =>
            new(Agents, Repository, TimeProvider.System, orchestration, maximumTurns);
    }

    private sealed class Orchestrator(AgentSelection selection, OrchestrationDecision[] decisions) : IWorkflowOrchestrator
    {
        public Queue<OrchestrationDecision> Decisions { get; } = new(decisions);
        public WorkflowRequest? LastRequest;
        public Task<AgentSelection> SelectAsync(WorkflowRequest request, IReadOnlyList<AgentDescriptor> catalog,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(selection);
        }
        public Task<OrchestrationDecision> DecideAsync(WorkflowOrchestrationContext context, CancellationToken cancellationToken) =>
            Task.FromResult(Decisions.Dequeue());
    }

    private sealed class Agents : IAgentFactory
    {
        public readonly List<string> OrchestrationInputs = [];
        public readonly List<string> ExecutionInputs = [];
        public string? Response;
        public TaskCompletionSource? Pause;
        public IReadOnlyList<AgentDescriptor> Discover() =>
            [new("Writer", "Edits code"), new("Architect", "Investigates and designs"), new("Checker", "Checks code")];
        public IAgent Create(string agentId) => new Agent(ExecutionInputs, Response ?? $"{agentId} execution", Pause);
        public IAgent CreateOrchestration(string agentId) => new Agent(OrchestrationInputs, $"{agentId} discussion");
        public IAgent CreateOrchestration(string agentId, Type responseType) =>
            throw new InvalidOperationException("Scripted orchestrator does not invoke structured model calls.");
    }

    private sealed class Agent(List<string> inputs, string response, TaskCompletionSource? pause = null) : IAgent
    {
        public Task<string> RespondAsync(string input, CancellationToken cancellationToken)
        {
            inputs.Add(input);
            return Task.FromResult(response);
        }
        public async IAsyncEnumerable<string> RespondStreamingAsync(string input,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return await RespondAsync(input, cancellationToken);
            if (pause is not null)
            {
                await pause.Task.WaitAsync(cancellationToken);
            }
        }
    }

    private sealed class Repository : IWorkflowRepository
    {
        public readonly List<WorkflowRunResult> Saves = [];
        public int FailOnSave;
        private int saves;
        public Task SaveAsync(WorkflowRunResult result, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++saves == FailOnSave)
            {
                throw new IOException("Cannot save checkpoint");
            }
            Saves.Add(result);
            return Task.CompletedTask;
        }
        public Task<WorkflowRunResult?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Saves.LastOrDefault(item => item.Id == id));
    }
}
