using Microsoft.Extensions.AI;
using SWFactory.Infrastructure.Agents;

namespace SWFactory.Infrastructure.Tests;

public class PlanningToolTests
{
    [Fact]
    public async Task Planning_can_inspect_but_cannot_receive_writes_or_unclassified_capabilities()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(workspace, "existing.txt"), "existing code");
            var registered = AgentToolRegistry.ForWorkspace(workspace).ToDictionary(item => item.Key, item => item.Value);
            registered["future_dangerous_tool"] = AIFunctionFactory.Create(
                (Func<string>)(() => throw new InvalidOperationException("Must not be exposed")), "future_dangerous_tool");
            string[] configured = ["read_file", "list_files", "write_file", "future_dangerous_tool"];

            var planning = AgentToolRegistry.Resolve(registered, configured, planning: true).OfType<AIFunction>().ToArray();
            Assert.Equal(["read_file", "list_files"], planning.Select(tool => tool.Name));
            var content = await planning.Single(tool => tool.Name == "read_file")
                .InvokeAsync(new AIFunctionArguments { ["path"] = "existing.txt" });
            Assert.Contains("existing code", content!.ToString());
            Assert.Empty(AgentToolRegistry.Resolve(registered, ["write_file"], planning: true));
            Assert.Equal(4, AgentToolRegistry.Resolve(registered, configured, planning: false).Count);
            Assert.Equal("existing code", await File.ReadAllTextAsync(Path.Combine(workspace, "existing.txt")));
            Assert.Throws<ArgumentException>(() => AgentToolRegistry.Resolve(registered, ["missing"], planning: true));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Directory_inspection_is_scoped_and_lists_only_one_level()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(workspace, "src"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(workspace, "src", "Program.cs"), "code");
            var tools = new WorkspaceFileTools(workspace);
            Assert.DoesNotContain("Program.cs", await tools.ListFilesAsync("."));
            Assert.Contains("Program.cs", await tools.ListFilesAsync("src"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.ListFilesAsync(Path.Combine("..", "outside")));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }
}
