using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Spectre.Console;
using SWFactory.CLI.Interaction;
using SWFactory.CLI.Rendering;
using SWFactory.Domain;
using SWFactory.Domain.WorkOrders;
using SWFactory.Infrastructure.AgUI.Events;
using SWFactory.Infrastructure.Composition;

namespace SWFactory.CLI;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var originalEncoding = Console.OutputEncoding;
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            return await RunAsync(args);
        }
        finally
        {
            Console.OutputEncoding = originalEncoding;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        CommandLineOptions options;
        try
        {
            options = CommandLineOptions.ParseOptions(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine(CommandLineOptions.Usage);
            return 2;
        }

        if (options.Command == "--help")
        {
            Console.WriteLine(CommandLineOptions.Usage);
            return 0;
        }

        using var diagnostics = new StringWriter();
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        var interactiveSession = options.Command != "--show-workorder" && CanRunInteractive();
        if (!interactiveSession)
        {
            Console.CancelKeyPress += cancelHandler;
        }
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
                .AddEnvironmentVariables()
                .Build();
            var runtime = SWFactoryRuntime.FromConfiguration(configuration, diagnostics);
            return options.Command switch
            {
                "interactive" => await EmptyStartAsync(runtime, options, cancellation.Token),
                "--new-workorder" => await NewWorkOrderAsync(runtime, options, cancellation.Token),
                "--show-workorder" => await ShowWorkOrderAsync(runtime, Guid.Parse(options.Value), cancellation.Token),
                "--continue-workorder" => await ContinueWorkOrderAsync(runtime, options, cancellation.Token),
                _ => throw new InvalidOperationException($"Unsupported command '{options.Command}'.")
            };
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Cancelled. Files already written are not rolled back.");
            return 130;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"{ProductInfo.Name} failed: {exception.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            Console.Error.Write(diagnostics.ToString());
        }
    }

    private static async Task<int> EmptyStartAsync(
        SWFactoryRuntime runtime, CommandLineOptions options, CancellationToken cancellationToken)
    {
        if (!CanRunInteractive())
        {
            throw new InvalidOperationException(
                "Empty start requires terminal input/output and at least 45 columns by 14 rows. " +
                "Use --new-workorder with --workspace for one-shot execution.");
        }

        var workspace = Path.GetFullPath(options.Workspace ?? Environment.CurrentDirectory);
        if (!Directory.Exists(workspace))
        {
            throw new DirectoryNotFoundException($"Workspace directory '{workspace}' does not exist.");
        }

        WorkOrder? workOrder = null;
        var session = new InteractiveChatSession(
            AnsiConsole.Console, runtime.WorkflowResultDirectory, TimeProvider.System);
        var exitCode = await session.RunAsync((message, onUpdate, token) =>
        {
            if (workOrder is not null)
            {
                return runtime.ContinueAsync(workOrder.Id, message, onUpdate, token);
            }

            var now = TimeProvider.System.GetUtcNow();
            workOrder = new WorkOrder(Guid.NewGuid(), message, workspace, WorkOrderStatus.NotStarted, now, now);
            return runtime.StartAsync(workOrder, onUpdate, token);
        }, runtime.ClearHistory, cancellationToken);

        if (workOrder is not null)
        {
            Console.WriteLine($"Work order {workOrder.Id:D}");
        }

        return exitCode;
    }

    private static Task<int> NewWorkOrderAsync(
        SWFactoryRuntime runtime, CommandLineOptions options, CancellationToken cancellationToken)
    {
        var now = TimeProvider.System.GetUtcNow();
        var workOrder = new WorkOrder(Guid.NewGuid(), options.Value,
            Path.GetFullPath(options.Workspace!), WorkOrderStatus.NotStarted, now, now);
        return RunWorkOrderAsync(runtime, workOrder.Id, workOrder.Description,
            token => runtime.StartAsync(workOrder, token),
            (onUpdate, token) => runtime.StartAsync(workOrder, onUpdate, token), cancellationToken);
    }

    private static Task<int> ContinueWorkOrderAsync(
        SWFactoryRuntime runtime, CommandLineOptions options, CancellationToken cancellationToken)
    {
        var workOrderId = Guid.Parse(options.Value);
        Console.WriteLine("Continuing with a new workflow execution; previous conversation history is not restored.");
        return RunWorkOrderAsync(runtime, workOrderId, options.Message ?? "Continue work on this work order.",
            token => runtime.ContinueAsync(workOrderId, options.Message, token),
            (onUpdate, token) => runtime.ContinueAsync(workOrderId, options.Message, onUpdate, token), cancellationToken);
    }

    private static async Task<int> ShowWorkOrderAsync(
        SWFactoryRuntime runtime, Guid workOrderId, CancellationToken cancellationToken)
    {
        var details = await runtime.GetWorkOrderAsync(workOrderId, cancellationToken);
        if (details is null)
        {
            Console.Error.WriteLine($"Work order {workOrderId:D} not found.");
            return 1;
        }

        var workOrder = details.WorkOrder;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            workOrder.Id,
            workOrder.Description,
            workOrder.Workspace,
            workOrder.Status,
            workOrder.CreatedAt,
            workOrder.UpdatedAt,
            workOrder.WorkflowRunIds,
            details.WorkflowRuns,
            details.MissingWorkflowRunIds
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        }));
        return 0;
    }

    private static Task<int> RunWorkOrderAsync(SWFactoryRuntime runtime, Guid workOrderId, string initialRequest,
        Func<CancellationToken, IAsyncEnumerable<AgUIEvent>> initialRun,
        Func<Action<AgUIEvent>, CancellationToken, Task> initialExecution, CancellationToken cancellationToken)
    {
        Console.WriteLine($"Work order {workOrderId:D}");
        if (!CanRunInteractive())
        {
            var renderer = new AgUIConsoleRenderer(
                AnsiConsole.Console, runtime.WorkflowResultDirectory, TimeProvider.System);
            return renderer.RunAsync(initialRun(cancellationToken), interactive: false);
        }

        var session = new InteractiveChatSession(
            AnsiConsole.Console, runtime.WorkflowResultDirectory, TimeProvider.System);
        var first = true;
        return session.RunAsync((message, onUpdate, token) =>
        {
            if (!first)
            {
                return runtime.ContinueAsync(workOrderId, message, onUpdate, token);
            }

            first = false;
            return initialExecution(onUpdate, token);
        }, runtime.ClearHistory, cancellationToken, initialRequest);
    }

    private static bool CanRunInteractive() =>
        !Console.IsInputRedirected && !Console.IsOutputRedirected &&
        AnsiConsole.Profile.Capabilities.Interactive && AnsiConsole.Profile.Width >= 45 &&
        AnsiConsole.Profile.Height >= 14;
}
