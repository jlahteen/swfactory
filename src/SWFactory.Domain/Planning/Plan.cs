namespace SWFactory.Domain.Planning;

public sealed record Plan(
    string Summary,
    IReadOnlyList<Task> Tasks,
    IReadOnlyList<string> Validation,
    IReadOnlyList<string> Risks)
{
    public static Plan Create(
        string summary,
        IReadOnlyList<Task> tasks,
        IReadOnlyList<string> validation,
        IReadOnlyList<string> risks)
    {
        if (string.IsNullOrWhiteSpace(summary) ||
            tasks is null || tasks.Count == 0 ||
            tasks.Any(task => task is null ||
                string.IsNullOrWhiteSpace(task.Id) ||
                string.IsNullOrWhiteSpace(task.Title) ||
                !Enum.IsDefined(task.Status) ||
                string.IsNullOrWhiteSpace(task.Description) ||
                task.Dependencies is null ||
                task.Dependencies.Any(string.IsNullOrWhiteSpace) ||
                task.Subtasks is null ||
                task.Subtasks.Any(subtask => subtask is null ||
                    string.IsNullOrWhiteSpace(subtask.Id) ||
                    string.IsNullOrWhiteSpace(subtask.Title) ||
                    !Enum.IsDefined(subtask.Status) ||
                    string.IsNullOrWhiteSpace(subtask.Description) ||
                    subtask.Dependencies is null ||
                    subtask.Dependencies.Any(string.IsNullOrWhiteSpace))) ||
            validation is null || validation.Count == 0 ||
            validation.Any(string.IsNullOrWhiteSpace) ||
            risks is null || risks.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("A plan requires a summary, valid tasks and subtasks, and validation; risks may be empty.");
        }

        var taskIds = tasks.Select(task => task.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (taskIds.Count != tasks.Count)
        {
            throw new ArgumentException("Task IDs must be unique.", nameof(tasks));
        }

        var allIds = new HashSet<string>(taskIds, StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            var subtaskIds = task.Subtasks.Select(subtask => subtask.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (subtaskIds.Count != task.Subtasks.Count ||
                task.Subtasks.Any(subtask => !allIds.Add(subtask.Id)) ||
                !ValidDependencies(task.Id, task.Dependencies, taskIds) ||
                task.Subtasks.Any(subtask => !ValidDependencies(
                    subtask.Id, subtask.Dependencies, subtaskIds)) ||
                HasCycle(task.Subtasks.ToDictionary(
                    subtask => subtask.Id, subtask => subtask.Dependencies,
                    StringComparer.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Task and subtask IDs and dependencies must be unique, valid and acyclic.", nameof(tasks));
            }
        }

        if (HasCycle(tasks.ToDictionary(
                task => task.Id, task => task.Dependencies,
                StringComparer.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Task dependencies must be acyclic.", nameof(tasks));
        }

        return new Plan(
            summary.Trim(),
            tasks.Select(task => task with
            {
                Dependencies = task.Dependencies.ToArray(),
                Subtasks = task.Subtasks.Select(subtask => subtask with
                {
                    Dependencies = subtask.Dependencies.ToArray()
                }).ToArray()
            }).ToArray(),
            validation.ToArray(),
            risks.ToArray());
    }

    public void RequireReadyWork(string? id)
    {
        var task = Tasks.FirstOrDefault(task =>
            string.Equals(task.Id, id, StringComparison.OrdinalIgnoreCase) ||
            task.Subtasks.Any(subtask => string.Equals(subtask.Id, id, StringComparison.OrdinalIgnoreCase)));
        if (task is null || task.Status is WorkStatus.Done or WorkStatus.Blocked ||
            task.Dependencies.Any(dependency => Tasks.First(item =>
                string.Equals(item.Id, dependency, StringComparison.OrdinalIgnoreCase)).Status != WorkStatus.Done))
        {
            throw new InvalidDataException("Assignment must reference ready, unfinished plan work.");
        }

        var subtask = task.Subtasks.FirstOrDefault(item =>
            string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        if (subtask is not null && (subtask.Status is WorkStatus.Done or WorkStatus.Blocked ||
            subtask.Dependencies.Any(dependency => task.Subtasks.First(item =>
                string.Equals(item.Id, dependency, StringComparison.OrdinalIgnoreCase)).Status != WorkStatus.Done)) ||
            subtask is null && task.Subtasks.Any(item => item.Status != WorkStatus.Done))
        {
            throw new InvalidDataException("Subtask dependencies must be finished before scheduling dependent work.");
        }
    }

    public static Plan ValidateRevision(Plan? current, Plan? proposal, IReadOnlySet<string> executedTasks)
    {
        if (proposal is null)
        {
            throw new InvalidDataException("A plan revision requires a plan.");
        }

        Plan validated;
        try
        {
            validated = Create(proposal.Summary, proposal.Tasks, proposal.Validation, proposal.Risks);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Invalid plan revision.", exception);
        }

        var prior = Flatten(current).ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var next = Flatten(validated).ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var done in prior.Values.Where(item => item.Status == WorkStatus.Done))
        {
            if (!next.TryGetValue(done.Id, out var item) || item.Status != WorkStatus.Done ||
                item.Title != done.Title || item.Description != done.Description || item.Parent != done.Parent ||
                !item.Dependencies.SequenceEqual(done.Dependencies, StringComparer.Ordinal))
            {
                throw new InvalidDataException("Completed plan work cannot be removed or rewritten.");
            }
        }

        foreach (var done in current?.Tasks.Where(task => task.Status == WorkStatus.Done) ?? [])
        {
            var replacement = validated.Tasks.First(task => task.Id == done.Id);
            if (!replacement.Subtasks.Select(item => item.Id).SequenceEqual(done.Subtasks.Select(item => item.Id)))
            {
                throw new InvalidDataException("Completed task subtasks cannot be rewritten.");
            }
        }

        foreach (var done in next.Values.Where(item => item.Status == WorkStatus.Done))
        {
            if (done.Dependencies.Any(dependency => next[dependency].Status != WorkStatus.Done))
            {
                throw new InvalidDataException("Done work cannot have unfinished dependencies.");
            }

            var parent = validated.Tasks.FirstOrDefault(task => task.Id == done.Id);
            if (!executedTasks.Contains(done.Id) &&
                !(parent is not null && parent.Subtasks.Count > 0 && parent.Subtasks.All(item => item.Status == WorkStatus.Done)))
            {
                throw new InvalidDataException("Plan work cannot be marked done before its assignment finishes.");
            }
        }

        return validated;

        static IEnumerable<(string Id, string Title, string Description, WorkStatus Status,
            IReadOnlyList<string> Dependencies, string? Parent)> Flatten(Plan? plan) =>
            plan?.Tasks.SelectMany(task =>
                new[] { (task.Id, task.Title, task.Description, task.Status, task.Dependencies, (string?)null) }
                    .Concat(task.Subtasks.Select(subtask =>
                        (subtask.Id, subtask.Title, subtask.Description, subtask.Status, subtask.Dependencies, (string?)task.Id))))
            ?? [];
    }

    private static bool ValidDependencies(
        string id, IReadOnlyList<string> dependencies, HashSet<string> allowedIds) =>
        dependencies.Distinct(StringComparer.OrdinalIgnoreCase).Count() == dependencies.Count &&
        dependencies.All(dependency =>
            allowedIds.Contains(dependency) &&
            !string.Equals(id, dependency, StringComparison.OrdinalIgnoreCase));

    private static bool HasCycle(Dictionary<string, IReadOnlyList<string>> dependencies)
    {
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool Visit(string id)
        {
            if (visiting.Contains(id))
            {
                return true;
            }

            if (!visited.Add(id))
            {
                return false;
            }

            visiting.Add(id);
            var cyclic = dependencies[id].Any(Visit);
            visiting.Remove(id);
            return cyclic;
        }

        return dependencies.Keys.Any(Visit);
    }
}
