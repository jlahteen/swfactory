using System.Text.Json;
using SWFactory.Domain.WorkOrders;
using SWFactory.Infrastructure.Persistence;

namespace SWFactory.Infrastructure.Tests;

public class JsonWorkOrderRepositoryTests
{
    [Fact]
    public async Task Execution_lease_prevents_overlapping_hosts_and_is_released_on_disposal()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        try
        {
            var first = new JsonWorkOrderRepository(directory);
            var second = new JsonWorkOrderRepository(directory);
            var id = Guid.NewGuid();
            await using (await first.AcquireExecutionAsync(id, CancellationToken.None))
            {
                await Assert.ThrowsAsync<IOException>(async () =>
                    await second.AcquireExecutionAsync(id, CancellationToken.None));
                await using var otherOrder = await second.AcquireExecutionAsync(Guid.NewGuid(), CancellationToken.None);
            }

            await using (await second.AcquireExecutionAsync(id, CancellationToken.None))
            {
            }

            Assert.Empty(Directory.GetFiles(directory));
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
    public async Task Persists_workspace_and_retains_the_existing_RunIds_storage_name()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        try
        {
            var repository = new JsonWorkOrderRepository(directory);
            var workOrder = new WorkOrder(Guid.NewGuid(), "Build a widget", Environment.CurrentDirectory,
                WorkOrderStatus.Completed, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
            {
                WorkflowRunIds = [Guid.NewGuid()]
            };
            await repository.SaveAsync(workOrder, CancellationToken.None);

            var saved = await repository.FindAsync(workOrder.Id, CancellationToken.None);
            Assert.NotNull(saved);
            Assert.Equal(workOrder.Workspace, saved.Workspace);
            Assert.Equal(workOrder.WorkflowRunIds, saved.WorkflowRunIds);
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, $"{workOrder.Id:D}.json")));
            Assert.Equal(workOrder.WorkflowRunIds[0], json.RootElement.GetProperty("RunIds")[0].GetGuid());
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
