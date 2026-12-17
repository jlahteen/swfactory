using System.Text.Json;
using SWFactory.Application.Agents;
using SWFactory.Domain.Agents;
using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows;

public sealed class WorkflowOrchestrator(IAgentFactory agents, string teamBuilderAgentId, string orchestratorAgentId)
    : IWorkflowOrchestrator
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public async Task<AgentSelection> SelectAsync(WorkflowRequest request, IReadOnlyList<AgentDescriptor> catalog,
        CancellationToken cancellationToken) =>
        Parse<AgentSelection>(await agents.CreateOrchestration(teamBuilderAgentId, typeof(AgentSelection)).RespondAsync(JsonSerializer.Serialize(new
        {
            Request = request,
            AvailableAgents = catalog
        }), cancellationToken), "selection");

    public async Task<OrchestrationDecision> DecideAsync(WorkflowOrchestrationContext context, CancellationToken cancellationToken) =>
        Parse<OrchestrationDecision>(await agents.CreateOrchestration(orchestratorAgentId, typeof(OrchestrationDecision)).RespondAsync(JsonSerializer.Serialize(new
        {
            Context = context
        }), cancellationToken), "decision");

    private static T Parse<T>(string text, string phase)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException($"Orchestrator {phase} response was empty; expected {typeof(T).Name} JSON.");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(text, Options)
                ?? throw new InvalidDataException($"Orchestrator {phase} returned null; expected {typeof(T).Name} JSON.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Orchestrator {phase} response did not match {typeof(T).Name} JSON " +
                $"(line {exception.LineNumber}, byte {exception.BytePositionInLine}). " +
                "Check the inner JSON exception for schema details; response content is not logged.", exception);
        }
    }
}
