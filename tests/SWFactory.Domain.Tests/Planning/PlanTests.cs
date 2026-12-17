using SWFactory.Domain;
using Plan = SWFactory.Domain.Planning.Plan;
using PlanTask = SWFactory.Domain.Planning.Task;
using Subtask = SWFactory.Domain.Planning.Subtask;
using WorkStatus = SWFactory.Domain.Planning.WorkStatus;

namespace SWFactory.Domain.Tests;

public class PlanTests
{
    [Fact]
    public void Progressive_subtasks_require_dependencies_and_can_complete_their_parent()
    {
        var plan = Plan.Create("Change",
        [
            new PlanTask("parent", "Feature", WorkStatus.ToDo, "Deliver feature", [],
            [
                new Subtask("first", "Edit", WorkStatus.ToDo, "Edit code", []),
                new Subtask("second", "Check", WorkStatus.ToDo, "Inspect code", ["first"])
            ])
        ], ["Inspect changes"], []);
        plan.RequireReadyWork("first");
        Assert.Throws<InvalidDataException>(() => plan.RequireReadyWork("second"));
        Assert.Throws<InvalidDataException>(() => plan.RequireReadyWork("parent"));

        var task = plan.Tasks[0];
        var firstFinished = plan with
        {
            Tasks = [task with { Subtasks = [task.Subtasks[0] with { Status = WorkStatus.Done }, task.Subtasks[1]] }]
        };
        var revised = Plan.ValidateRevision(plan, firstFinished, new HashSet<string> { "first" });
        revised.RequireReadyWork("second");
        Assert.Throws<InvalidDataException>(() => revised.RequireReadyWork("first"));

        var allFinished = revised with
        {
            Tasks = [revised.Tasks[0] with
            {
                Status = WorkStatus.Done,
                Subtasks = [revised.Tasks[0].Subtasks[0], revised.Tasks[0].Subtasks[1] with { Status = WorkStatus.Done }]
            }]
        };
        var completed = Plan.ValidateRevision(revised, allFinished, new HashSet<string> { "first", "second" });
        Assert.Equal(WorkStatus.Done, completed.Tasks[0].Status);
        Assert.Throws<InvalidDataException>(() => Plan.ValidateRevision(completed, plan, new HashSet<string>()));
    }

    [Fact]
    public void Done_work_cannot_keep_unfinished_dependencies_even_if_it_was_previously_executed()
    {
        var proposal = Plan.Create("Change",
        [
            new PlanTask("first", "Edit", WorkStatus.ToDo, "Edit code", [], []),
            new PlanTask("second", "Check", WorkStatus.Done, "Inspect code", ["first"], [])
        ], ["Inspect"], []);

        Assert.Throws<InvalidDataException>(() => Plan.ValidateRevision(null, proposal, new HashSet<string> { "second" }));
    }

    [Fact]
    public void Create_rejects_missing_validation()
    {
        Assert.Throws<ArgumentException>(() =>
            Plan.Create("Implement a change",
                [new PlanTask("Task-1", "Edit", WorkStatus.Planned, "Update file", [], [])], [], []));
    }

    [Fact]
    public void Create_rejects_incomplete_tasks()
    {
        Assert.Throws<ArgumentException>(() =>
            Plan.Create("Implement a change",
                [new PlanTask("Task-1", "", WorkStatus.Planned, "Update file", [], [])],
                ["Run tests"], []));
    }

    [Fact]
    public void Create_rejects_incomplete_subtasks()
    {
        Assert.Throws<ArgumentException>(() =>
            Plan.Create("Implement a change",
                [new PlanTask("Task-1", "Edit", WorkStatus.Planned, "Update file", [],
                    [new Subtask("Subtask-1", "", WorkStatus.ToDo, "Update API", [])])],
                ["Run tests"], []));
    }

    [Fact]
    public void Create_supports_tasks_without_subtasks_and_copies_nested_lists()
    {
        var subtaskDependencies = new List<string> { "Subtask-1" };
        var subtasks = new List<Subtask>
        {
            new("Subtask-1", "Update API", WorkStatus.ToDo, "Implement endpoint", []),
            new("Subtask-2", "Test API", WorkStatus.ToDo, "Add tests", subtaskDependencies)
        };
        var taskDependencies = new List<string> { "Task-1" };
        var tasks = new List<PlanTask>
        {
            new("Task-1", "Implement feature", WorkStatus.Planned, "Add API", [], subtasks),
            new("Task-2", "Document feature", WorkStatus.Planned, "Write docs", taskDependencies, [])
        };
        var plan = Plan.Create("Feature", tasks, ["Run tests"], []);

        subtasks.Clear();
        taskDependencies.Clear();
        subtaskDependencies.Clear();
        tasks.Clear();
        Assert.Equal(2, plan.Tasks.Count);
        Assert.Equal(2, plan.Tasks[0].Subtasks.Count);
        Assert.Equal(["Subtask-1"], plan.Tasks[0].Subtasks[1].Dependencies);
        Assert.Equal(["Task-1"], plan.Tasks[1].Dependencies);
        Assert.Empty(plan.Tasks[1].Subtasks);
    }

    [Fact]
    public void Create_rejects_unknown_and_cyclic_dependencies()
    {
        Assert.Throws<ArgumentException>(() => Plan.Create("Feature",
            [new PlanTask("Task-1", "Edit", WorkStatus.Planned, "Update file", ["Task-2"], [])],
            ["Run tests"], []));

        Assert.Throws<ArgumentException>(() => Plan.Create("Feature",
            [
                new PlanTask("Task-1", "Edit", WorkStatus.Planned, "Update file", ["Task-2"], []),
                new PlanTask("Task-2", "Test", WorkStatus.Planned, "Add tests", ["Task-1"], [])
            ], ["Run tests"], []));

        Assert.Throws<ArgumentException>(() => Plan.Create("Feature",
            [new PlanTask("Task-1", "Edit", WorkStatus.Planned, "Update file", [],
            [
                new Subtask("Subtask-1", "Edit API", WorkStatus.ToDo, "Change route", ["Subtask-2"]),
                new Subtask("Subtask-2", "Test API", WorkStatus.ToDo, "Add tests", ["Subtask-1"])
            ])], ["Run tests"], []));

        Assert.Throws<ArgumentException>(() => Plan.Create("Feature",
            [
                new PlanTask("Task-1", "Edit", WorkStatus.Planned, "Update file", [],
                    [new Subtask("Subtask-1", "Edit API", WorkStatus.ToDo, "Change route", ["Subtask-2"])]),
                new PlanTask("Task-2", "Test", WorkStatus.Planned, "Add tests", [],
                    [new Subtask("Subtask-2", "Test API", WorkStatus.ToDo, "Add tests", [])])
            ], ["Run tests"], []));
    }

    [Fact]
    public void Create_rejects_duplicate_ids_and_invalid_status()
    {
        Assert.Throws<ArgumentException>(() => Plan.Create("Feature",
            [
                new PlanTask("Task-1", "Edit", WorkStatus.Planned, "Update file", [], []),
                new PlanTask("task-1", "Test", WorkStatus.Planned, "Add tests", [], [])
            ], ["Run tests"], []));

        Assert.Throws<ArgumentException>(() => Plan.Create("Feature",
            [new PlanTask("Task-1", "Edit", (WorkStatus)99, "Update file", [], [])],
            ["Run tests"], []));
    }
}
