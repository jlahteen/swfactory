using Microsoft.Extensions.AI;

namespace SWFactory.Infrastructure.Agents;

public static class AgentToolRegistry
{
    public static IReadOnlyList<AITool> Resolve(
        IReadOnlyDictionary<string, AITool> registered, IEnumerable<string> configured, bool planning) =>
        configured.Select(id => registered.TryGetValue(id, out var tool)
                ? (Id: id, Tool: tool)
                : throw new ArgumentException($"Unknown tool '{id}'.", nameof(configured)))
            .Where(item => !planning || IsReadOnly(item.Id))
            .Select(item => item.Tool).ToArray();

    private static bool IsReadOnly(string toolId) =>
        toolId.Equals("read_file", StringComparison.OrdinalIgnoreCase) ||
        toolId.Equals("list_files", StringComparison.OrdinalIgnoreCase) ||
        toolId.Equals("current_utc_time", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, AITool> ForWorkspace(string workspace)
    {
        var files = new WorkspaceFileTools(workspace);
        return new Dictionary<string, AITool>(StringComparer.OrdinalIgnoreCase)
        {
            ["current_utc_time"] = AIFunctionFactory.Create(
                () => DateTimeOffset.UtcNow.ToString("O"), "current_utc_time",
                "Returns the current UTC time in ISO 8601 format."),
            ["read_file"] = AIFunctionFactory.Create(
                (Func<string, CancellationToken, Task<string>>)files.ReadFileAsync,
                "read_file", "Read a UTF-8 text file at a path relative to the workspace. " +
                "Returns an explicit ERROR message if the file or its parent directory does not exist."),
            ["list_files"] = AIFunctionFactory.Create(
                (Func<string, CancellationToken, Task<string>>)files.ListFilesAsync,
                "list_files", "List files and directories directly inside a workspace-relative directory. Use '.' for the workspace root."),
            ["write_file"] = AIFunctionFactory.Create(
                (Func<string, string, CancellationToken, Task<string>>)files.WriteFileAsync,
                "write_file", "Save UTF-8 text to a path relative to the workspace, replacing an existing file.")
        };
    }
}
