using System.Text.Json;
using Spectre.Console;
using SWFactory.CLI.Rendering;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.CLI.Tests;

public class ConsoleWriterTests
{
    [Fact]
    public void Planning_and_clarification_are_readable_in_plain_output_without_result_JSON()
    {
        var workflowRunId = Guid.NewGuid().ToString();
        var result = JsonSerializer.SerializeToElement(new { id = workflowRunId, status = "NeedsInput", question = "Which project?" });
        var text = WriteEvents(new AgUIRunStarted(workflowRunId, workflowRunId),
            new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
            {
                phase = "Clarify",
                message = "Which project?"
            })),
            new AgUICustomEvent("swfactory.result", result),
            new AgUIRunFinished(workflowRunId, workflowRunId, new AgUIRunOutcome("cancelled")));

        Assert.Contains("Which project?", text);
        Assert.Contains("NeedsInput", text);
        Assert.DoesNotContain("\"question\"", text);
    }

    [Theory]
    [InlineData("Selecting agents")]
    [InlineData("Orchestrating")]
    public void Plain_output_streams_pre_call_phases_even_when_the_dashboard_omits_them(string phase)
    {
        var text = WriteEvents(new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
        {
            phase = phase + "\0",
            message = "[literal]\tEvaluating\r\ncurrent evidence."
        })));

        Assert.Contains($"\n[{phase}] [literal]    Evaluating\ncurrent evidence.\n", text);
        Assert.DoesNotContain('\0', text);
    }

    [Fact]
    public void Redirected_output_is_plain_conversation_and_a_summary_not_result_JSON()
    {
        var workflowRunId = Guid.NewGuid();
        var result = JsonSerializer.SerializeToElement(new { id = workflowRunId, status = "Completed", privateResult = "FULL_RESULT_DATA" });
        var text = WriteEvents(
            new AgUIRunStarted("thread", workflowRunId.ToString()),
            Step(false),
            new AgUIStepStarted("1: implement"),
            new AgUITextMessageStart("developer", "Implementer"),
            new AgUITextMessageContent("developer", "Hello\0"),
            new AgUITextMessageContent("developer", ", World!\r\n[brackets stay literal]\tOK"),
            new AgUITextMessageEnd("developer"),
            Step(true),
            new AgUITextMessageStart("review", "QualityGate"),
            new AgUITextMessageContent("review", """{"approved":true,"feedback":"Looks sound."}"""),
            new AgUITextMessageEnd("review"),
            new AgUIRunFinished("thread", workflowRunId.ToString(), new AgUIRunOutcome("success")) { Result = result });

        Assert.Contains("Hello, World!", text);
        Assert.Contains("[brackets stay literal]", text);
        Assert.Contains("\n[brackets stay literal]    OK", text);
        Assert.Contains("Approved", text);
        Assert.Contains("Looks sound.", text);
        Assert.Contains("Completed", text);
        Assert.DoesNotContain("Saved result:", text);
        Assert.DoesNotContain($"{workflowRunId:D}.json", text);
        Assert.DoesNotContain("\"approved\"", text);
        Assert.DoesNotContain("FULL_RESULT_DATA", text);
        Assert.DoesNotContain('\u001b', text);
        Assert.DoesNotContain('\0', text);
        Assert.DoesNotContain('\r', text);
        Assert.DoesNotContain('\t', text);
    }

    [Fact]
    public void Cancelled_review_does_not_dump_partial_JSON_or_report_success()
    {
        var text = WriteEvents(Step(true), new AgUITextMessageStart("review", "QualityGate"),
            new AgUITextMessageContent("review", """{"approved":"""),
            new AgUIRunError("Workflow cancelled.", "CANCELLED"));

        Assert.Contains("Cancelled", text);
        Assert.DoesNotContain("\"approved\"", text);
        Assert.DoesNotContain("Completed", text);
    }

    private static string WriteEvents(params AgUIEvent[] events)
    {
        using var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors
        });
        var state = new ConsoleState(Environment.CurrentDirectory, TimeProvider.System);
        var writer = new ConsoleWriter(console);
        foreach (var update in events)
        {
            state.Apply(update);
            writer.DisplayEvent(update, state);
        }
        if (state.Terminal)
        {
            writer.WriteSummary(state);
        }
        return output.ToString();
    }

    private static AgUICustomEvent Step(bool isReview) => new("swfactory.step",
        JsonSerializer.SerializeToElement(new { turn = 1, maxTurns = 6, isReview, agentId = "Implementer" }));
}
