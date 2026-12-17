using System.Text.Json;
using System.Text.Json.Nodes;
using SWFactory.Domain.Workflows;
using SWFactory.Infrastructure.Persistence;

namespace SWFactory.Infrastructure.Tests;

public class JsonWorkflowRepositoryTests
{
    [Fact]
    public async Task Progressive_checkpoint_is_replaced_by_final_result_and_retains_planning_audit()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        try
        {
            var repository = new JsonWorkflowRepository(directory);
            var now = DateTimeOffset.UtcNow;
            var checkpoint = new WorkflowRunResult(Guid.NewGuid(), new WorkflowRequest("Task"),
                new WorkflowDefinition("Progressive", "coordinate", 1,
                    [new WorkflowStep("coordinate", "Writer", "Coordinate")]),
                WorkflowStatus.InProgress, [], now, now)
            {
                Orchestration = [new OrchestrationRecord(1, "Selection", "Small change", ["Writer"], null, null, now)]
            };
            await repository.SaveAsync(checkpoint, CancellationToken.None);
            Assert.Equal(WorkflowStatus.InProgress, (await repository.FindAsync(checkpoint.Id, CancellationToken.None))!.Status);
            await repository.SaveAsync(checkpoint with { Status = WorkflowStatus.NeedsInput, Question = "Which file?" },
                CancellationToken.None);

            var loaded = await repository.FindAsync(checkpoint.Id, CancellationToken.None);
            Assert.Equal(WorkflowStatus.NeedsInput, loaded!.Status);
            Assert.Equal("Small change", Assert.Single(loaded.Orchestration).Rationale);
            Assert.Equal("Which file?", loaded.Question);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Workflow_repository_round_trips_design_and_transcript()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        try
        {
            var repository = new JsonWorkflowRepository(directory);
            var now = DateTimeOffset.UtcNow;
            var result = new WorkflowRunResult(Guid.NewGuid(), new WorkflowRequest("Task"),
                new WorkflowDefinition("Flow", "draft", 2,
                    [new WorkflowStep("draft", "Writer", "Draft")]),
                WorkflowStatus.Completed,
                [new WorkflowTurn(1, "draft", "Writer", "Answer", now)], now, now);
            await repository.SaveAsync(result, CancellationToken.None);
            var loaded = await repository.FindAsync(result.Id, CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal(result.Workflow.Steps[0], loaded.Workflow.Steps[0]);
            Assert.Equal(result.Turns[0], loaded.Turns[0]);
            Assert.Equal(WorkflowStatus.Completed, loaded.Status);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Legacy_result_without_status_is_not_read_as_completed()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var result = new WorkflowRunResult(id, new WorkflowRequest("Task"),
                new WorkflowDefinition("Flow", "draft", 1,
                    [new WorkflowStep("draft", "Writer", "Draft")]),
                WorkflowStatus.Completed,
                [new WorkflowTurn(1, "draft", "Writer", "Answer", now)], now, now);
            var legacy = JsonSerializer.SerializeToNode(result)!.AsObject();
            legacy.Remove("Status");
            legacy["Outcome"] = 0;
            await File.WriteAllTextAsync(Path.Combine(directory, $"{id:D}.json"), legacy.ToJsonString());

            await Assert.ThrowsAsync<JsonException>(() =>
                new JsonWorkflowRepository(directory).FindAsync(id, CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
