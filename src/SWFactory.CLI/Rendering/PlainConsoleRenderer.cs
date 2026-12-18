using Spectre.Console;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.CLI.Rendering;

internal sealed class PlainConsoleRenderer(IAnsiConsole console)
{
    public void WriteSummary(AgUIConsoleState state) => Write($"\n{state.Summary()}\n");

    private void Write(string text)
    {
        console.Profile.Out.Writer.Write(ConsoleText.Clean(text));
        console.Profile.Out.Writer.Flush();
    }

    public void DisplayEvent(AgUIEvent update, AgUIConsoleState state)
    {
        switch (update)
        {
            case AgUICustomEvent { Name: "swfactory.phase" }:
                Write($"\n[{state.Status}] {state.PhaseMessage}\n");
                break;
            case AgUIRunStarted:
                Write($"Run {state.WorkflowRunId}\n");
                break;
            case AgUIStepStarted:
                Write($"\n[{state.Step}]\n");
                break;
            case AgUITextMessageStart:
                Write($"{state.Agent}:\n");
                break;
            case AgUITextMessageContent content when !state.Messages[^1].IsStructured:
                Write(content.Delta);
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
