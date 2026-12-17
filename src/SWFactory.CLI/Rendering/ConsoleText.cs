namespace SWFactory.CLI.Rendering;

internal static class ConsoleText
{
    public static string Clean(string text) =>
        new string(text.ReplaceLineEndings("\n")
            .Where(character => !char.IsControl(character) || character is '\n' or '\t').ToArray())
            .Replace("\t", "    ", StringComparison.Ordinal);
}
