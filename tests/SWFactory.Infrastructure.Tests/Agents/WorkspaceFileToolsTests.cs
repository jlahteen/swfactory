using SWFactory.Infrastructure.Agents;

namespace SWFactory.Infrastructure.Tests;

public class WorkspaceFileToolsTests
{
    [Theory]
    [InlineData("missing.cs")]
    [InlineData("missing-directory\\missing.cs")]
    public async Task Reports_missing_files_and_allows_creating_them(string path)
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var tools = new WorkspaceFileTools(workspace);

            var result = await tools.ReadFileAsync(path);

            Assert.StartsWith("ERROR:", result);
            Assert.Contains(path, result);
            Assert.Contains("does not exist", result);
            Assert.False(File.Exists(Path.Combine(workspace, path)));

            await tools.WriteFileAsync(path, "created");
            Assert.Equal("created", await tools.ReadFileAsync(path));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Does_not_report_cancellation_as_a_missing_file()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var tools = new WorkspaceFileTools(workspace);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                tools.ReadFileAsync("missing.cs", cancellation.Token));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Writes_reads_and_overwrites_files_inside_workspace()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var tools = new WorkspaceFileTools(workspace);

            await tools.WriteFileAsync(Path.Combine("HelloWorld", "Program.cs"), "first");
            await tools.WriteFileAsync(Path.Combine("HelloWorld", "Program.cs"), "second");

            Assert.Equal("second", await tools.ReadFileAsync(Path.Combine("HelloWorld", "Program.cs")));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Rejects_paths_outside_the_workspace()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var tools = new WorkspaceFileTools(workspace);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.WriteFileAsync(Path.Combine("..", "outside.txt"), "not allowed"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.ReadFileAsync(Path.Combine("..", "outside.txt")));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.WriteFileAsync(Path.Combine(workspace, "absolute.txt"), "not allowed"));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }
}
