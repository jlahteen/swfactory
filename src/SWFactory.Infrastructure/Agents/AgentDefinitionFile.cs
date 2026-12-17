namespace SWFactory.Infrastructure.Agents;

internal sealed class AgentDefinitionFile
{
    public string? Role { get; set; }
    public string? Deployment { get; set; }
    public string? Description { get; set; }
    public string? Instructions { get; set; }
    public List<string>? Tools { get; set; }
}
