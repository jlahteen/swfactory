using Spectre.Console;
using SWFactory.CLI.Rendering;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.CLI.Interaction;

public sealed class InteractiveChatSession(IAnsiConsole console, string resultDirectory, TimeProvider clock)
{
    public async Task<int> RunAsync(
        Func<string, Action<AgUIEvent>, CancellationToken, Task> run,
        Action clearHistory,
        CancellationToken cancellationToken = default,
        string? initialRequest = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(clearHistory);
        if (!console.Profile.Capabilities.Interactive || console.Profile.Height < 14 || console.Profile.Width < 45)
        {
            throw new InvalidOperationException("Interactive mode requires a terminal of at least 45 columns by 14 rows.");
        }

        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sessionToken = sessionCancellation.Token;
        var state = new AgUIConsoleState(resultDirectory, clock, console.Profile.Capabilities.Unicode);
        var stateLock = new object();
        var editor = new ChatMessageEditor();
        var interruptRequested = 0;
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            Interlocked.Exchange(ref interruptRequested, 1);
        };
        var alternateScreen = console.Profile.Capabilities.Ansi;
        Console.CancelKeyPress += cancelHandler;
        try
        {
            if (alternateScreen)
            {
                console.Profile.Out.Writer.Write("\u001b[?1049h");
                console.Profile.Out.Writer.Flush();
            }

            await console.Live(state.BuildView(console.Profile.Width, console.Profile.Height, editor))
                .AutoClear(true)
                .StartAsync(async context =>
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
                    CancellationTokenSource? runCancellation = null;
                    Task? activeRun = null;
                    var quit = false;

                    void StartRun(string request)
                    {
                        runCancellation = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                        state = state.StartNextRun(request);
                        activeRun = run(request, update =>
                        {
                            lock (stateLock)
                            {
                                state.Apply(update);
                            }
                        }, runCancellation.Token);
                    }

                    bool CancelOrExit()
                    {
                        if (activeRun is null)
                        {
                            return true;
                        }

                        runCancellation!.Cancel();
                        editor.SetNotice("Cancelling... Files already written are not rolled back.");
                        return false;
                    }

                    bool ReadAvailableKeys()
                    {
                        if (Interlocked.Exchange(ref interruptRequested, 0) != 0)
                        {
                            return CancelOrExit();
                        }

                        for (var count = 0; count < 64 && !sessionToken.IsCancellationRequested &&
                            console.Input.IsKeyAvailable(); count++)
                        {
                            var key = console.Input.ReadKey(intercept: true);
                            if (key is null)
                            {
                                if (activeRun is null)
                                {
                                    return true;
                                }

                                sessionCancellation.Cancel();
                                return false;
                            }

                            if (key.Value.Key == ConsoleKey.C &&
                                key.Value.Modifiers.HasFlag(ConsoleModifiers.Control))
                            {
                                return CancelOrExit();
                            }

                            var request = editor.HandleKey(key.Value, busy: activeRun is not null);
                            if (request is null)
                            {
                                continue;
                            }

                            if (request.Equals("/exit", StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }

                            if (request.Equals("/clear", StringComparison.OrdinalIgnoreCase))
                            {
                                clearHistory();
                                state = new AgUIConsoleState(resultDirectory, clock, console.Profile.Capabilities.Unicode);
                                editor.SetNotice("History cleared; files unchanged.");
                                continue;
                            }

                            StartRun(request);
                            return false;
                        }

                        return false;
                    }

                    async Task FinishCompletedRunAsync()
                    {
                        if (activeRun is not { IsCompleted: true })
                        {
                            return;
                        }

                        try
                        {
                            await activeRun;
                        }
                        catch (OperationCanceledException) when (runCancellation!.IsCancellationRequested)
                        {
                            if (!state.Terminal)
                            {
                                state.Apply(new AgUIRunError(
                                    "Workflow cancelled. Files already written are not rolled back.", "CANCELLED"));
                            }
                        }

                        if (!state.Terminal)
                        {
                            throw new InvalidOperationException("The AG-UI stream ended without a terminal event.");
                        }

                        runCancellation!.Dispose();
                        runCancellation = null;
                        activeRun = null;
                        editor.ClearNotice();
                    }

                    void Refresh()
                    {
                        lock (stateLock)
                        {
                            context.UpdateTarget(state.BuildView(console.Profile.Width, console.Profile.Height,
                                editor, busy: activeRun is not null));
                        }

                        context.Refresh();
                    }

                    try
                    {
                        if (initialRequest is not null)
                        {
                            StartRun(initialRequest);
                        }

                        while (!quit && (!sessionToken.IsCancellationRequested || activeRun is not null))
                        {
                            await timer.WaitForNextTickAsync();
                            await FinishCompletedRunAsync();
                            quit = ReadAvailableKeys();
                            Refresh();
                        }
                    }
                    finally
                    {
                        try
                        {
                            if (runCancellation is not null)
                            {
                                runCancellation.Cancel();
                                if (activeRun is not null)
                                {
                                    try
                                    {
                                        await activeRun;
                                    }
                                    catch (OperationCanceledException) when (runCancellation.IsCancellationRequested)
                                    {
                                    }
                                }
                            }
                        }
                        finally
                        {
                            runCancellation?.Dispose();
                        }
                    }

                    Refresh();
                });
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

        return sessionToken.IsCancellationRequested ? 130 : state.ExitCode;
    }
}
