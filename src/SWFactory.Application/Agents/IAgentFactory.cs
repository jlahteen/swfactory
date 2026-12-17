using SWFactory.Domain.Agents;

namespace SWFactory.Application.Agents;

public interface IAgentFactory
{
    IReadOnlyList<AgentDescriptor> Discover();
    IAgent Create(string agentId);
    IAgent CreateOrchestration(string agentId);
    IAgent CreateOrchestration(string agentId, Type responseType);
}
