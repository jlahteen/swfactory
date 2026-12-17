using System.Text;

namespace SWFactory.CLI.Rendering;

public sealed class ChatMessage(string id, string name, Func<string, string>? transform = null)
{
    private readonly StringBuilder content = new();
    private string? transformedText;

    public string Id { get; } = id;
    public string Name { get; } = name;
    public bool IsStructured => transform is not null;
    public bool Complete { get; private set; }
    public string DisplayText => transform is null ? content.ToString() : transformedText ?? "Working...";

    public void Append(string text) => content.Append(text);

    public void Finish()
    {
        if (transform is not null)
        {
            transformedText = transform(content.ToString());
        }

        Complete = true;
    }
}
