using SWFactory.Infrastructure.Agents;

namespace SWFactory.Infrastructure.Tests;

public class AgentDefinitionLoaderTests
{
    [Fact]
    public void Loads_multiline_instructions_and_agent_specific_tools()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Developer.yml"), """
                role: Developer
                deployment: custom-deployment
                instructions: |-
                  First line.
                  Second line.
                tools:
                  - read_file
                  - write_file
                """);
            File.WriteAllText(Path.Combine(directory, "Orchestrator.yml"), """
                role: Orchestrator
                instructions: Facilitate the selected team.
                """);

            var definitions = AgentDefinitionLoader.Load(directory, "default-deployment");

            var developer = Assert.Single(definitions, definition => definition.Role == "Developer");
            Assert.Equal("custom-deployment", developer.Deployment);
            Assert.Equal("First line.\nSecond line.", developer.Instructions.ReplaceLineEndings("\n"));
            Assert.Equal(["read_file", "write_file"], developer.Tools);
            var orchestrator = Assert.Single(definitions, definition => definition.Role == "Orchestrator");
            Assert.Equal("default-deployment", orchestrator.Deployment);
            Assert.Empty(orchestrator.Tools ?? []);
            var factory = new AzureOpenAIAgentFactory(
                "https://example.openai.azure.com/", "test-key", definitions,
                AgentToolRegistry.ForWorkspace(directory));
            Assert.NotNull(factory.Create("Developer"));
            Assert.NotNull(factory.Create("Orchestrator"));
            Assert.Equal(["Developer"], factory.Discover().Select(agent => agent.Id));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Rejects_agent_ids_that_do_not_match_the_file_name()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"swfactory-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Developer.yml"),
                "role: Reviewer\ninstructions: Review code.\n");

            Assert.Throws<InvalidDataException>(() =>
                AgentDefinitionLoader.Load(directory, "default-deployment"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
