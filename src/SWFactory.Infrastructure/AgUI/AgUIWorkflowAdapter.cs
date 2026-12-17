using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SWFactory.Application.Workflows;
using SWFactory.Application.Workflows.Streaming;
using SWFactory.Domain.Workflows;
using SWFactory.Infrastructure.Agents;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.Infrastructure.AgUI;

public sealed class AgUIWorkflowAdapter(
    IWorkflowRunner workflows, TimeProvider clock, ILogger<AgUIWorkflowAdapter> logger) : IAgUIRunner
{
    public async IAsyncEnumerable<AgUIEvent> RunStreamingAsync(
        WorkflowRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var updates = ReadUpdates(request, cancellationToken).GetAsyncEnumerator(cancellationToken);
        Guid? activeRunId = null;
        string? activeStepId = null;
        string? activeAgentId = null;
        var phase = "workflow design";
        int? maxTurns = null;
        while (true)
        {
            Exception? failure = null;
            var hasNext = false;
            try
            {
                hasNext = await updates.MoveNextAsync();
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            if (failure is not null)
            {
                if (failure is not OperationCanceledException)
                {
                    logger.LogError(failure,
                        "Workflow {RunId} failed during {Phase} (step {StepId}, agent {AgentId}).",
                        activeRunId, phase, activeStepId, activeAgentId);
                }

                yield return new AgUIRunError(
                    failure is OperationCanceledException
                        ? "Workflow cancelled. Files already written are not rolled back."
                        : failure is InvalidDataException
                            ? failure.Message
                            : "Workflow execution failed; no completed result is available.",
                    failure is OperationCanceledException ? "CANCELLED" : "WORKFLOW_ERROR")
                {
                    Timestamp = clock.GetUtcNow().ToUnixTimeMilliseconds()
                };
                yield break;
            }

            if (!hasNext)
            {
                logger.LogError("Workflow {RunId} ended without a final result during step {StepId}, agent {AgentId}.",
                    activeRunId, activeStepId, activeAgentId);
                yield return new AgUIRunError("Workflow stream ended without a final result.", "INCOMPLETE_STREAM")
                {
                    Timestamp = clock.GetUtcNow().ToUnixTimeMilliseconds()
                };
                yield break;
            }

            var update = updates.Current;
            activeRunId = update.WorkflowRunId;
            var runId = update.WorkflowRunId.ToString("D");
            var timestamp = update.At.ToUnixTimeMilliseconds();
            switch (update)
            {
                case WorkflowPhaseChanged changed:
                    phase = changed.Phase;
                    yield return new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
                    {
                        phase = changed.Phase,
                        message = changed.Message,
                        agent = SpeakerFor(changed.Phase)
                    })) { Timestamp = timestamp };
                    break;
                case WorkflowStarted:
                    yield return new AgUIRunStarted(runId, runId) { Timestamp = timestamp };
                    yield return new AgUIStepStarted("Design workflow") { Timestamp = timestamp };
                    break;
                case WorkflowDesigned designed:
                    maxTurns = designed.Definition.MaxTurns;
                    phase = "workflow execution";
                    yield return new AgUIStepFinished("Design workflow") { Timestamp = timestamp };
                    break;
                case WorkflowStepStarted started:
                    phase = "step execution";
                    activeStepId = started.Step.Id;
                    activeAgentId = started.Step.AgentId;
                    yield return new AgUICustomEvent("swfactory.step", JsonSerializer.SerializeToElement(new
                    {
                        turn = started.Sequence,
                        maxTurns,
                        stepId = started.Step.Id,
                        agentId = started.Step.AgentId,
                        isReview = started.Step.IsReview
                    })) { Timestamp = timestamp };
                    yield return new AgUIStepStarted(StepName(started.Sequence, started.Step.Id))
                        { Timestamp = timestamp };
                    yield return new AgUITextMessageStart(MessageId(runId, started.Sequence), started.Step.AgentId)
                        { Timestamp = timestamp };
                    break;
                case WorkflowTextDelta delta:
                    yield return new AgUITextMessageContent(MessageId(runId, delta.Sequence), delta.Text)
                        { Timestamp = timestamp };
                    break;
                case WorkflowStepFinished finished:
                    yield return new AgUITextMessageEnd(MessageId(runId, finished.Turn.Sequence))
                        { Timestamp = timestamp };
                    yield return new AgUIStepFinished(StepName(finished.Turn.Sequence, finished.Turn.StepId))
                        { Timestamp = timestamp };
                    activeStepId = null;
                    activeAgentId = null;
                    phase = "after step execution";
                    break;
                case WorkflowFinished finished:
                    var result = JsonSerializer.SerializeToElement(finished.Result, AgUIJson.Options);
                    var stopped = finished.Result.Status != WorkflowStatus.Completed;
                    if (stopped)
                    {
                        yield return new AgUICustomEvent("swfactory.result", result) { Timestamp = timestamp };
                    }

                    yield return new AgUIRunFinished(runId, runId,
                        new AgUIRunOutcome(stopped ? "cancelled" : "success"))
                    {
                        Timestamp = timestamp,
                        Result = stopped ? null : result
                    };
                    yield break;
                default:
                    throw new InvalidOperationException($"Unsupported workflow update: {update.GetType().Name}.");
            }
        }
    }

    private async IAsyncEnumerable<WorkflowUpdate> ReadUpdates(
        WorkflowRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var update in workflows.RunStreamingAsync(request, cancellationToken)
            .WithCancellation(cancellationToken))
        {
            yield return update;
        }
    }

    private static string MessageId(string runId, int sequence) => $"{runId}:turn:{sequence}";
    private static string StepName(int sequence, string stepId) => $"{sequence}: {stepId}";

    // Identifies which configured role a phase relates to, for every phase the orchestration loop
    // can emit. The CLI decides separately whether a phase's message is shown in Chat (only when
    // it quotes an agent's own rationale) versus just updating a live "who is working" indicator
    // (pre-call narration such as "Selecting agents"/"Orchestrating", before any agent has spoken).
    private static string SpeakerFor(string phase) => phase switch
    {
        "Selecting agents" or "Team selected" => ReservedAgentRoles.TeamBuilder,
        _ => ReservedAgentRoles.Orchestrator
    };
}
