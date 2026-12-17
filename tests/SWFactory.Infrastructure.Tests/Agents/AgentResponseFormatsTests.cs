using System.Text.Json;
using SWFactory.Domain.Workflows;
using SWFactory.Infrastructure.Agents;

namespace SWFactory.Infrastructure.Tests;

public class AgentResponseFormatsTests
{
    [Theory]
    [InlineData(typeof(AgentSelection))]
    [InlineData(typeof(OrchestrationDecision))]
    public void Orchestrator_schemas_require_all_properties_and_reject_additional_properties_at_every_object(Type type)
    {
        var format = AgentResponseFormats.For(type);
        var schema = format.Schema!.Value;

        Assert.Equal("object", schema.GetProperty("type").GetString());
        CheckObjects(schema);

        static void CheckObjects(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("properties", out var properties))
                {
                    Assert.False(node.GetProperty("additionalProperties").GetBoolean());
                    Assert.Equal(properties.EnumerateObject().Select(property => property.Name).Order(),
                        node.GetProperty("required").EnumerateArray().Select(value => value.GetString()).Order());
                }

                Assert.False(node.TryGetProperty("default", out _));
                foreach (var property in node.EnumerateObject())
                {
                    CheckObjects(property.Value);
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in node.EnumerateArray())
                {
                    CheckObjects(child);
                }
            }
        }
    }

    [Fact]
    public void Selection_and_decision_have_different_schemas_with_nullable_action_payloads()
    {
        var selection = AgentResponseFormats.For(typeof(AgentSelection)).Schema!.Value.GetProperty("properties");
        Assert.True(selection.TryGetProperty("agentIds", out _));
        Assert.False(selection.TryGetProperty("action", out _));
        Assert.Contains("\"null\"", selection.GetProperty("directAssignment").GetRawText());
        var decision = AgentResponseFormats.For(typeof(OrchestrationDecision)).Schema!.Value.GetProperty("properties");
        Assert.True(decision.TryGetProperty("action", out _));
        Assert.Contains("Clarify", decision.GetProperty("action").GetRawText());
        Assert.Contains("\"null\"", decision.GetProperty("assignment").GetRawText());
    }
}
