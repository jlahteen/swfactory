using Spectre.Console;
using Spectre.Console.Rendering;

namespace SWFactory.CLI.Rendering;

public sealed class ChatMessageEditor
{
    public const int Height = 6;

    public string Text { get; private set; } = "";
    public int Cursor { get; private set; }
    public string? Notice { get; private set; }

    public string? HandleKey(ConsoleKeyInfo key, bool busy)
    {
        Notice = null;
        switch (key.Key)
        {
            case ConsoleKey.Enter when key.Modifiers.HasFlag(ConsoleModifiers.Shift):
                Text = Text.Insert(Cursor, "\n");
                Cursor++;
                break;
            case ConsoleKey.Enter:
                if (busy)
                {
                    Notice = "A run is active. Submit after it finishes.";
                    return null;
                }

                if (string.IsNullOrWhiteSpace(Text))
                {
                    Notice = "Enter a request before submitting.";
                    return null;
                }

                var request = Text.Trim();
                Text = "";
                Cursor = 0;
                return request;
            case ConsoleKey.Escape:
                Text = "";
                Cursor = 0;
                break;
            case ConsoleKey.LeftArrow:
                Cursor = Previous();
                break;
            case ConsoleKey.RightArrow:
                Cursor = Next();
                break;
            case ConsoleKey.Home:
                Cursor = 0;
                break;
            case ConsoleKey.End:
                Cursor = Text.Length;
                break;
            case ConsoleKey.Backspace when Cursor > 0:
                var previous = Previous();
                Text = Text.Remove(previous, Cursor - previous);
                Cursor = previous;
                break;
            case ConsoleKey.Delete when Cursor < Text.Length:
                Text = Text.Remove(Cursor, Next() - Cursor);
                break;
            default:
                if (!char.IsControl(key.KeyChar))
                {
                    Text = Text.Insert(Cursor, key.KeyChar.ToString());
                    Cursor++;
                }
                break;
        }

        return null;
    }

    public void ClearNotice() => Notice = null;
    public void SetNotice(string notice) => Notice = notice;

    public IRenderable BuildView(int width, bool busy)
    {
        var available = Math.Max(1, width - 6);
        var lines = new List<string>();
        var line = "";
        var column = 0;
        var cursorLine = 0;
        for (var index = 0; index <= Text.Length;)
        {
            if (index == Cursor)
            {
                Append("[black on cyan1] [/]", 1);
                cursorLine = lines.Count;
            }

            if (index == Text.Length)
            {
                break;
            }

            if (Text[index] == '\n')
            {
                FinishLine();
                index++;
                continue;
            }

            var length = char.IsSurrogatePair(Text, index) ? 2 : 1;
            Append(Markup.Escape(Text.Substring(index, length)), length);
            index += length;
        }

        lines.Add(line);
        var visible = lines.Skip(Math.Max(0, cursorLine - 2)).Take(3).ToList();
        while (visible.Count < 3)
        {
            visible.Add("");
        }

        if (Text.Length == 0)
        {
            visible[0] += busy ? "[silver]Draft your next message...[/]" : "[grey]Type your message...[/]";
        }

        var rows = visible.Select((text, index) => (IRenderable)new Markup(
            $"{(index == 0 ? "[cyan1]>[/]" : " ")} {text}")).ToList();
        var hint = Notice ?? (busy
            ? "Draft next message | Ctrl+C: cancel"
            : "Enter: Send | Ctrl+C: Exit | Shift+Enter: newline | /clear - Clear conversation");
        var hintWidth = Math.Max(1, width - 4);
        if (hint.Length > hintWidth)
        {
            hint = hintWidth <= 3 ? hint[..hintWidth] : hint[..(hintWidth - 3)] + "...";
        }

        rows.Add(new Text(hint, new Style(Color.Silver)));
        return new Panel(new Rows(rows))
        { Height = Height }
            .Border(BoxBorder.Rounded).BorderStyle(new Style(busy ? Color.Grey : Color.Cyan1)).Expand();

        void Append(string text, int length)
        {
            if (column + length > available)
            {
                FinishLine();
            }

            line += text;
            column += length;
        }

        void FinishLine()
        {
            lines.Add(line);
            line = "";
            column = 0;
        }
    }

    private int Previous() => Cursor == 0 ? 0
        : Cursor >= 2 && char.IsSurrogatePair(Text, Cursor - 2) ? Cursor - 2 : Cursor - 1;

    private int Next() => Cursor >= Text.Length ? Text.Length
        : char.IsSurrogatePair(Text, Cursor) ? Cursor + 2 : Cursor + 1;
}
