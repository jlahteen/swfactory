using Spectre.Console;
using SWFactory.CLI.Rendering;

namespace SWFactory.CLI.Tests;

public class ChatMessageEditorTests
{
    [Theory]
    [InlineData(false, "Type your message...")]
    [InlineData(true, "Draft your next message...")]
    public void Empty_placeholder_is_grey_when_idle_or_working(bool busy, string placeholder)
    {
        using var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.Standard
        });
        console.Profile.Width = 100;

        console.Write(new ChatMessageEditor().BuildView(100, busy));

        Assert.Contains($"\u001b[90m{placeholder}", output.ToString());
    }

    [Theory]
    [InlineData(false, "Type your message...", "Enter: Send | Ctrl+C: Exit | Shift+Enter: newline | /clear - Clear conversation")]
    [InlineData(true, "Draft your next message...", "Ctrl+C: cancel")]
    public void Empty_input_shows_a_placeholder_and_hints_inside_the_three_line_box(
        bool busy, string placeholder, string hint)
    {
        var editor = new ChatMessageEditor();
        using var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors
        });
        console.Profile.Width = 100;

        console.Write(editor.BuildView(100, busy));

        var lines = output.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Equal(6, lines.Length);
        Assert.DoesNotContain("Message", lines[0]);
        Assert.Contains(placeholder, lines[1]);
        Assert.All(lines.Skip(1).Take(3), line => Assert.StartsWith("│", line));
        Assert.Contains(hint, lines[4]);
        Assert.StartsWith("│", lines[4]);
        Assert.Contains("─", lines[5]);

        Type(editor, "Hello");
        output.GetStringBuilder().Clear();
        console.Write(editor.BuildView(100, busy));
        Assert.DoesNotContain(placeholder, output.ToString());
        Assert.Contains("Hello", output.ToString());
        Assert.Equal("Hello", editor.Text);
    }

    [Fact]
    public void Shift_enter_inserts_newlines_even_while_busy_and_enter_submits_the_entire_request()
    {
        var editor = new ChatMessageEditor();
        Type(editor, "first");
        editor.HandleKey(new ConsoleKeyInfo('\r', ConsoleKey.Enter, true, false, false), busy: true);
        Type(editor, "second");
        editor.HandleKey(Key(ConsoleKey.LeftArrow), busy: false);
        editor.HandleKey(new ConsoleKeyInfo('\r', ConsoleKey.Enter, true, false, false), busy: false);

        Assert.Equal("first\nsecon\nd", editor.Text);
        editor.HandleKey(Key(ConsoleKey.Backspace), busy: false);
        Assert.Equal("first\nsecond", editor.HandleKey(Key(ConsoleKey.Enter), busy: false));
        Assert.Empty(editor.Text);
    }

    [Theory]
    [InlineData(45)]
    [InlineData(80)]
    public void Displays_three_input_rows_and_scrolls_with_the_cursor(int width)
    {
        var editor = new ChatMessageEditor();
        foreach (var text in new[] { "first", "second", "third" })
        {
            Type(editor, text);
            editor.HandleKey(new ConsoleKeyInfo('\r', ConsoleKey.Enter, true, false, false), busy: false);
        }

        Type(editor, "fourth [literal]");
        var bottom = Render();
        Assert.DoesNotContain("first", bottom);
        Assert.Contains("second", bottom);
        Assert.Contains("third", bottom);
        Assert.Contains("fourth [literal]", bottom);
        editor.HandleKey(Key(ConsoleKey.Home), busy: false);
        var top = Render();
        Assert.Contains("first", top);
        Assert.Contains("second", top);
        Assert.Contains("third", top);
        Assert.DoesNotContain("fourth", top);

        Type(editor, new string('x', width * 5) + "[wrapped]");
        var wrapped = Render();
        Assert.Contains("[wrapped]", wrapped);
        Assert.All(wrapped.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'),
            line => Assert.True(line.Length <= width));

        string Render()
        {
            using var output = new StringWriter();
            var console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(output),
                Ansi = AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors
            });
            console.Profile.Width = width;
            console.Write(editor.BuildView(width, busy: false));
            var rendered = output.ToString();
            Assert.Equal(6, rendered.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Length);
            return rendered;
        }
    }

    [Fact]
    public void Edits_a_request_at_the_cursor_and_submits_it()
    {
        var editor = new ChatMessageEditor();
        Type(editor, "acX");
        editor.HandleKey(Key(ConsoleKey.Backspace), busy: false);
        editor.HandleKey(Key(ConsoleKey.LeftArrow), busy: false);
        Type(editor, "b");
        editor.HandleKey(Key(ConsoleKey.Home), busy: false);
        editor.HandleKey(Key(ConsoleKey.Delete), busy: false);
        editor.HandleKey(Key(ConsoleKey.End), busy: false);

        Assert.Equal("bc", editor.HandleKey(Key(ConsoleKey.Enter), busy: false));
        Assert.Empty(editor.Text);
        Assert.Equal(0, editor.Cursor);
    }

    [Fact]
    public void Rejects_blank_requests_and_preserves_a_draft_while_a_run_is_active()
    {
        var editor = new ChatMessageEditor();
        Assert.Null(editor.HandleKey(Key(ConsoleKey.Enter), busy: false));
        Assert.NotNull(editor.Notice);
        Type(editor, "next request");

        Assert.Null(editor.HandleKey(Key(ConsoleKey.Enter), busy: true));
        Assert.Equal("next request", editor.Text);
        Assert.Contains("active", editor.Notice);
        Assert.Equal("next request", editor.HandleKey(Key(ConsoleKey.Enter), busy: false));
    }

    [Fact]
    public void Cursor_movement_and_deletion_keep_surrogate_pairs_intact()
    {
        var editor = new ChatMessageEditor();
        Type(editor, "a\U0001F600b");
        editor.HandleKey(Key(ConsoleKey.LeftArrow), busy: false);
        editor.HandleKey(Key(ConsoleKey.LeftArrow), busy: false);
        Assert.Equal(1, editor.Cursor);
        editor.HandleKey(Key(ConsoleKey.Delete), busy: false);

        Assert.Equal("ab", editor.HandleKey(Key(ConsoleKey.Enter), busy: false));
    }

    private static void Type(ChatMessageEditor editor, string text)
    {
        foreach (var character in text)
        {
            editor.HandleKey(new ConsoleKeyInfo(character, ConsoleKey.A, false, false, false), busy: false);
        }
    }

    private static ConsoleKeyInfo Key(ConsoleKey key) => new('\0', key, false, false, false);
}
