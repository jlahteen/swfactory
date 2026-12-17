namespace SWFactory.Domain.Planning;

public sealed record Subtask(
    string Id,
    string Title,
    WorkStatus Status,
    string Description,
    IReadOnlyList<string> Dependencies);
