using System.Threading.Channels;
using Spectre.Console;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.CLI.Rendering;

public sealed class ConsoleRenderer(
    IAnsiConsole console, string resultDirectory, TimeProvider clock, bool interactive = true) : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly ChatMessageEditor editor = new();
    private readonly Channel<string> requests = Channel.CreateUnbounded<string>();
    private readonly CancellationTokenSource shutdown = new();
    private readonly PlainConsoleRenderer plain = new(console);
    private AgUIConsoleState state = new(resultDirectory, clock);
    private Task rendering = Task.CompletedTask;
    private Func<bool>? cancelWorkOrder;
    private Action? resetContext;
    private bool busy;
    private int interruptRequested;
    private bool setup;

    public bool IsInteractive => interactive;
    public bool IsBusy { get { lock (gate) { return busy; } } }
    public int ExitCode { get { lock (gate) { return state.ExitCode; } } }

    public void Setup(Func<bool> cancel, Action reset)
    {
        ArgumentNullException.ThrowIfNull(cancel);
        ArgumentNullException.ThrowIfNull(reset);
        if (setup)
        {
            throw new InvalidOperationException("The console renderer is already set up.");
        }

        setup = true;
        cancelWorkOrder = cancel;
        resetContext = reset;
        if (interactive)
        {
            if (!console.Profile.Capabilities.Interactive || console.Profile.Height < 14 || console.Profile.Width < 45)
            {
                throw new InvalidOperationException("Interactive mode requires a terminal of at least 45 columns by 14 rows.");
            }

            rendering = RenderAsync();
            if (rendering.IsCompleted)
            {
                rendering.GetAwaiter().GetResult();
            }
        }
    }

    public async Task<string?> ReadRequestAsync(CancellationToken cancellationToken = default)
    {
        if (!setup || !interactive)
        {
            throw new InvalidOperationException("Interactive console input has not been set up.");
        }

        return await requests.Reader.WaitToReadAsync(cancellationToken)
            ? await requests.Reader.ReadAsync(cancellationToken) : null;
    }

    public void BeginWorkOrder(string request)
    {
        lock (gate)
        {
            state = state.StartNextRun(request);
            editor.ClearNotice();
            busy = true;
        }
    }

    public void DisplayEvent(AgUIEvent update)
    {
        lock (gate)
        {
            state.Apply(update);
            if (!interactive)
            {
                plain.DisplayEvent(update, state);
            }
        }
    }

    public void CompleteWorkOrder()
    {
        lock (gate)
        {
            if (!state.Terminal)
            {
                throw new InvalidOperationException("The AG-UI stream ended without a terminal event.");
            }

            busy = false;
            editor.ClearNotice();
            if (!interactive)
            {
                plain.WriteSummary(state);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        shutdown.Cancel();
        try
        {
            await rendering;
        }
        finally
        {
            requests.Writer.TryComplete();
            shutdown.Dispose();
        }
    }

    private async Task RenderAsync()
    {
        var alternateScreen = console.Profile.Capabilities.Ansi;
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            Interlocked.Exchange(ref interruptRequested, 1);
        };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            if (alternateScreen)
            {
                console.Profile.Out.Writer.Write("\u001b[?1049h");
                console.Profile.Out.Writer.Flush();
            }

            await console.Live(BuildView()).AutoClear(true).StartAsync(async context =>
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
                while (!shutdown.IsCancellationRequested)
                {
                    await timer.WaitForNextTickAsync();
                    if (shutdown.IsCancellationRequested)
                    {
                        break;
                    }
                    lock (gate)
                    {
                        ReadKeys();
                        context.UpdateTarget(BuildView());
                        context.Refresh();
                    }
                }

                lock (gate)
                {
                    context.UpdateTarget(BuildView());
                    context.Refresh();
                }
            });
        }
        catch (Exception error)
        {
            requests.Writer.TryComplete(error);
            cancelWorkOrder!();
            throw;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            if (alternateScreen)
            {
                console.Profile.Out.Writer.Write("\u001b[?1049l");
                console.Profile.Out.Writer.Flush();
            }
        }
    }

    private Spectre.Console.Rendering.IRenderable BuildView() =>
        AgUIConsoleView.Build(state, console.Profile.Width, console.Profile.Height,
            editor, busy, console.Profile.Capabilities.Unicode);

    private void ReadKeys()
    {
        if (requests.Reader.Completion.IsCompleted)
        {
            return;
        }

        if (Interlocked.Exchange(ref interruptRequested, 0) != 0)
        {
            CancelOrExit();
            return;
        }

        for (var count = 0; count < 64 && console.Input.IsKeyAvailable(); count++)
        {
            var key = console.Input.ReadKey(intercept: true);
            if (key is null)
            {
                cancelWorkOrder!();
                requests.Writer.TryComplete();
                return;
            }

            if (key.Value.Key == ConsoleKey.C && key.Value.Modifiers.HasFlag(ConsoleModifiers.Control))
            {
                CancelOrExit();
                return;
            }

            var request = editor.HandleKey(key.Value, busy);
            if (request is null)
            {
                continue;
            }

            if (request.Equals("/exit", StringComparison.OrdinalIgnoreCase))
            {
                requests.Writer.TryComplete();
                return;
            }

            if (request.Equals("/clear", StringComparison.OrdinalIgnoreCase))
            {
                resetContext!();
                state = new AgUIConsoleState(resultDirectory, clock);
                editor.SetNotice("History cleared; files unchanged.");
                continue;
            }

            busy = true;
            if (!requests.Writer.TryWrite(request))
            {
                throw new InvalidOperationException("Console input is already closed.");
            }
            return;
        }
    }

    private void CancelOrExit()
    {
        if (cancelWorkOrder!())
        {
            editor.SetNotice("Cancelling... Files already written are not rolled back.");
        }
        else
        {
            requests.Writer.TryComplete();
        }
    }
}
