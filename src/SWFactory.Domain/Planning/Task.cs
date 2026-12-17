namespace SWFactory.Domain.Planning;

public sealed record Task(
    string Id,
    string Title,
    WorkStatus Status,
    string Description,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<Subtask> Subtasks);
