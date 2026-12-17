namespace SWFactory.Domain.Workflows;

public sealed record WorkflowDefinition(
    string Name,
    string StartStepId,
    int MaxTurns,
    IReadOnlyList<WorkflowStep> Steps)
{
    public IReadOnlyDictionary<string, WorkflowStep> Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) ||
            string.IsNullOrWhiteSpace(StartStepId) ||
            MaxTurns is < 1 or > 20 || Steps is null ||
            Steps.Count is < 1 or > 20)
        {
            throw new InvalidDataException("The workflow has an invalid header.");
        }

        var steps = new Dictionary<string, WorkflowStep>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in Steps)
        {
            if (step is null || string.IsNullOrWhiteSpace(step.Id) ||
                string.IsNullOrWhiteSpace(step.Task) ||
                string.IsNullOrWhiteSpace(step.AgentId) ||
                !steps.TryAdd(step.Id, step))
            {
                throw new InvalidDataException("The workflow has an invalid step.");
            }
        }

        if (!steps.ContainsKey(StartStepId))
        {
            throw new InvalidDataException("The workflow references a missing step.");
        }

        return steps;
    }
}
