namespace SWFactory.Domain.Workflows;

public sealed record WorkflowRequest(string Prompt, string? Hint = null)
{
    public string? Workspace { get; init; }
    public IReadOnlyList<WorkflowHistoryEntry> History { get; init; } = [];
}
