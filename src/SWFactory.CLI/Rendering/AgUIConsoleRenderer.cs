using Spectre.Console;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.CLI.Rendering;

public sealed class AgUIConsoleRenderer(IAnsiConsole console, string resultDirectory, TimeProvider clock)
{
    public async Task<int> RunInteractiveAsync(
        Func<string, CancellationToken, IAsyncEnumerable<AgUIEvent>> run,
        Action clearHistory,
        CancellationToken cancellationToken = default,
        string? initialRequest = null)
    {
        if (!console.Profile.Capabilities.Interactive || console.Profile.Height < 14 || console.Profile.Width < 45)
        {
            throw new InvalidOperationException("Interactive mode requires a terminal of at least 45 columns by 14 rows.");
        }

        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sessionToken = sessionCancellation.Token;
        var state = new AgUIConsoleState(resultDirectory, clock, console.Profile.Capabilities.Unicode);
        var prompt = new ChatMessageEditor();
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

            await console.Live(state.BuildView(console.Profile.Width, console.Profile.Height, prompt))
            .AutoClear(true)
            .StartAsync(async context =>
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
                CancellationTokenSource? runCancellation = null;
                IAsyncEnumerator<AgUIEvent>? events = null;
                Task<bool>? next = null;
                var tick = timer.WaitForNextTickAsync().AsTask();
                var quit = false;

                void StartRun(string request)
                {
                    runCancellation = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                    state = state.StartNextRun(request);
                    events = run(request, runCancellation.Token).GetAsyncEnumerator(runCancellation.Token);
                    next = events.MoveNextAsync().AsTask();
                }

                bool CancelOrExit()
                {
                    if (next is null)
                    {
                        return true;
                    }

                    runCancellation!.Cancel();
                    prompt.SetNotice("Cancelling... Files already written are not rolled back.");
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
                            if (next is null)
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

                        var request = prompt.HandleKey(key.Value, busy: next is not null);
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
                            prompt.SetNotice("History cleared; files unchanged.");
                            continue;
                        }

                        StartRun(request);
                    }

                    return false;
                }

                async Task AdvancePendingRunAsync()
                {
                    bool hasNext;
                    try
                    {
                        hasNext = await next!;
                    }
                    catch (OperationCanceledException) when (runCancellation!.IsCancellationRequested)
                    {
                        if (!state.Terminal)
                        {
                            state.Apply(new AgUIRunError(
                                "Workflow cancelled. Files already written are not rolled back.", "CANCELLED"));
                        }

                        hasNext = false;
                    }

                    if (hasNext)
                    {
                        state.Apply(events!.Current);
                        next = events.MoveNextAsync().AsTask();
                        return;
                    }

                    if (!state.Terminal)
                    {
                        throw new InvalidOperationException("The AG-UI stream ended without a terminal event.");
                    }

                    await events!.DisposeAsync();
                    events = null;
                    next = null;
                    runCancellation!.Dispose();
                    runCancellation = null;
                    prompt.ClearNotice();
                }

                try
                {
                    if (initialRequest is not null)
                    {
                        StartRun(initialRequest);
                    }

                    while (!quit && (!sessionToken.IsCancellationRequested || next is not null))
                    {
                        if (next is null)
                        {
                            await tick;
                        }
                        else
                        {
                            await Task.WhenAny(next, tick);
                        }

                        if (tick.IsCompleted)
                        {
                            await tick;
                            quit = ReadAvailableKeys();
                            context.UpdateTarget(state.BuildView(console.Profile.Width, console.Profile.Height,
                                prompt, busy: next is not null));
                            context.Refresh();
                            tick = timer.WaitForNextTickAsync().AsTask();
                        }
                        else if (next is not null)
                        {
                            await AdvancePendingRunAsync();
                        }
                    }
                }
                finally
                {
                    try
                    {
                        if (events is not null)
                        {
                            runCancellation!.Cancel();
                            try
                            {
                                if (next is { IsCompleted: false })
                                {
                                    await next;
                                }
                            }
                            catch (OperationCanceledException) when (runCancellation.IsCancellationRequested)
                            {
                            }
                            finally
                            {
                                await events.DisposeAsync();
                            }
                        }
                    }
                    finally
                    {
                        runCancellation?.Dispose();
                    }
                }

                context.UpdateTarget(state.BuildView(console.Profile.Width, console.Profile.Height, prompt));
                context.Refresh();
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

    public async Task<int> RunAsync(IAsyncEnumerable<AgUIEvent> updates, bool interactive)
    {
        var state = new AgUIConsoleState(resultDirectory, clock, console.Profile.Capabilities.Unicode);
        if (!interactive || console.Profile.Height < 14 || console.Profile.Width < 45)
        {
            await foreach (var update in updates)
            {
                state.Apply(update);
                WritePlain(update, state);
            }
        }
        else
        {
            await console.Live(state.BuildView(console.Profile.Width, console.Profile.Height))
                .AutoClear(false)
                .StartAsync(async context =>
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
                    await using var events = updates.GetAsyncEnumerator();
                    var next = events.MoveNextAsync().AsTask();
                    var tick = timer.WaitForNextTickAsync().AsTask();
                    while (true)
                    {
                        var ready = await Task.WhenAny(next, tick);
                        if (ready != next)
                        {
                            await tick;
                            context.UpdateTarget(state.BuildView(console.Profile.Width, console.Profile.Height));
                            context.Refresh();
                            tick = timer.WaitForNextTickAsync().AsTask();
                            continue;
                        }

                        if (!await next)
                        {
                            break;
                        }

                        state.Apply(events.Current);
                        next = events.MoveNextAsync().AsTask();
                    }

                    context.UpdateTarget(state.BuildView(console.Profile.Width, console.Profile.Height));
                    context.Refresh();
                });
        }

        if (!state.Terminal)
        {
            throw new InvalidOperationException("The AG-UI stream ended without a terminal event.");
        }

        Write($"\n{state.Summary()}\n");
        return state.ExitCode;
    }

    private void Write(string text)
    {
        console.Profile.Out.Writer.Write(AgUIConsoleState.Clean(text));
        console.Profile.Out.Writer.Flush();
    }

    private void WritePlain(AgUIEvent update, AgUIConsoleState state)
    {
        switch (update)
        {
            case AgUICustomEvent { Name: "swfactory.phase" } phase:
                Write($"\n[{AgUIConsoleState.Clean(phase.Value.GetProperty("phase").GetString() ?? "")}] " +
                    $"{AgUIConsoleState.Clean(phase.Value.GetProperty("message").GetString() ?? "")}\n");
                break;
            case AgUIRunStarted:
                Write($"Run {state.RunId}\n");
                break;
            case AgUIStepStarted:
                Write($"\n[{AgUIConsoleState.Clean(state.Step)}]\n");
                break;
            case AgUITextMessageStart:
                Write($"{AgUIConsoleState.Clean(state.Agent)}:\n");
                break;
            case AgUITextMessageContent content when !state.Messages[^1].IsStructured:
                Write(AgUIConsoleState.Clean(content.Delta));
                break;
            case AgUITextMessageEnd:
                if (state.Messages[^1].IsStructured)
                {
                    Write(state.Messages[^1].DisplayText);
                }

                Write(Environment.NewLine);
                break;
        }
    }
}
