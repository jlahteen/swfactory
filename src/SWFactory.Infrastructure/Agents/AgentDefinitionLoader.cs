using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SWFactory.Infrastructure.Agents;

public static class AgentDefinitionLoader
{
    public static IReadOnlyList<AgentDefinition> Load(string directory, string defaultDeployment)
    {
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Agent definition directory '{directory}' does not exist.");
        }

        var files = Directory.EnumerateFiles(directory, "*.yml")
            .Concat(Directory.EnumerateFiles(directory, "*.yaml"))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (files.Length == 0)
        {
            throw new InvalidDataException($"No agent definitions found in '{directory}'.");
        }

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .WithDuplicateKeyChecking()
            .Build();
        var definitions = new List<AgentDefinition>(files.Length);
        foreach (var file in files)
        {
            using var reader = File.OpenText(file);
            var source = deserializer.Deserialize<AgentDefinitionFile>(reader)
                ?? throw new InvalidDataException($"Agent definition '{file}' is empty.");
            if (string.IsNullOrWhiteSpace(source.Role) ||
                !string.Equals(source.Role, Path.GetFileNameWithoutExtension(file),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Agent ID must match the definition file name: '{file}'.");
            }

            definitions.Add(new AgentDefinition(
                source.Role,
                source.Deployment ?? defaultDeployment,
                source.Instructions ?? "",
                source.Description ?? "",
                source.Tools));
        }

        return definitions;
    }
}
