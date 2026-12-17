namespace SWFactory.Infrastructure.Agents;

public sealed class WorkspaceFileTools
{
    private readonly string workspace;

    public WorkspaceFileTools(string workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace) || !Path.IsPathFullyQualified(workspace))
        {
            throw new ArgumentException("Workspace must be an absolute directory path.", nameof(workspace));
        }

        this.workspace = Path.GetFullPath(workspace);
        if (!Directory.Exists(this.workspace))
        {
            throw new DirectoryNotFoundException($"Workspace directory '{this.workspace}' does not exist.");
        }

        RejectReparsePoint(this.workspace);
    }

    public async Task<string> ReadFileAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Resolve(path);
        try
        {
            return await File.ReadAllTextAsync(fullPath, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            return MissingFile(path);
        }
        catch (DirectoryNotFoundException)
        {
            return MissingFile(path);
        }
    }

    private static string MissingFile(string path) =>
        $"ERROR: File '{path}' does not exist in the workspace. No content was read. " +
        "Check the path or use write_file to create it if required by the request.";

    public Task<string> ListFilesAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = path == "." ? workspace : Resolve(path);
        RejectReparsePoints(fullPath);
        var entries = new List<string>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(fullPath).Take(2001).Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            RejectReparsePoint(entry);
            if (entries.Count == 2000)
            {
                throw new InvalidDataException("Directory listing exceeds 2000 entries; choose a narrower directory.");
            }

            entries.Add(Path.GetRelativePath(workspace, entry) + (Directory.Exists(entry) ? Path.DirectorySeparatorChar : ""));
        }

        return Task.FromResult(System.Text.Json.JsonSerializer.Serialize(entries));
    }

    public async Task<string> WriteFileAsync(string path, string content,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var fullPath = Resolve(path);
        var parent = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(parent);
        RejectReparsePoints(fullPath);

        var temporaryPath = Path.Combine(parent, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, cancellationToken);
            RejectReparsePoints(fullPath);
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }

        return $"Saved {path}.";
    }

    private string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
        {
            throw new ArgumentException("A relative file path is required.", nameof(path));
        }

        var fullPath = Path.GetFullPath(Path.Combine(workspace, path));
        var relative = Path.GetRelativePath(workspace, fullPath);
        if (relative is "." or ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            throw new UnauthorizedAccessException("File paths must stay inside the workspace.");
        }

        RejectReparsePoints(fullPath);
        return fullPath;
    }

    private void RejectReparsePoints(string path)
    {
        RejectReparsePoint(workspace);
        var relative = Path.GetRelativePath(workspace, path);
        var current = workspace;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            RejectReparsePoint(current);
        }
    }

    private static void RejectReparsePoint(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException($"Reparse points are not allowed: '{path}'.");
            }
        }
    }
}
