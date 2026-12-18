using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using SWFactory.Application.Workflows;
using SWFactory.Application.WorkOrders;
using SWFactory.Domain.Workflows;
using SWFactory.Domain.WorkOrders;
using SWFactory.Infrastructure.Agents;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;
using SWFactory.Infrastructure.Diagnostics;
using SWFactory.Infrastructure.Persistence;

namespace SWFactory.Infrastructure.Composition;

public sealed class SWFactoryRuntime
{
    private readonly SWFactoryRuntimeOptions options;
    private readonly IWorkflowRepository workflows;
    private readonly IWorkOrderRepository workOrders;
    private readonly TextWriter diagnostics;
    private readonly bool enableHistory;
    private readonly IReadOnlyList<AgentDefinition> definitions;
    private readonly string teamBuilderId;
    private readonly string orchestratorId;
    private ChatSession? session;
    private WorkOrder? currentWorkOrder;
    private IWorkflowRunner? workflowRunner;
    private int running;

    private string? workflowResultDirectory;
    public string WorkflowResultDirectory => workflowResultDirectory
        ?? throw new InvalidOperationException("The host supplied repositories without a workflow result directory.");

    public SWFactoryRuntime(SWFactoryRuntimeOptions options,
        IWorkflowRepository workflows, IWorkOrderRepository workOrders, TextWriter diagnostics, bool enableHistory = true)
    {
        if (options.MaximumTurns is < 1 or > 20 || options.MaximumTotalTurns is < 1 or > 20 ||
            options.MaximumDecisions is < 1 or > 100 || options.MaximumDiscussionTurns is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(options),
                "Execution/total turn limits must be 1-20; decision/discussion limits must be 1-100.");
        }

        this.options = options;
        this.workflows = workflows;
        this.workOrders = workOrders;
        this.diagnostics = diagnostics;
        this.enableHistory = enableHistory;
        definitions = AgentDefinitionLoader.Load(options.AgentDirectory, options.Deployment);
        var teamBuilder = definitions.FirstOrDefault(definition =>
            string.Equals(definition.Role, ReservedAgentRoles.TeamBuilder, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"Exactly one agent must be configured with role '{ReservedAgentRoles.TeamBuilder}'.");
        var orchestrator = definitions.FirstOrDefault(definition =>
            string.Equals(definition.Role, ReservedAgentRoles.Orchestrator, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"Exactly one agent must be configured with role '{ReservedAgentRoles.Orchestrator}'.");

        teamBuilderId = teamBuilder.Role;
        orchestratorId = orchestrator.Role;
    }

    public IAsyncEnumerable<AgUIEvent> StartAsync(
        WorkOrder workOrder, CancellationToken cancellationToken = default) =>
        ExecuteAsync(workOrder, null, null, cancellationToken);

    public Task StartAsync(
        WorkOrder workOrder, Action<AgUIEvent> onUpdate, CancellationToken cancellationToken) =>
        PublishAsync(StartAsync(workOrder, cancellationToken), onUpdate);

    public IAsyncEnumerable<AgUIEvent> ContinueAsync(
        Guid workOrderId, string? message = null, CancellationToken cancellationToken = default) =>
        ExecuteAsync(null, workOrderId, message, cancellationToken);

    public Task ContinueAsync(
        Guid workOrderId, string? message, Action<AgUIEvent> onUpdate, CancellationToken cancellationToken) =>
        PublishAsync(ContinueAsync(workOrderId, message, cancellationToken), onUpdate);

    public async Task<WorkOrderDetails?> GetWorkOrderAsync(
        Guid workOrderId, CancellationToken cancellationToken = default)
    {
        var workOrder = await workOrders.FindAsync(workOrderId, cancellationToken);
        if (workOrder is null)
        {
            return null;
        }

        var results = new List<WorkflowRunResult>();
        var missing = new List<Guid>();
        foreach (var workflowRunId in workOrder.WorkflowRunIds)
        {
            var result = await workflows.FindAsync(workflowRunId, cancellationToken);
            if (result is null)
            {
                missing.Add(workflowRunId);
            }
            else
            {
                results.Add(result);
            }
        }

        return new WorkOrderDetails(workOrder, results, missing);
    }

    public void ClearHistory()
    {
        if (Volatile.Read(ref running) != 0)
        {
            throw new InvalidOperationException("History cannot be cleared while a work order is active.");
        }

        session?.ClearHistory();
    }

    private static async Task PublishAsync(IAsyncEnumerable<AgUIEvent> updates, Action<AgUIEvent> onUpdate)
    {
        ArgumentNullException.ThrowIfNull(onUpdate);
        await foreach (var update in updates.ConfigureAwait(false))
        {
            onUpdate(update);
        }
    }

    private async IAsyncEnumerable<AgUIEvent> ExecuteAsync(
        WorkOrder? workOrder, Guid? workOrderId, string? message,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
        {
            throw new InvalidOperationException("A work order is already active in this runtime.");
        }

        try
        {
            var targetWorkOrderId = workOrderId ?? workOrder?.Id
                ?? throw new ArgumentNullException(nameof(workOrder));
            if (targetWorkOrderId == Guid.Empty)
            {
                throw new ArgumentException("A work order requires a non-empty ID.");
            }

            await using var lease = await workOrders.AcquireExecutionAsync(targetWorkOrderId, cancellationToken);
            var starting = workOrderId is null;
            if (workOrderId is { } id)
            {
                workOrder = await workOrders.FindAsync(id, cancellationToken)
                    ?? throw new InvalidOperationException($"Work order {id:D} not found.");
            }

            ArgumentNullException.ThrowIfNull(workOrder);
            if (workOrder.Id == Guid.Empty || string.IsNullOrWhiteSpace(workOrder.Description))
            {
                throw new ArgumentException("A work order requires an ID and description.", nameof(workOrder));
            }

            if (string.IsNullOrWhiteSpace(workOrder.Workspace) ||
                !Path.IsPathFullyQualified(workOrder.Workspace) || !Directory.Exists(workOrder.Workspace))
            {
                throw new ArgumentException(
                    "The work order must specify an existing, absolute workspace directory.", nameof(workOrder));
            }

            if (workOrder.Status == WorkOrderStatus.InProgress)
            {
                throw new InvalidOperationException(
                    $"Work order {workOrder.Id:D} already has a workflow in progress; " +
                    "checkpoint recovery is not supported.");
            }

            if (starting && (workOrder.Status != WorkOrderStatus.NotStarted ||
                workOrder.WorkflowRunIds.Count != 0 ||
                await workOrders.FindAsync(workOrder.Id, cancellationToken) is not null))
            {
                throw new InvalidOperationException("Start requires a new work order; use Continue for an existing one.");
            }

            if (currentWorkOrder?.Id != workOrder.Id)
            {
                CreatePipeline(workOrder);
            }
            else if (!string.Equals(currentWorkOrder.Workspace, workOrder.Workspace, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The saved work order's workspace changed during this session.");
            }

            if (starting)
            {
                await workOrders.SaveAsync(workOrder, cancellationToken);
            }

            var prompt = starting ? workOrder.Description :
                $"Work order: {workOrder.Description}\n\n{message ?? "Continue work on this work order."}";
            var tracker = new WorkOrderTrackingRunner(workflowRunner!, workOrders, TimeProvider.System, workOrder);
            var runner = new AgUIWorkflowAdapter(tracker, TimeProvider.System,
                new WorkflowDiagnosticLogger(diagnostics, options.ApiKey));
            await foreach (var update in runner.RunStreamingAsync(
                new WorkflowRequest(prompt) { Workspace = workOrder.Workspace }, cancellationToken))
            {
                yield return update;
            }
        }
        finally
        {
            Volatile.Write(ref running, 0);
        }
    }

    private void CreatePipeline(WorkOrder workOrder)
    {
        var factory = new AzureOpenAIAgentFactory(options.Endpoint, options.ApiKey,
            definitions, AgentToolRegistry.ForWorkspace(workOrder.Workspace));
        var orchestrationOptions = new OrchestrationOptions(
            new WorkflowOrchestrator(factory, teamBuilderId, orchestratorId),
            factory, options.MaximumDecisions, options.MaximumDiscussionTurns, options.MaximumTotalTurns);
        IWorkflowRunner engine = new WorkflowEngine(
            factory, workflows, TimeProvider.System, orchestrationOptions, options.MaximumTurns);
        session = new ChatSession(engine);
        workflowRunner = enableHistory ? session : engine;
        currentWorkOrder = workOrder;
    }

    public static SWFactoryRuntime FromConfiguration(
        IConfiguration configuration, TextWriter diagnostics, bool enableHistory = true)
    {
        var directory = configuration["RepositoriesDirectory"] ?? "repositories";
        var resultDirectory = Path.Combine(directory, "workflows");
        var runtime = FromConfiguration(configuration, new JsonWorkflowRepository(resultDirectory),
            new JsonWorkOrderRepository(Path.Combine(directory, "workorders")), diagnostics, enableHistory);
        runtime.workflowResultDirectory = resultDirectory;
        return runtime;
    }

    public static SWFactoryRuntime FromConfiguration(IConfiguration configuration,
        IWorkflowRepository workflows, IWorkOrderRepository workOrders, TextWriter diagnostics, bool enableHistory)
    {
        if (!int.TryParse(configuration["Workflow:MaximumTurns"], out var maximumTurns))
        {
            throw new InvalidOperationException("Workflow:MaximumTurns must be an integer between 1 and 20.");
        }

        var options = new SWFactoryRuntimeOptions
        {
            Endpoint = configuration["AzureOpenAI:Endpoint"] ?? "",
            ApiKey = configuration["AzureOpenAI:ApiKey"] ?? "",
            Deployment = configuration["AzureOpenAI:Deployment"] ?? "",
            AgentDirectory = Path.Combine(AppContext.BaseDirectory, "Agents"),
            MaximumTurns = maximumTurns,
            MaximumDecisions = ReadLimit(configuration, "MaximumDecisions", 20),
            MaximumDiscussionTurns = ReadLimit(configuration, "MaximumDiscussionTurns", 12),
            MaximumTotalTurns = ReadLimit(configuration, "MaximumTotalTurns", 20)
        };
        return new SWFactoryRuntime(options, workflows, workOrders, diagnostics, enableHistory);
    }

    private static int ReadLimit(IConfiguration configuration, string name, int defaultValue)
    {
        var value = configuration[$"Workflow:{name}"];
        return value is null ? defaultValue : int.TryParse(value, out var parsed) ? parsed
            : throw new InvalidOperationException($"Workflow:{name} must be an integer.");
    }
}
