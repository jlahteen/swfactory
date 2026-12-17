using SWFactory.Application.Workflows;
using SWFactory.Application.Workflows.Streaming;
using SWFactory.Application.WorkOrders;
using SWFactory.Domain.WorkOrders;
using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Tests;

public class WorkOrderTrackingRunnerTests
{
    [Fact]
    public async Task Tracks_the_explicit_work_order_rather_than_creating_one_from_the_prompt()
    {
        var runId = Guid.NewGuid();
        var inner = new ScriptedRunner();
        inner.Enqueue(Started(runId), Finished(runId, WorkflowStatus.Completed));
        var orders = new Repository();
        var workOrder = NewWorkOrder();
        var tracker = new WorkOrderTrackingRunner(inner, orders, TimeProvider.System, workOrder);

        await Drain(tracker, "A more specific assignment");

        var saved = Assert.Single(orders.Latest.Values);
        Assert.Equal("Build a widget", saved.Description);
        Assert.Equal(workOrder.Id, saved.Id);
        Assert.Equal(workOrder.Workspace, saved.Workspace);
        Assert.Equal(WorkOrderStatus.Completed, saved.Status);
        Assert.Equal([runId], saved.WorkflowRunIds);
    }

    [Fact]
    public async Task Rejects_starting_a_new_run_while_one_is_already_in_progress()
    {
        var firstRun = Guid.NewGuid();
        var inner = new ScriptedRunner();
        inner.Enqueue(Started(firstRun));
        var orders = new Repository();
        var tracker = new WorkOrderTrackingRunner(inner, orders, TimeProvider.System, NewWorkOrder());
        await using var enumerator = tracker.RunStreamingAsync(
            new WorkflowRequest("Build a widget") { Workspace = Environment.CurrentDirectory })
            .GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Drain(tracker, "A second, unrelated request"));

        Assert.Contains("already has a workflow in progress", error.Message);
    }

    [Theory]
    [InlineData(WorkflowStatus.NeedsInput, WorkOrderStatus.PausedForInput)]
    [InlineData(WorkflowStatus.TurnLimitReached, WorkOrderStatus.Failed)]
    [InlineData(WorkflowStatus.InProgress, WorkOrderStatus.InProgress)]
    public async Task Maps_every_workflow_status_onto_an_order_status(
        WorkflowStatus workflowStatus, WorkOrderStatus expected)
    {
        var runId = Guid.NewGuid();
        var inner = new ScriptedRunner();
        inner.Enqueue(Started(runId), Finished(runId, workflowStatus));
        var orders = new Repository();
        var tracker = new WorkOrderTrackingRunner(inner, orders, TimeProvider.System, NewWorkOrder());

        await Drain(tracker, "Request");

        Assert.Equal(expected, Assert.Single(orders.Latest.Values).Status);
    }

    [Fact]
    public async Task Accumulates_run_ids_and_status_across_multiple_runs_of_the_same_order()
    {
        var firstRun = Guid.NewGuid();
        var secondRun = Guid.NewGuid();
        var inner = new ScriptedRunner();
        inner.Enqueue(Started(firstRun), Finished(firstRun, WorkflowStatus.NeedsInput));
        inner.Enqueue(Started(secondRun), Finished(secondRun, WorkflowStatus.Completed));
        var orders = new Repository();
        var tracker = new WorkOrderTrackingRunner(inner, orders, TimeProvider.System, NewWorkOrder());

        await Drain(tracker, "Build a widget");
        await Drain(tracker, "Here is the missing detail");

        var saved = Assert.Single(orders.Latest.Values);
        Assert.Equal("Build a widget", saved.Description);
        Assert.Equal(WorkOrderStatus.Completed, saved.Status);
        Assert.Equal([firstRun, secondRun], saved.WorkflowRunIds);
    }

    [Fact]
    public async Task Marks_the_order_failed_and_rethrows_when_the_inner_runner_throws()
    {
        var inner = new ScriptedRunner();
        inner.EnqueueThrow(new InvalidOperationException("boom"));
        var orders = new Repository();
        var tracker = new WorkOrderTrackingRunner(inner, orders, TimeProvider.System, NewWorkOrder());

        await Assert.ThrowsAsync<InvalidOperationException>(() => Drain(tracker, "Request"));

        Assert.Equal(WorkOrderStatus.Failed, Assert.Single(orders.Latest.Values).Status);
    }

    [Fact]
    public async Task Marks_the_order_cancelled_and_rethrows_on_cancellation()
    {
        var inner = new ScriptedRunner();
        inner.EnqueueThrow(new OperationCanceledException());
        var orders = new Repository();
        var tracker = new WorkOrderTrackingRunner(inner, orders, TimeProvider.System, NewWorkOrder());

        await Assert.ThrowsAsync<OperationCanceledException>(() => Drain(tracker, "Request"));

        Assert.Equal(WorkOrderStatus.Cancelled, Assert.Single(orders.Latest.Values).Status);
    }

    [Fact]
    public async Task A_new_tracker_continues_the_supplied_order_and_retains_previous_runs()
    {
        var firstRun = Guid.NewGuid();
        var secondRun = Guid.NewGuid();
        var inner = new ScriptedRunner();
        inner.Enqueue(Started(firstRun), Finished(firstRun, WorkflowStatus.Completed));
        inner.Enqueue(Started(secondRun), Finished(secondRun, WorkflowStatus.Completed));
        var orders = new Repository();
        var workOrder = NewWorkOrder();
        var tracker = new WorkOrderTrackingRunner(inner, orders, TimeProvider.System, workOrder);

        await Drain(tracker, "Build a widget");
        var resumed = new WorkOrderTrackingRunner(inner, orders, TimeProvider.System, orders.Latest[workOrder.Id]);
        await Drain(resumed, "Finish the widget");

        var saved = Assert.Single(orders.Latest.Values);
        Assert.Equal(workOrder.Id, saved.Id);
        Assert.Equal(workOrder.Workspace, saved.Workspace);
        Assert.Equal("Build a widget", saved.Description);
        Assert.Equal([firstRun, secondRun], saved.WorkflowRunIds);
        Assert.Equal(WorkOrderStatus.Completed, saved.Status);
    }

    [Fact]
    public async Task Rejects_a_request_for_another_workspace()
    {
        var tracker = new WorkOrderTrackingRunner(
            new ScriptedRunner(), new Repository(), TimeProvider.System, NewWorkOrder());
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (var _ in tracker.RunStreamingAsync(new WorkflowRequest("Request") { Workspace = "elsewhere" }))
            {
            }
        });
    }

    private static WorkOrder NewWorkOrder() =>
        new(Guid.NewGuid(), "Build a widget", Environment.CurrentDirectory, WorkOrderStatus.NotStarted,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static async Task Drain(IWorkflowRunner runner, string prompt)
    {
        await foreach (var _ in runner.RunStreamingAsync(
            new WorkflowRequest(prompt) { Workspace = Environment.CurrentDirectory }))
        {
        }
    }

    private static WorkflowStarted Started(Guid runId) => new(runId, DateTimeOffset.UtcNow);

    private static WorkflowFinished Finished(Guid runId, WorkflowStatus status)
    {
        var definition = new WorkflowDefinition("Change", "first", 1,
            [new WorkflowStep("first", "Writer", "Implement")]);
        var result = new WorkflowRunResult(runId, new WorkflowRequest("Request"), definition, status,
            [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        return new WorkflowFinished(runId, DateTimeOffset.UtcNow, result);
    }

    private sealed class ScriptedRunner : IWorkflowRunner
    {
        private readonly Queue<Func<IAsyncEnumerable<WorkflowUpdate>>> scripts = new();

        public void Enqueue(params WorkflowUpdate[] updates) => scripts.Enqueue(() => ToAsync(updates));

        public void EnqueueThrow(Exception exception) => scripts.Enqueue(() => ThrowAsync(exception));

        public IAsyncEnumerable<WorkflowUpdate> RunStreamingAsync(
            WorkflowRequest request, CancellationToken cancellationToken = default) =>
            scripts.Dequeue()();

        private static async IAsyncEnumerable<WorkflowUpdate> ToAsync(WorkflowUpdate[] updates)
        {
            foreach (var update in updates)
            {
                yield return update;
            }

            await Task.CompletedTask;
        }

        private static async IAsyncEnumerable<WorkflowUpdate> ThrowAsync(Exception exception)
        {
            await Task.Yield();
            if (exception is not null)
            {
                throw exception;
            }

            yield break;
        }
    }

    private sealed class Repository : IWorkOrderRepository
    {
        public Dictionary<Guid, WorkOrder> Latest { get; } = [];

        public ValueTask<IAsyncDisposable> AcquireExecutionAsync(Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The tracking runner does not acquire runtime execution leases.");

        public Task SaveAsync(WorkOrder workOrder, CancellationToken cancellationToken)
        {
            Latest[workOrder.Id] = workOrder;
            return Task.CompletedTask;
        }

        public Task<WorkOrder?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Latest.GetValueOrDefault(id));
    }
}
