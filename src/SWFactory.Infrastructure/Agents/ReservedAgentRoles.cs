namespace SWFactory.Infrastructure.Agents;

/// <summary>
/// Agent roles with structural meaning to the runtime. These role names identify the
/// team-building and orchestration agents by configured role, not by a per-agent flag;
/// each must exist exactly once because <see cref="AgentDefinitionLoader"/> already
/// requires every role to be unique and to match its definition file name.
/// </summary>
public static class ReservedAgentRoles
{
    public const string TeamBuilder = "TeamBuilder";
    public const string Orchestrator = "Orchestrator";

    public static bool IsReserved(string role) =>
        string.Equals(role, TeamBuilder, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, Orchestrator, StringComparison.OrdinalIgnoreCase);
}
