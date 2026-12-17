using System.Runtime.CompilerServices;
using System.Threading.Channels;
using SWFactory.Domain.WorkOrders;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.Infrastructure.Composition;

public sealed class SWFactoryClient(
    Func<WorkOrder, CancellationToken, IAsyncEnumerable<AgUIEvent>> submit,
    Func<Guid, string?, CancellationToken, IAsyncEnumerable<AgUIEvent>> continueWorkOrder,
    Action clearHistory) : IAsyncDisposable
{
    private readonly Lock gate = new();
    private CancellationTokenSource? active;
    private Task completion = Task.CompletedTask;
    private bool disposed;

    public SWFactoryClient(SWFactoryRuntime runtime)
        : this(runtime.StartAsync, runtime.ContinueAsync, runtime.ClearHistory) { }

    public bool IsBusy { get { lock (gate) { return active is not null; } } }

    public IAsyncEnumerable<AgUIEvent> SubmitWorkOrderAsync(
        WorkOrder workOrder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workOrder);
        return Start(token => submit(workOrder, token), cancellationToken);
    }

    public IAsyncEnumerable<AgUIEvent> ContinueWorkOrderAsync(
        Guid workOrderId, string? instructions = null, CancellationToken cancellationToken = default) =>
        Start(token => continueWorkOrder(workOrderId, instructions, token), cancellationToken);

    public bool Cancel()
    {
        lock (gate)
        {
            if (active is null)
            {
                return false;
            }

            active.Cancel();
            return true;
        }
    }

    public void ResetContext()
    {
        lock (gate)
        {
            EnsureIdle();
            clearHistory();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task pending;
        lock (gate)
        {
            disposed = true;
            active?.Cancel();
            pending = completion;
        }

        await pending.ConfigureAwait(false);
    }

    private IAsyncEnumerable<AgUIEvent> Start(
        Func<CancellationToken, IAsyncEnumerable<AgUIEvent>> execute, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            EnsureIdle();
            var events = Channel.CreateUnbounded<AgUIEvent>(new UnboundedChannelOptions { SingleWriter = true });
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            active = cancellation;
            completion = Task.Run(() => PublishAsync(execute, events.Writer, cancellation));
            return ReadAsync(events.Reader, completion, cancellation);
        }
    }

    private async Task PublishAsync(
        Func<CancellationToken, IAsyncEnumerable<AgUIEvent>> execute,
        ChannelWriter<AgUIEvent> events, CancellationTokenSource cancellation)
    {
        Exception? failure = null;
        var terminal = false;
        try
        {
            await foreach (var update in execute(cancellation.Token).ConfigureAwait(false))
            {
                terminal |= update is AgUIRunFinished or AgUIRunError;
                await events.WriteAsync(update).ConfigureAwait(false);
            }

            if (!terminal)
            {
                throw new InvalidOperationException("The AG-UI stream ended without a terminal event.");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!terminal)
            {
                await events.WriteAsync(new AgUIRunError(
                    "Workflow cancelled. Files already written are not rolled back.", "CANCELLED")).ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            lock (gate)
            {
                active = null;
                cancellation.Dispose();
            }

            events.TryComplete(failure);
        }
    }

    private async IAsyncEnumerable<AgUIEvent> ReadAsync(
        ChannelReader<AgUIEvent> events, Task producer, CancellationTokenSource cancellation,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        void CancelProducer()
        {
            lock (gate)
            {
                if (ReferenceEquals(active, cancellation))
                {
                    cancellation.Cancel();
                }
            }
        }

        using var registration = cancellationToken.Register(CancelProducer);
        try
        {
            await foreach (var update in events.ReadAllAsync().ConfigureAwait(false))
            {
                yield return update;
            }
        }
        finally
        {
            CancelProducer();
            await producer.ConfigureAwait(false);
        }
    }

    private void EnsureIdle()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (active is not null)
        {
            throw new InvalidOperationException("A work order is already active in this client.");
        }
    }
}
