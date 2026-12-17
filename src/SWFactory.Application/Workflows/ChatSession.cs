using System.Runtime.CompilerServices;
using SWFactory.Application.Workflows.Streaming;
using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows;

public sealed class ChatSession(IWorkflowRunner runner) : IWorkflowRunner
{
    private readonly Lock gate = new();
    private readonly List<WorkflowHistoryEntry> history = [];
    private bool running;

    public void ClearHistory()
    {
        lock (gate)
        {
            if (running)
            {
                throw new InvalidOperationException("History cannot be cleared while a workflow is active.");
            }

            history.Clear();
        }
    }

    public async IAsyncEnumerable<WorkflowUpdate> RunStreamingAsync(
        WorkflowRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.History is null || request.History.Count != 0)
        {
            throw new ArgumentException("A chat session supplies its own history.", nameof(request));
        }

        lock (gate)
        {
            if (running)
            {
                throw new InvalidOperationException("A workflow is already active in this session.");
            }

            request = request with { History = history.ToArray() };
            running = true;
        }

        Guid? runId = null;
        WorkflowStatus? status = null;
        var turns = new List<WorkflowTurn>();
        var planningNotes = new List<string>();
        try
        {
            await foreach (var update in runner.RunStreamingAsync(request, cancellationToken)
                .WithCancellation(cancellationToken))
            {
                switch (update)
                {
                    case WorkflowPhaseChanged phase:
                        planningNotes.Add($"{phase.Phase}: {phase.Message}");
                        break;
                    case WorkflowStarted started:
                        runId = started.WorkflowRunId;
                        break;
                    case WorkflowStepFinished step:
                        turns.Add(step.Turn);
                        break;
                    case WorkflowFinished finished:
                        status = finished.Result.Status;
                        break;
                }

                yield return update;
            }
        }
        finally
        {
            lock (gate)
            {
                if (runId is { } id)
                {
                    history.Add(new WorkflowHistoryEntry(id, request.Prompt, status, turns.ToArray(),
                        status is not null ? null : cancellationToken.IsCancellationRequested ? "CANCELLED" : "NOT_COMPLETED")
                    {
                        PlanningNotes = planningNotes.ToArray()
                    });
                }

                running = false;
            }
        }
    }
}
