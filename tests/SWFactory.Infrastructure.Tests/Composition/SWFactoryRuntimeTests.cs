using Microsoft.Extensions.Configuration;
using SWFactory.Application.WorkOrders;
using SWFactory.Domain.Workflows;
using SWFactory.Domain.WorkOrders;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;
using SWFactory.Infrastructure.Composition;
using SWFactory.Infrastructure.Persistence;

namespace SWFactory.Infrastructure.Tests;

public class SWFactoryRuntimeTests
{
    [Theory]
    [InlineData(false, true, "TeamBuilder")]
    [InlineData(true, false, "Orchestrator")]
    [InlineData(false, false, "TeamBuilder")]
    public void Requires_both_team_builder_and_orchestrator_roles(
        bool includeTeamBuilder, bool includeOrchestrator, string expectedMissingRole)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(directory, "Writer");
            if (includeTeamBuilder)
            {
                WriteDefinition(directory, "TeamBuilder");
            }

            if (includeOrchestrator)
            {
                WriteDefinition(directory, "Orchestrator");
            }

            using var diagnostics = new StringWriter();
            var error = Assert.Throws<InvalidOperationException>(() => new SWFactoryRuntime(
                Options(directory), new JsonWorkflowRepository(Path.Combine(directory, "results")),
                new JsonWorkOrderRepository(Path.Combine(directory, "orders")), diagnostics, enableHistory: false));

            Assert.Contains($"role '{expectedMissingRole}'", error.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Rejects_agent_tools_that_are_not_registered_for_the_workspace()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(directory, "TeamBuilder");
            WriteDefinition(directory, "Orchestrator");
            WriteDefinition(directory, "Writer");
            File.AppendAllText(Path.Combine(directory, "Writer.yml"), "\ntools:\n  - unregistered_tool\n");
            using var diagnostics = new StringWriter();

            var runtime = new SWFactoryRuntime(
                Options(directory), new JsonWorkflowRepository(Path.Combine(directory, "results")),
                new JsonWorkOrderRepository(Path.Combine(directory, "orders")), diagnostics, enableHistory: false);
            var error = await Assert.ThrowsAsync<ArgumentException>(() => Drain(runtime.StartAsync(NewWorkOrder(directory))));

            Assert.Contains("unknown or duplicate tool", error.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task Composes_a_cancellable_AGUI_pipeline_without_calling_Azure(
        bool enableHistory, bool taskBased, bool clientBased)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(directory, "TeamBuilder");
            WriteDefinition(directory, "Orchestrator");
            WriteDefinition(directory, "Writer");
            using var diagnostics = new StringWriter();
            using var cancellation = new CancellationTokenSource();
            var workOrders = new CancellingRepository(Path.Combine(directory, "orders"), cancellation);
            var runtime = new SWFactoryRuntime(Options(directory),
                new JsonWorkflowRepository(Path.Combine(directory, "results")),
                workOrders, diagnostics, enableHistory);
            var updates = new List<AgUIEvent>();
            var workOrder = NewWorkOrder(directory);
            var workOrderId = workOrder.Id;

            if (clientBased)
            {
                await using var client = new SWFactoryClient(runtime);
                await foreach (var update in client.SubmitWorkOrderAsync(workOrder, cancellation.Token))
                {
                    updates.Add(update);
                }
                Assert.False(client.IsBusy);
            }
            else if (taskBased)
            {
                await runtime.StartAsync(workOrder, updates.Add, cancellation.Token);
            }
            else
            {
                await foreach (var update in runtime.StartAsync(workOrder, cancellation.Token))
                {
                    updates.Add(update);
                }
            }

            Assert.Equal("CANCELLED", Assert.IsType<AgUIRunError>(Assert.Single(updates)).Code);
            var saved = await workOrders.FindAsync(workOrderId, CancellationToken.None);
            Assert.Equal(workOrder.Workspace, saved!.Workspace);
            Assert.Equal(WorkOrderStatus.Cancelled, saved.Status);
            Assert.Empty(diagnostics.ToString());
            runtime.ClearHistory();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Client_reports_cancellation_before_the_AGUI_adapter_starts()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(directory, "TeamBuilder");
            WriteDefinition(directory, "Orchestrator");
            WriteDefinition(directory, "Writer");
            using var diagnostics = new StringWriter();
            using var cancellation = new CancellationTokenSource();
            var runtime = new SWFactoryRuntime(Options(directory),
                new JsonWorkflowRepository(Path.Combine(directory, "results")),
                new JsonWorkOrderRepository(Path.Combine(directory, "orders")), diagnostics, enableHistory: true);
            var updates = new List<AgUIEvent>();
            await using var client = new SWFactoryClient(runtime);
            cancellation.Cancel();

            await foreach (var update in client.SubmitWorkOrderAsync(NewWorkOrder(directory), cancellation.Token))
            {
                updates.Add(update);
            }

            Assert.Equal("CANCELLED", Assert.IsType<AgUIRunError>(Assert.Single(updates)).Code);
            Assert.False(client.IsBusy);
            client.ResetContext();
            Assert.Empty(diagnostics.ToString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static SWFactoryRuntimeOptions Options(string directory) => new()
    {
        Endpoint = "https://example.openai.azure.com/",
        ApiKey = "test-key",
        Deployment = "test-deployment",
        AgentDirectory = directory,
        MaximumTurns = 6
    };

    private static void WriteDefinition(string directory, string role) =>
        File.WriteAllText(Path.Combine(directory, $"{role}.yml"), $"role: {role}\ninstructions: Handle requests.\n");

    [Fact]
    public async Task FromConfiguration_loads_workorders_from_the_configured_repositories_directory()
    {
        var agentDirectory = Path.Combine(AppContext.BaseDirectory, "Agents");
        ResetAgentDirectory(agentDirectory);
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(agentDirectory, "TeamBuilder");
            WriteDefinition(agentDirectory, "Orchestrator");
            var workOrder = NewWorkOrder(directory);
            await new JsonWorkOrderRepository(Path.Combine(directory, "workorders"))
                .SaveAsync(workOrder, CancellationToken.None);
            var configuration = BuildConfiguration(new Dictionary<string, string?>
            {
                ["Workflow:MaximumTurns"] = "6",
                ["RepositoriesDirectory"] = directory
            });
            var runtime = SWFactoryRuntime.FromConfiguration(configuration, TextWriter.Null);

            var details = await runtime.GetWorkOrderAsync(workOrder.Id);

            Assert.NotNull(details);
            Assert.Equal(workOrder.Id, details.WorkOrder.Id);
            Assert.Equal(workOrder.Workspace, details.WorkOrder.Workspace);
            Assert.Equal(Path.Combine(directory, "workflows"), runtime.WorkflowResultDirectory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            Directory.Delete(agentDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task FromConfiguration_composes_a_runtime_using_the_default_agent_directory_convention()
    {
        var agentDirectory = Path.Combine(AppContext.BaseDirectory, "Agents");
        ResetAgentDirectory(agentDirectory);
        try
        {
            WriteDefinition(agentDirectory, "TeamBuilder");
            WriteDefinition(agentDirectory, "Orchestrator");
            WriteDefinition(agentDirectory, "Writer");
            // Only the required keys are set; MaximumDecisions/MaximumDiscussionTurns/MaximumTotalTurns
            // are omitted to confirm their defaults (20/12/20) still produce a valid runtime.
            var configuration = BuildConfiguration(new Dictionary<string, string?>
            {
                ["AzureOpenAI:Endpoint"] = "https://example.openai.azure.com/",
                ["AzureOpenAI:ApiKey"] = "test-key",
                ["AzureOpenAI:Deployment"] = "test-deployment",
                ["Workflow:MaximumTurns"] = "6"
            });
            var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                using var diagnostics = new StringWriter();
                using var cancellation = new CancellationTokenSource();
                var runtime = SWFactoryRuntime.FromConfiguration(configuration,
                    new JsonWorkflowRepository(Path.Combine(directory, "results")),
                    new CancellingRepository(Path.Combine(directory, "orders"), cancellation), diagnostics, enableHistory: false);
                var updates = new List<AgUIEvent>();

                await foreach (var update in runtime.StartAsync(NewWorkOrder(directory), cancellation.Token))
                {
                    updates.Add(update);
                }

                Assert.Equal("CANCELLED", Assert.IsType<AgUIRunError>(Assert.Single(updates)).Code);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        finally
        {
            Directory.Delete(agentDirectory, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-number")]
    public void FromConfiguration_rejects_missing_or_non_integer_MaximumTurns(string? maximumTurns)
    {
        var values = new Dictionary<string, string?>
        {
            ["AzureOpenAI:Endpoint"] = "https://example.openai.azure.com/",
            ["AzureOpenAI:ApiKey"] = "test-key",
            ["AzureOpenAI:Deployment"] = "test-deployment"
        };
        if (maximumTurns is not null)
        {
            values["Workflow:MaximumTurns"] = maximumTurns;
        }

        var configuration = BuildConfiguration(values);

        var error = Assert.Throws<InvalidOperationException>(() => SWFactoryRuntime.FromConfiguration(
            configuration, new JsonWorkflowRepository(Path.GetTempPath()),
            new JsonWorkOrderRepository(Path.GetTempPath()), TextWriter.Null, enableHistory: false));

        Assert.Equal("Workflow:MaximumTurns must be an integer between 1 and 20.", error.Message);
    }

    [Theory]
    [InlineData("MaximumDecisions")]
    [InlineData("MaximumDiscussionTurns")]
    [InlineData("MaximumTotalTurns")]
    public void FromConfiguration_rejects_non_integer_optional_budget_values(string key)
    {
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["AzureOpenAI:Endpoint"] = "https://example.openai.azure.com/",
            ["AzureOpenAI:ApiKey"] = "test-key",
            ["AzureOpenAI:Deployment"] = "test-deployment",
            ["Workflow:MaximumTurns"] = "6",
            [$"Workflow:{key}"] = "not-a-number"
        });

        var error = Assert.Throws<InvalidOperationException>(() => SWFactoryRuntime.FromConfiguration(
            configuration, new JsonWorkflowRepository(Path.GetTempPath()),
            new JsonWorkOrderRepository(Path.GetTempPath()), TextWriter.Null, enableHistory: false));

        Assert.Equal($"Workflow:{key} must be an integer.", error.Message);
    }

    [Fact]
    public void FromConfiguration_passes_parsed_values_through_to_the_runtimes_own_range_validation()
    {
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["AzureOpenAI:Endpoint"] = "https://example.openai.azure.com/",
            ["AzureOpenAI:ApiKey"] = "test-key",
            ["AzureOpenAI:Deployment"] = "test-deployment",
            ["Workflow:MaximumTurns"] = "25"
        });

        Assert.Throws<ArgumentOutOfRangeException>(() => SWFactoryRuntime.FromConfiguration(
            configuration, new JsonWorkflowRepository(Path.GetTempPath()),
            new JsonWorkOrderRepository(Path.GetTempPath()), TextWriter.Null, enableHistory: false));
    }

    private static IConfiguration BuildConfiguration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public async Task Status_includes_saved_results_and_explicitly_reports_missing_results_without_Azure_credentials()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(directory, "TeamBuilder");
            WriteDefinition(directory, "Orchestrator");
            var workOrders = new JsonWorkOrderRepository(Path.Combine(directory, "orders"));
            var workflows = new JsonWorkflowRepository(Path.Combine(directory, "results"));
            var workflowRunId = Guid.NewGuid();
            var missingId = Guid.NewGuid();
            var workOrder = NewWorkOrder(directory) with
            {
                Status = WorkOrderStatus.PausedForInput,
                WorkflowRunIds = [workflowRunId, missingId]
            };
            await workOrders.SaveAsync(workOrder, CancellationToken.None);
            var now = DateTimeOffset.UtcNow;
            await workflows.SaveAsync(new WorkflowRunResult(workflowRunId, new WorkflowRequest("Request"),
                new WorkflowDefinition("Flow", "first", 1, [new WorkflowStep("first", "Writer", "Implement")]),
                WorkflowStatus.NeedsInput, [], now, now), CancellationToken.None);
            var options = new SWFactoryRuntimeOptions
            {
                Endpoint = "", ApiKey = "", Deployment = "", AgentDirectory = directory, MaximumTurns = 6
            };
            var runtime = new SWFactoryRuntime(options, workflows, workOrders, TextWriter.Null);

            var details = await runtime.GetWorkOrderAsync(workOrder.Id);

            Assert.NotNull(details);
            Assert.Equal(workOrder.Workspace, details.WorkOrder.Workspace);
            Assert.Equal(WorkOrderStatus.PausedForInput, details.WorkOrder.Status);
            Assert.Equal(WorkflowStatus.NeedsInput, Assert.Single(details.WorkflowRuns).Status);
            Assert.Equal([missingId], details.MissingWorkflowRunIds);
            Assert.Null(await runtime.GetWorkOrderAsync(Guid.NewGuid()));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Continue_rejects_an_active_or_workspace_less_order_before_creating_agents(bool active)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(directory, "TeamBuilder");
            WriteDefinition(directory, "Orchestrator");
            var workOrders = new JsonWorkOrderRepository(Path.Combine(directory, "orders"));
            var workOrder = NewWorkOrder(directory) with
            {
                Workspace = active ? directory : "",
                Status = active ? WorkOrderStatus.InProgress : WorkOrderStatus.Completed
            };
            await workOrders.SaveAsync(workOrder, CancellationToken.None);
            var runtime = new SWFactoryRuntime(Options(directory),
                new JsonWorkflowRepository(Path.Combine(directory, "results")), workOrders, TextWriter.Null);

            if (active)
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Drain(runtime.ContinueAsync(workOrder.Id)));
                Assert.Contains("already has a workflow in progress", error.Message);
            }
            else
            {
                var error = await Assert.ThrowsAsync<ArgumentException>(() => Drain(runtime.ContinueAsync(workOrder.Id)));
                Assert.Contains("workspace directory", error.Message);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Start_does_not_replace_an_existing_order_and_Continue_reports_a_missing_order()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(directory, "TeamBuilder");
            WriteDefinition(directory, "Orchestrator");
            var workOrders = new JsonWorkOrderRepository(Path.Combine(directory, "orders"));
            var workOrder = NewWorkOrder(directory);
            await workOrders.SaveAsync(workOrder, CancellationToken.None);
            var runtime = new SWFactoryRuntime(Options(directory),
                new JsonWorkflowRepository(Path.Combine(directory, "results")), workOrders, TextWriter.Null);

            var startError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Drain(runtime.StartAsync(workOrder with { Description = "Replace the saved request" })));
            Assert.Contains("use Continue", startError.Message);
            Assert.Equal(workOrder.Description, (await workOrders.FindAsync(workOrder.Id, CancellationToken.None))!.Description);
            await using (await workOrders.AcquireExecutionAsync(workOrder.Id, CancellationToken.None))
            {
                var leaseError = await Assert.ThrowsAsync<IOException>(() => Drain(runtime.ContinueAsync(workOrder.Id)));
                Assert.Contains("exclusive execution access", leaseError.Message);
            }

            var continueError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Drain(runtime.ContinueAsync(Guid.NewGuid())));
            Assert.Contains("not found", continueError.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_fresh_runtime_continues_the_saved_identity_workspace_and_run_lineage(bool taskBased)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(directory, "TeamBuilder");
            WriteDefinition(directory, "Orchestrator");
            WriteDefinition(directory, "Writer");
            var repositoryDirectory = Path.Combine(directory, "orders");
            var workOrders = new JsonWorkOrderRepository(repositoryDirectory);
            var previousId = Guid.NewGuid();
            var workOrder = NewWorkOrder(directory) with
            {
                Status = WorkOrderStatus.PausedForInput,
                WorkflowRunIds = [previousId]
            };
            await workOrders.SaveAsync(workOrder, CancellationToken.None);
            using var cancellation = new CancellationTokenSource();
            var runtime = new SWFactoryRuntime(Options(directory),
                new JsonWorkflowRepository(Path.Combine(directory, "results")),
                new CancellingRepository(repositoryDirectory, cancellation, cancelOnRead: true), TextWriter.Null);
            var updates = new List<AgUIEvent>();

            if (taskBased)
            {
                await runtime.ContinueAsync(workOrder.Id, "Use PostgreSQL", updates.Add, cancellation.Token);
            }
            else
            {
                await foreach (var update in runtime.ContinueAsync(workOrder.Id, "Use PostgreSQL", cancellation.Token))
                {
                    updates.Add(update);
                }
            }

            Assert.Equal("CANCELLED", Assert.IsType<AgUIRunError>(Assert.Single(updates)).Code);
            var saved = await workOrders.FindAsync(workOrder.Id, CancellationToken.None);
            Assert.NotNull(saved);
            Assert.Equal(workOrder.Id, saved.Id);
            Assert.Equal(workOrder.Description, saved.Description);
            Assert.Equal(workOrder.Workspace, saved.Workspace);
            Assert.Equal([previousId], saved.WorkflowRunIds);
            Assert.Equal(WorkOrderStatus.Cancelled, saved.Status);
            Assert.Single(Directory.GetFiles(repositoryDirectory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task Observer_failure_is_reported_once_and_releases_the_execution_lease(
        bool clientBased, bool cancellationFailure, bool matchingToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            WriteDefinition(directory, "TeamBuilder");
            WriteDefinition(directory, "Orchestrator");
            using var cancellation = new CancellationTokenSource();
            var workOrders = new CancellingRepository(Path.Combine(directory, "orders"), cancellation);
            var runtime = new SWFactoryRuntime(Options(directory),
                new JsonWorkflowRepository(Path.Combine(directory, "results")), workOrders, TextWriter.Null);
            var workOrder = NewWorkOrder(directory);
            Exception failure = cancellationFailure
                ? new OperationCanceledException("Observer failed.", matchingToken ? cancellation.Token : default)
                : new InvalidOperationException("Observer failed.");
            var observed = 0;
            void Observe(AgUIEvent update)
            {
                observed++;
                throw failure;
            }

            await using var client = new SWFactoryClient(runtime);
            var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                if (!clientBased)
                {
                    await runtime.StartAsync(workOrder, Observe, cancellation.Token);
                    return;
                }

                await foreach (var update in client.SubmitWorkOrderAsync(workOrder, cancellation.Token))
                {
                    Observe(update);
                }
            });

            Assert.Same(failure, error);
            Assert.Equal(1, observed);
            runtime.ClearHistory();
            var workOrderId = workOrder.Id;
            await using var lease = await workOrders.AcquireExecutionAsync(workOrderId, CancellationToken.None);
            Assert.Equal(WorkOrderStatus.Cancelled,
                (await workOrders.FindAsync(workOrderId, CancellationToken.None))!.Status);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static WorkOrder NewWorkOrder(string workspace) =>
        new(Guid.NewGuid(), "Request", workspace, WorkOrderStatus.NotStarted,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static async Task Drain(IAsyncEnumerable<AgUIEvent> updates)
    {
        await foreach (var _ in updates)
        {
        }
    }

    private sealed class CancellingRepository(
        string directory, CancellationTokenSource cancellation, bool cancelOnRead = false) : IWorkOrderRepository
    {
        private readonly JsonWorkOrderRepository inner = new(directory);

        public ValueTask<IAsyncDisposable> AcquireExecutionAsync(Guid id, CancellationToken cancellationToken) =>
            inner.AcquireExecutionAsync(id, cancellationToken);

        public async Task SaveAsync(WorkOrder workOrder, CancellationToken cancellationToken)
        {
            await inner.SaveAsync(workOrder, cancellationToken);
            if (!cancelOnRead && workOrder.Status == WorkOrderStatus.NotStarted)
            {
                cancellation.Cancel();
            }
        }

        public async Task<WorkOrder?> FindAsync(Guid id, CancellationToken cancellationToken)
        {
            var workOrder = await inner.FindAsync(id, cancellationToken);
            if (cancelOnRead)
            {
                cancellation.Cancel();
            }

            return workOrder;
        }
    }

    private static void ResetAgentDirectory(string agentDirectory)
    {
        if (Directory.Exists(agentDirectory))
        {
            Directory.Delete(agentDirectory, recursive: true);
        }

        Directory.CreateDirectory(agentDirectory);
    }
}
