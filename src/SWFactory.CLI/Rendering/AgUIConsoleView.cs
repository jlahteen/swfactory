using Spectre.Console;
using Spectre.Console.Rendering;
using SWFactory.Domain;

namespace SWFactory.CLI.Rendering;

public static class AgUIConsoleView
{
    private const int HeaderHeight = 1;
    private const int FooterHeight = 4;
    private const int PanelHorizontalInsets = 4;
    private const int PanelBorderHeight = 2;

    public static IRenderable Build(
        AgUIConsoleState state, int width, int height, ChatMessageEditor? prompt = null,
        bool busy = false, bool supportsUnicode = true)
    {
        var contentWidth = Math.Max(1, width - PanelHorizontalInsets);
        var footer = BuildFooter(state, contentWidth);
        var header = BuildHeader(width);
        var inputHeight = prompt is null ? 0 : ChatMessageEditor.Height;
        var conversationHeight = Math.Max(1, height - HeaderHeight - FooterHeight - inputHeight - PanelBorderHeight);
        var conversation = new Panel(BuildConversation(state, contentWidth, conversationHeight, supportsUnicode))
            .Border(BoxBorder.Rounded).BorderStyle(new Style(Color.Blue)).Expand();
        var panels = new List<Layout>
        {
            new Layout("header", header).Size(HeaderHeight),
            new("conversation", conversation)
        };
        if (prompt is not null)
        {
            panels.Add(new Layout("prompt", prompt.BuildView(width, busy)).Size(ChatMessageEditor.Height));
        }

        panels.Add(new Layout("status", footer).Size(FooterHeight));
        return new Layout("root").SplitRows(panels.ToArray());
    }

    private static IRenderable BuildHeader(int width)
    {
        var title = Clip(ProductInfo.Name, Math.Max(1, width));
        return new Text(title.PadLeft((width + title.Length) / 2).PadRight(width),
            new Style(Color.White, new Color(48, 55, 85), Decoration.Bold));
    }

    private static IRenderable BuildFooter(AgUIConsoleState state, int contentWidth)
    {
        var elapsed = state.Status == "Ready"
            ? "--:--:--"
            : $"{(int)state.Elapsed.TotalHours:00}:{state.Elapsed.Minutes:00}:{state.Elapsed.Seconds:00}";
        var metrics = $"Elapsed {elapsed}  Turns {state.Turn}  Agent ";
        var agent = Clip(ConsoleText.Clean(state.Agent).Replace('\n', ' '),
            Math.Max(1, contentWidth - metrics.Length));
        var lines = new IRenderable[]
        {
            new Markup($"[bold lightyellow3]Elapsed[/] [bold white]{elapsed}[/]  [bold lightyellow3]Turns[/] [bold white]{state.Turn}[/]  " +
                $"[bold lightyellow3]Agent[/] [bold white]{Markup.Escape(agent)}[/]"),
            new Text(Clip(FormatStatus(state), contentWidth), new Style(GetStatusColor(state)))
        };

        return new Panel(new Rows(lines))
            .Border(BoxBorder.Rounded).BorderStyle(new Style(Color.Grey)).Expand();
    }

    private static Color GetStatusColor(AgUIConsoleState state) => state.Status switch
    {
        "Failed" => Color.Red,
        "Completed" or "Finished" when state.Terminal => Color.Green,
        _ when state.Terminal => Color.Yellow,
        _ => Color.Cyan1
    };

    private static string FormatStatus(AgUIConsoleState state)
    {
        var status = state.Status == "Discuss" ? "Discussing" : ConsoleText.Clean(state.Status).Replace('\n', ' ');
        if (status.Split(' ', 2)[0].EndsWith("ing", StringComparison.OrdinalIgnoreCase) &&
            !status.EndsWith("...", StringComparison.Ordinal))
        {
            status += "...";
        }

        if (!state.Terminal && state.Status != "Ready")
        {
            var spinner = Spinner.Known.Line;
            var frame = (int)(state.Elapsed.TotalMilliseconds / spinner.Interval.TotalMilliseconds % spinner.Frames.Count);
            status = $"{status} {spinner.Frames[frame]}";
        }

        return status;
    }

    private static IRenderable BuildConversation(
        AgUIConsoleState state, int width, int lineCount, bool supportsUnicode)
    {
        if (state.Messages.Count == 0 && state.Status == "Ready" && !state.Terminal)
        {
            return BuildWelcome(lineCount, supportsUnicode);
        }

        var lines = new List<Text>();
        foreach (var message in state.Messages)
        {
            if (lines.Count > 0)
            {
                AddLines("");
            }

            AddLines($"{ConsoleText.Clean(message.Name)}:", new Style(Color.Cyan1, decoration: Decoration.Bold));
            foreach (var line in message.DisplayText.Split('\n'))
            {
                AddLines(line);
            }
        }

        if (state.Error is not null)
        {
            AddLines("");
            AddLines(state.Error, new Style(Color.Red, decoration: Decoration.Bold));
        }

        if (state.Terminal && state.ResultPath is not null)
        {
            AddLines("");
            AddLines($"Saved result: {ConsoleText.Clean(state.ResultPath)}", new Style(Color.Grey));
        }

        if (lines.Count == 0)
        {
            AddLines("Waiting for agent responses. Silent model or tool work may take time.",
                new Style(Color.Grey));
        }

        return new Rows(lines.TakeLast(lineCount));

        void AddLines(string text, Style? style = null)
        {
            if (text.Length == 0)
            {
                lines.Add(new Text("", style));
                return;
            }

            lines.AddRange(text.Chunk(width).Select(chunk => new Text(new string(chunk), style)));
        }
    }

    private static IRenderable BuildWelcome(int lineCount, bool supportsUnicode)
    {
        var welcome = supportsUnicode
            ? $"\U0001F3ED Welcome to {ProductInfo.Name} \U0001F44B"
            : $"Welcome to {ProductInfo.Name}";
        var content = new List<IRenderable>
        {
            Align.Center(new Text(welcome, new Style(Color.Cyan1, decoration: Decoration.Bold)))
        };
        if (lineCount >= 3)
        {
            content.Add(new Text(""));
        }

        if (lineCount > 1)
        {
            content.Add(Align.Center(new Text("What would you like to build or change?", new Style(Color.Silver))));
        }

        return Align.Center(new Rows(content), VerticalAlignment.Middle);
    }

    private static string Clip(string text, int length) =>
        text.Length <= length ? text : length <= 3 ? text[..length] : text[..(length - 3)] + "...";
}
