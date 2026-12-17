namespace SWFactory.Infrastructure.Composition;

public sealed class SWFactoryRuntimeOptions
{
    public required string Endpoint { get; init; }
    public required string ApiKey { get; init; }
    public required string Deployment { get; init; }
    public required string AgentDirectory { get; init; }
    public required int MaximumTurns { get; init; }
    public int MaximumDecisions { get; init; } = 20;
    public int MaximumDiscussionTurns { get; init; } = 12;
    public int MaximumTotalTurns { get; init; } = 20;
}
