namespace SWFactory.Infrastructure.Agents;

public sealed record AgentDefinition(
    string Role, string Deployment, string Instructions, string Description = "",
    IReadOnlyList<string>? Tools = null);
