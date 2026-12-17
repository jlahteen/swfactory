using SWFactory.Domain.Agents;
using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Workflows;

public interface IWorkflowOrchestrator
{
    Task<AgentSelection> SelectAsync(WorkflowRequest request, IReadOnlyList<AgentDescriptor> catalog,
        CancellationToken cancellationToken);
    Task<OrchestrationDecision> DecideAsync(WorkflowOrchestrationContext context, CancellationToken cancellationToken);
}
