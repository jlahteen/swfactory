using System.Runtime.CompilerServices;
using SWFactory.Domain.WorkOrders;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;
using SWFactory.Infrastructure.Composition;

namespace SWFactory.Infrastructure.Tests;

public class SWFactoryClientTests
{
    [Fact]
    public async Task Submits_the_explicit_order_and_continues_its_identity_without_recreating_it()
    {
        var workOrder = WorkOrder.Create("Build a widget", Environment.CurrentDirectory);
        WorkOrder? submitted = null;
        var continuations = new List<(Guid, string?)>();
        var resets = 0;
        await using var client = new SWFactoryClient(
            (order, _) => { submitted = order; return Completed(); },
            (id, message, _) => { continuations.Add((id, message)); return Completed(); },
            () => resets++);

        await Drain(client.SubmitWorkOrderAsync(workOrder));
        client.ResetContext();
        await Drain(client.ContinueWorkOrderAsync(workOrder.Id, "Now add tests"));

        Assert.Same(workOrder, submitted);
        Assert.NotNull(submitted);
        Assert.Equal(Environment.CurrentDirectory, submitted.Workspace);
        Assert.Equal((workOrder.Id, "Now add tests"), Assert.Single(continuations));
        Assert.Equal(1, resets);
    }

    [Fact]
    public async Task Existing_order_continuation_does_not_require_a_new_order_or_workspace()
    {
        var workOrderId = Guid.NewGuid();
        var continued = false;
        await using var client = new SWFactoryClient(
            (_, _) => throw new InvalidOperationException("An existing order must not be recreated."),
            (id, message, _) =>
            {
                Assert.Equal(workOrderId, id);
                Assert.Equal("Continue", message);
                continued = true;
                return Completed();
            }, () => { });

        await Drain(client.ContinueWorkOrderAsync(workOrderId, "Continue"));

        Assert.True(continued);
    }

    [Fact]
    public async Task Cancellation_keeps_execution_busy_until_cleanup_and_the_next_run_gets_a_fresh_token()
    {
        var started = Signal();
        var cancelling = Signal();
        var cleanup = Signal();
        CancellationToken firstToken = default;
        await using var client = new SWFactoryClient((_, token) => Run(token), (_, _, token) =>
        {
            Assert.False(token.IsCancellationRequested);
            Assert.NotEqual(firstToken, token);
            return Completed();
        }, () => throw new InvalidOperationException("Busy reset must not reach history."));
        var execution = Drain(client.SubmitWorkOrderAsync(NewOrder()));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(client.IsBusy);
            Assert.Throws<InvalidOperationException>(() => client.SubmitWorkOrderAsync(NewOrder()));
            Assert.Throws<InvalidOperationException>(client.ResetContext);
            Assert.True(client.Cancel());
            await cancelling.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(client.IsBusy);
            Assert.False(execution.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => client.ContinueWorkOrderAsync(Guid.NewGuid()));
        }
        finally
        {
            client.Cancel();
            cleanup.TrySetResult();
        }

        var updates = await execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("CANCELLED", Assert.IsType<AgUIRunError>(updates[^1]).Code);
        await Drain(client.ContinueWorkOrderAsync(Guid.NewGuid(), "Second"));
        Assert.False(client.Cancel());

        async IAsyncEnumerable<AgUIEvent> Run([EnumeratorCancellation] CancellationToken token)
        {
            firstToken = token;
            yield return new AgUIRunStarted("thread", "run");
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                cancelling.SetResult();
                await cleanup.Task;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Client_owns_execution_without_a_reader_and_shutdown_waits_for_cleanup(bool fail)
    {
        var started = Signal();
        var cancelling = Signal();
        var cleanup = Signal();
        var failure = new InvalidOperationException("Cleanup failed.");
        var client = new SWFactoryClient((_, token) => Run(token),
            (_, _, _) => Completed(), () => { });
        var events = client.SubmitWorkOrderAsync(NewOrder());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var shutdown = client.DisposeAsync().AsTask();
        try
        {
            await cancelling.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(shutdown.IsCompleted);
            Assert.Throws<ObjectDisposedException>(() => client.SubmitWorkOrderAsync(NewOrder()));
        }
        finally
        {
            cleanup.TrySetResult();
        }

        if (fail)
        {
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown));
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => Drain(events)));
        }
        else
        {
            await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("CANCELLED", Assert.IsType<AgUIRunError>((await Drain(events))[^1]).Code);
        }

        async IAsyncEnumerable<AgUIEvent> Run([EnumeratorCancellation] CancellationToken token)
        {
            yield return new AgUIRunStarted("thread", "run");
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }

            cancelling.SetResult();
            await cleanup.Task;
            if (fail)
            {
                throw failure;
            }
            yield return new AgUIRunError("Workflow cancelled.", "CANCELLED");
        }
    }

    [Fact]
    public async Task Disposing_a_partial_stream_cancels_and_awaits_its_producer()
    {
        var cleaned = false;
        await using var client = new SWFactoryClient((_, token) => Run(token),
            (_, _, _) => Completed(), () => { });
        var reader = client.SubmitWorkOrderAsync(NewOrder()).GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());

        await reader.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(cleaned);
        Assert.False(client.IsBusy);
        await Drain(client.SubmitWorkOrderAsync(NewOrder(), new CancellationToken(canceled: true)));

        async IAsyncEnumerable<AgUIEvent> Run([EnumeratorCancellation] CancellationToken token)
        {
            try
            {
                yield return new AgUIRunStarted("thread", "run");
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                cleaned = true;
            }
        }
    }

    [Fact]
    public async Task Enumerator_cancellation_still_delivers_the_terminal_event()
    {
        using var cancellation = new CancellationTokenSource();
        await using var client = new SWFactoryClient((_, token) => Run(token),
            (_, _, _) => Completed(), () => { });
        await using var reader = client.SubmitWorkOrderAsync(NewOrder()).GetAsyncEnumerator(cancellation.Token);
        Assert.True(await reader.MoveNextAsync());
        cancellation.Cancel();

        Assert.True(await reader.MoveNextAsync());
        Assert.Equal("CANCELLED", Assert.IsType<AgUIRunError>(reader.Current).Code);
        Assert.False(await reader.MoveNextAsync());

        static async IAsyncEnumerable<AgUIEvent> Run([EnumeratorCancellation] CancellationToken token)
        {
            yield return new AgUIRunStarted("thread", "run");
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }
    }

    [Fact]
    public async Task A_missing_terminal_event_is_not_reported_as_success()
    {
        var client = new SWFactoryClient((_, _) => Empty(), (_, _, _) => Empty(), () => { });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Drain(client.SubmitWorkOrderAsync(NewOrder())));
        Assert.Contains("without a terminal event", error.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.DisposeAsync().AsTask());

        static async IAsyncEnumerable<AgUIEvent> Empty()
        {
            await Task.Yield();
            yield break;
        }
    }

    [Fact]
    public async Task Unrequested_cancellation_is_not_hidden_by_disposal()
    {
        var client = new SWFactoryClient(
            (_, _) => throw new OperationCanceledException("Unexpected cancellation."),
            (_, _, _) => Completed(), () => { });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Drain(client.SubmitWorkOrderAsync(NewOrder())));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.DisposeAsync().AsTask());
    }

    private static WorkOrder NewOrder() => WorkOrder.Create("Request", Environment.CurrentDirectory);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async IAsyncEnumerable<AgUIEvent> Completed()
    {
        yield return new AgUIRunFinished("thread", Guid.NewGuid().ToString(), new AgUIRunOutcome("success"));
        await Task.Yield();
    }

    private static async Task<List<AgUIEvent>> Drain(IAsyncEnumerable<AgUIEvent> events)
    {
        var updates = new List<AgUIEvent>();
        await foreach (var update in events)
        {
            updates.Add(update);
        }
        return updates;
    }
}
