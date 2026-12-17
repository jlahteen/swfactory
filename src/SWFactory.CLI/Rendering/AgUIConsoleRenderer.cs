using Spectre.Console;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.CLI.Rendering;

public sealed class AgUIConsoleRenderer(IAnsiConsole console, string resultDirectory, TimeProvider clock)
{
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
