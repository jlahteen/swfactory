using System.Text.Json;
using Spectre.Console;
using SWFactory.CLI.Rendering;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.CLI.Tests;

public class ConsoleDashboardTests
{
    [Fact]
    public void Saved_result_paths_are_not_shown_after_completion_or_in_follow_up_history()
    {
        var state = new ConsoleState(Environment.CurrentDirectory, new Clock());
        var workflowRunId = Guid.NewGuid();
        state.Apply(new AgUIRunFinished("thread", workflowRunId.ToString(), new AgUIRunOutcome("success"))
        {
            Result = JsonSerializer.SerializeToElement(new { id = workflowRunId, status = "Completed" })
        });

        foreach (var current in new[] { state, state.StartNextRun("Now add tests") })
        {
            using var output = new StringWriter();
            CreateConsole(output).Write(ConsoleDashboard.Build(current, 100, 24));

            Assert.DoesNotContain("Saved result:", output.ToString());
            Assert.DoesNotContain(".json", output.ToString());
        }

    }

    [Theory]
    [InlineData("Orchestrating", "Orchestrating...")]
    [InlineData("Discuss", "Discussing...")]
    [InlineData("Selecting agents", "Selecting agents...")]
    [InlineData("Streaming response", "Streaming response...")]
    [InlineData("Working...", "Working...")]
    [InlineData("Completed", "Completed")]
    public void Footer_adds_ellipsis_to_in_progress_statuses_without_duplicating_it(string status, string expected)
    {
        var state = new ConsoleState(Environment.CurrentDirectory, new Clock());
        state.Apply(new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
        {
            phase = status,
            message = "Status update"
        })));
        using var output = new StringWriter();

        CreateConsole(output).Write(ConsoleDashboard.Build(state, 80, 24));

        var lines = output.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var footerStart = lines.Length - 4;
        Assert.Equal($"{expected} {Spinner.Known.Line.Frames[0]}", lines[footerStart + 2].Trim('│', ' '));
        Assert.Equal(status, state.Status);
    }

    [Fact]
    public void Status_spinner_uses_ASCII_animates_while_active_and_disappears_when_idle_or_finished()
    {
        var clock = new Clock();
        var spinner = Spinner.Known.Line;
        Assert.All(spinner.Frames, frame => Assert.All(frame, character => Assert.True(char.IsAscii(character))));
        var state = new ConsoleState(Environment.CurrentDirectory, clock);
        state.Apply(new AgUIRunStarted("thread", Guid.NewGuid().ToString()));
        Assert.Contains($"Designing workflow... {spinner.Frames[0]}", RenderStatus());

        clock.Advance(spinner.Interval);
        Assert.Contains($"Designing workflow... {spinner.Frames[1]}", RenderStatus());

        state.Apply(new AgUIRunError("Stopped", "CANCELLED"));
        Assert.Equal("Cancelled", RenderStatus());
        state = state.StartNextRun("Follow up");
        Assert.Equal("Ready", RenderStatus());
        state.Apply(new AgUIRunStarted("thread", Guid.NewGuid().ToString()));
        Assert.Equal($"Designing workflow... {spinner.Frames[0]}", RenderStatus());

        string RenderStatus()
        {
            using var output = new StringWriter();
            CreateConsole(output).Write(ConsoleDashboard.Build(state, 80, 24));
            var lines = output.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
            var footerStart = lines.Length - 4;
            return lines[footerStart + 2].Trim('│', ' ');
        }
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(45, 14)]
    public void Streams_conversation_above_a_fixed_status_footer_in_a_bounded_view(int width, int height)
    {
        var clock = new Clock();
        var state = new ConsoleState(Environment.CurrentDirectory, clock);
        state.Apply(new AgUIRunStarted("thread", Guid.NewGuid().ToString()));
        state.Apply(Step(false));
        state.Apply(new AgUITextMessageStart("message", "Implementer"));
        state.Apply(new AgUITextMessageContent("message",
            string.Join("\n", Enumerable.Range(1, 200).Select(index => $"Line {index} [not markup]"))));
        clock.Advance(TimeSpan.FromSeconds(42));
        using var output = new StringWriter();
        var console = CreateConsole(output, width, height);

        console.Write(ConsoleDashboard.Build(state, width, height));

        var rendered = output.ToString();
        var header = rendered.Split('\n')[0];
        Assert.Equal("SWFactory", header.Trim());
        Assert.Equal((width - "SWFactory".Length) / 2, header.IndexOf("SWFactory", StringComparison.Ordinal));
        Assert.DoesNotContain("Conversation", rendered.Split('\n')[1]);
        Assert.DoesNotContain("AGENT STREAM", rendered);
        Assert.DoesNotContain(state.WorkflowRunId, rendered);
        Assert.Contains("SWFactory", rendered);
        Assert.Contains("00:00:42", rendered);
        Assert.Contains("Elapsed 00:00:42  Turns 1  Agent", rendered);
        Assert.DoesNotContain("1 / 6", rendered);
        Assert.DoesNotContain("Tokens", rendered);
        Assert.DoesNotContain("Quiet", rendered);
        var lines = rendered.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var footerStart = lines.Length - 4;
        Assert.Equal(4, lines.Length - footerStart);
        Assert.Contains(width >= 80 ? "Implementer" : "Imple...", lines[footerStart + 1]);
        Assert.Contains("Streaming response", lines[footerStart + 2]);
        Assert.All(lines, line => Assert.True(line.Length <= width));
        Assert.Contains("Line 200 [not markup]", rendered);
        Assert.DoesNotContain("Line 1 [", rendered);
        Assert.True(rendered.IndexOf("Line 200", StringComparison.Ordinal) <
            rendered.LastIndexOf("Elapsed", StringComparison.Ordinal));
        Assert.True(rendered.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Length <= height);
    }

    [Fact]
    public void Dashboard_uses_color_and_does_not_interpret_agent_text_as_markup()
    {
        var state = new ConsoleState(Environment.CurrentDirectory, new Clock());
        state.Apply(Step(false));
        state.Apply(new AgUITextMessageStart("message", "[red]Implementer[/]"));
        state.Apply(new AgUITextMessageContent("message", "[green]literal content[/]"));
        using var output = new StringWriter();
        var console = CreateConsole(output, ansi: true);

        console.Write(ConsoleDashboard.Build(state, 80, 24));

        var rendered = output.ToString();
        Assert.Matches("\u001b\\[[0-9;]*(?:3[0-7]|38;[0-9;]+)m", rendered);
        Assert.Matches("\u001b\\[[0-9;]*(?:4[0-7]|48;[0-9;]+)m", rendered.Split('\n')[0]);
        Assert.Contains("[red]Implementer[/]", rendered);
        Assert.Contains("[green]literal content[/]", rendered);
    }

    [Theory]
    [InlineData(80, 24, 4)]
    [InlineData(45, 14, 4)]
    public void Prompt_is_between_conversation_and_a_compact_footer(int width, int height, int footerHeight)
    {
        var state = new ConsoleState(Environment.CurrentDirectory, new Clock());
        state.Apply(Step(false));
        state.Apply(new AgUITextMessageStart("message", "Implementer"));
        state.Apply(new AgUITextMessageContent("message",
            string.Join("\n", Enumerable.Range(1, 200).Select(index => $"Line {index}"))));
        var prompt = new ChatMessageEditor();
        foreach (var character in new string('x', 100) + "[draft]")
        {
            prompt.HandleKey(new ConsoleKeyInfo(character, ConsoleKey.A, false, false, false), busy: false);
        }

        using var output = new StringWriter();
        CreateConsole(output, width, height).Write(ConsoleDashboard.Build(state, width, height, prompt));

        var text = output.ToString();
        var lines = text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Contains("Line 200", text);
        Assert.Contains("[draft]", text);
        Assert.True(text.IndexOf("Line 200", StringComparison.Ordinal) < text.IndexOf("[draft]", StringComparison.Ordinal));
        Assert.True(text.IndexOf("[draft]", StringComparison.Ordinal) < text.LastIndexOf("Elapsed", StringComparison.Ordinal));
        Assert.True(lines.Length <= height);
        var footerStart = lines.Length - footerHeight;
        var promptStart = footerStart - 6;
        Assert.Contains("╭", lines[promptStart]);
        Assert.Contains("╰", lines[footerStart - 1]);
        Assert.Contains("Enter: Send", lines[footerStart - 2]);
        Assert.StartsWith("│", lines[footerStart - 2]);
        Assert.Equal(footerHeight, lines.Length - footerStart);
    }

    [Theory]
    [InlineData(80, 24, true)]
    [InlineData(80, 24, false)]
    [InlineData(45, 17, true)]
    [InlineData(45, 16, false)]
    [InlineData(45, 15, true)]
    [InlineData(45, 14, true)]
    [InlineData(45, 14, false)]
    public void Empty_conversation_shows_a_centered_welcome_until_the_first_request(
        int width, int height, bool supportsUnicode)
    {
        var state = new ConsoleState(Environment.CurrentDirectory, new Clock());
        var initial = Render(state);
        var title = supportsUnicode ? "\U0001F3ED Welcome to SWFactory \U0001F44B" : "Welcome to SWFactory";

        Assert.Contains(title, initial);
        Assert.Equal(supportsUnicode, initial.Contains("\U0001F3ED", StringComparison.Ordinal));
        Assert.Equal(supportsUnicode, initial.Contains("\U0001F44B", StringComparison.Ordinal));
        Assert.DoesNotContain("Waiting for agent responses", initial);
        if (height >= 15)
        {
            Assert.Contains("What would you like to build or change?", initial);
        }

        var lines = initial.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var welcomeLine = Array.FindIndex(lines, line => line.Contains(title, StringComparison.Ordinal));
        Assert.True(welcomeLine > 1);
        Assert.InRange(lines[welcomeLine].IndexOf(title, StringComparison.Ordinal),
            (width - title.Length) / 2, (width - title.Length + 1) / 2);
        var conversationLines = height - 13;
        var welcomeLines = Math.Min(3, conversationLines);
        Assert.InRange(welcomeLine,
            2 + (conversationLines - welcomeLines) / 2,
            2 + (conversationLines - welcomeLines + 1) / 2);
        Assert.DoesNotContain("*  .  *", initial);
        if (conversationLines >= 3)
        {
            Assert.Equal("││", lines[welcomeLine + 1].Replace(" ", ""));
            Assert.Contains("What would you like to build or change?", lines[welcomeLine + 2]);
        }
        Assert.DoesNotContain("Conversation", initial);
        Assert.DoesNotContain("Message", initial);
        Assert.DoesNotContain("Status", initial);
        Assert.Contains("Type your message...", initial);
        Assert.True(lines.Length <= height);

        var next = state.StartNextRun("Build a widget");
        var submitted = Render(next);
        Assert.DoesNotContain("Welcome to SWFactory", submitted);
        Assert.Contains("Build a widget", submitted);

        string Render(ConsoleState current)
        {
            using var output = new StringWriter();
            CreateConsole(output, width, height).Write(ConsoleDashboard.Build(current, width, height,
                new ChatMessageEditor(), supportsUnicode: supportsUnicode));
            return output.ToString();
        }
    }

    private static AgUICustomEvent Step(bool isReview) => new("swfactory.step",
        JsonSerializer.SerializeToElement(new { turn = 1, maxTurns = 6, isReview, agentId = "Implementer" }));

    private static IAnsiConsole CreateConsole(StringWriter output, int width = 80, int height = 24, bool ansi = false)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = ansi ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = ansi ? ColorSystemSupport.TrueColor : ColorSystemSupport.NoColors,
            Interactive = ansi ? InteractionSupport.Yes : InteractionSupport.No
        });
        console.Profile.Width = width;
        console.Profile.Height = height;
        return console;
    }

    private sealed class Clock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }
}
