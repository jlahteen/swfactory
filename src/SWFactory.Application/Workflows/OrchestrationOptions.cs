using SWFactory.Application.Agents;

namespace SWFactory.Application.Workflows;

public sealed record OrchestrationOptions(
    IWorkflowOrchestrator Orchestrator,
    IAgentFactory AgentFactory,
    int MaximumDecisions = 20,
    int MaximumDiscussionTurns = 12,
    int MaximumTotalTurns = 20);
