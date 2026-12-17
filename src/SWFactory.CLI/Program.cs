using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Spectre.Console;
using SWFactory.CLI.Rendering;
using SWFactory.Domain;
using SWFactory.Domain.WorkOrders;
using SWFactory.Infrastructure.AgUI.Events;
using SWFactory.Infrastructure.Composition;

namespace SWFactory.CLI;

public static class Program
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
                "interactive" or "--new-workorder" or "--continue-workorder" =>
                    await RunWorkOrderAsync(new SWFactoryClient(runtime),
                        new ConsoleRenderer(AnsiConsole.Console, runtime.WorkflowResultDirectory,
                            TimeProvider.System, interactiveSession), options, cancellation.Token),
                "--show-workorder" => await ShowWorkOrderAsync(runtime, Guid.Parse(options.Value), cancellation.Token),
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

    public static async Task<int> RunWorkOrderAsync(
        SWFactoryClient client, ConsoleRenderer renderer, CommandLineOptions options,
        CancellationToken cancellationToken = default)
    {
        Guid? workOrderId = options.Command == "--continue-workorder" ? Guid.Parse(options.Value) : null;
        int exitCode;
        await using (renderer)
        await using (client)
        {
            if (options.Command == "interactive" && !renderer.IsInteractive)
            {
                throw new InvalidOperationException(
                    "Empty start requires terminal input/output and at least 45 columns by 14 rows. " +
                    "Use --new-workorder with --workspace for one-shot execution.");
            }

            var workspace = workOrderId is null ? Path.GetFullPath(options.Workspace ?? Environment.CurrentDirectory) : null;
            if (workspace is not null && !Directory.Exists(workspace))
            {
                throw new DirectoryNotFoundException($"Workspace directory '{workspace}' does not exist.");
            }

            var request = options.Command switch
            {
                "interactive" => null,
                "--new-workorder" => options.Value,
                _ => options.Message ?? "Continue work on this work order."
            };
            if (workOrderId is not null)
            {
                Console.WriteLine("Continuing with a new workflow execution; previous conversation history is not restored.");
            }

            renderer.Setup(client.Cancel, client.ResetContext);
            try
            {
                while (request is not null || renderer.IsInteractive)
                {
                    request ??= await renderer.ReadRequestAsync(cancellationToken);
                    if (request is null)
                    {
                        break;
                    }

                    renderer.BeginWorkOrder(request);
                    IAsyncEnumerable<AgUIEvent> events;
                    if (workOrderId is { } existingId)
                    {
                        events = client.ContinueWorkOrderAsync(existingId, request, cancellationToken);
                    }
                    else
                    {
                        var workOrder = WorkOrder.Create(request, workspace!);
                        workOrderId = workOrder.Id;
                        events = client.SubmitWorkOrderAsync(workOrder, cancellationToken);
                    }

                    await foreach (var update in events)
                    {
                        renderer.DisplayEvent(update);
                    }
                    renderer.CompleteWorkOrder();
                    request = null;
                }
            }
            catch (OperationCanceledException error) when (
                cancellationToken.IsCancellationRequested && error.CancellationToken == cancellationToken)
            {
            }
            exitCode = cancellationToken.IsCancellationRequested ? 130 : renderer.ExitCode;
        }

        if (workOrderId is { } id)
        {
            Console.WriteLine($"Work order {id:D}");
        }

        return exitCode;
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

    private static bool CanRunInteractive() =>
        !Console.IsInputRedirected && !Console.IsOutputRedirected &&
        AnsiConsole.Profile.Capabilities.Interactive && AnsiConsole.Profile.Width >= 45 &&
        AnsiConsole.Profile.Height >= 14;
}
