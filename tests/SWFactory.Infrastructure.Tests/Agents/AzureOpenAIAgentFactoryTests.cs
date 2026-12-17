using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Azure.AI.OpenAI;
using Microsoft.Extensions.AI;
using SWFactory.Domain.Workflows;
using SWFactory.Infrastructure.Agents;

namespace SWFactory.Infrastructure.Tests;

public class AzureOpenAIAgentFactoryTests
{
    [Theory]
    [InlineData(typeof(AgentSelection), "agentIds", """{"agentIds":["Writer"],"rationale":"Direct","directAssignment":null}""")]
    [InlineData(typeof(OrchestrationDecision), "action", """{"action":"Complete","rationale":"Done","assignment":null,"plan":null,"agentId":null,"question":null}""")]
    public async Task Structured_planning_sends_strict_schema_to_provider_but_discussion_does_not(
        Type responseType, string property, string response)
    {
        using var handler = new CapturingHandler(response);
        using var http = new HttpClient(handler);
        var factory = new AzureOpenAIAgentFactory(
            "https://example.openai.azure.com/", "test-key",
            [new AgentDefinition("Builder", "model", "Coordinate requests")], null,
            new AzureOpenAIClientOptions { Transport = new HttpClientPipelineTransport(http) });

        var actual = await factory.CreateOrchestration("Builder", responseType).RespondAsync("Select or decide", CancellationToken.None);

        Assert.Equal(response, actual);
        var format = handler.Request.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        var schema = format.GetProperty("json_schema");
        Assert.True(schema.GetProperty("strict").GetBoolean());
        Assert.Equal(responseType.Name, schema.GetProperty("name").GetString());
        Assert.True(schema.GetProperty("schema").GetProperty("properties").TryGetProperty(property, out _));
        Assert.False(schema.GetProperty("schema").GetProperty("additionalProperties").GetBoolean());

        await factory.CreateOrchestration("Builder").RespondAsync("Discuss", CancellationToken.None);

        Assert.False(handler.Request.TryGetProperty("response_format", out _));
    }

    [Fact]
    public async Task Unsupported_structured_output_fails_without_retrying_as_plain_text()
    {
        using var handler = new CapturingHandler("Structured outputs are not supported", HttpStatusCode.BadRequest);
        using var http = new HttpClient(handler);
        var factory = new AzureOpenAIAgentFactory(
            "https://example.openai.azure.com/", "test-key",
            [new AgentDefinition("Builder", "model", "Coordinate requests")], null,
            new AzureOpenAIClientOptions { Transport = new HttpClientPipelineTransport(http) });

        var error = await Assert.ThrowsAsync<ClientResultException>(() =>
            factory.CreateOrchestration("Builder", typeof(AgentSelection)).RespondAsync("Select", CancellationToken.None));

        Assert.Equal(400, error.Status);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Agent_factory_resolves_configured_roles_and_rejects_unknown_roles()
    {
        var factory = new AzureOpenAIAgentFactory(
            "https://example.openai.azure.com/", "test-key",
            [new AgentDefinition("Developer", "test-deployment", "Draft proposals")]);
        Assert.NotNull(factory.Create("Developer"));
        Assert.Throws<InvalidOperationException>(() => factory.Create("Reviewer"));
        Assert.Equal("Developer", factory.Discover()[0].Id);
    }

    [Fact]
    public void Orchestrator_and_team_builder_roles_are_creatable_but_not_available_as_a_workflow_step()
    {
        var factory = new AzureOpenAIAgentFactory(
            "https://example.openai.azure.com/", "test-key",
            [
                new AgentDefinition("Orchestrator", "orchestrator-model", "Facilitate the team"),
                new AgentDefinition("TeamBuilder", "team-builder-model", "Select the team"),
                new AgentDefinition("Developer", "developer-model", "Draft proposals")
            ]);

        Assert.NotNull(factory.Create("Orchestrator"));
        Assert.NotNull(factory.Create("TeamBuilder"));
        Assert.Equal(["Developer"], factory.Discover().Select(agent => agent.Id));
    }

    [Fact]
    public void Configured_tools_must_exist_in_the_trusted_registry()
    {
        var registeredTools = new Dictionary<string, AITool>
        {
            ["clock"] = AIFunctionFactory.Create(() => "now", "clock", "Returns time")
        };
        var definition = new AgentDefinition("Developer", "model", "Draft",
            Tools: ["clock"]);

        Assert.NotNull(new AzureOpenAIAgentFactory(
            "https://example.openai.azure.com/", "test-key", [definition], registeredTools)
            .Create("Developer"));
        Assert.Throws<ArgumentException>(() => new AzureOpenAIAgentFactory(
            "https://example.openai.azure.com/", "test-key", [definition]));
        Assert.Throws<ArgumentException>(() => new AzureOpenAIAgentFactory(
            "https://example.openai.azure.com/", "test-key",
            [definition with { Tools = ["clock", "CLOCK"] }], registeredTools));
    }

    private sealed class CapturingHandler(string content, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public JsonElement Request { get; private set; }
        public int RequestCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Request = document.RootElement.Clone();
            RequestCount++;
            if (status != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(status)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        error = new { message = content, code = "unsupported_response_format" }
                    }), Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    id = "test-completion",
                    @object = "chat.completion",
                    created = 1700000000,
                    model = "model",
                    choices = new[]
                    {
                        new { index = 0, message = new { role = "assistant", content }, finish_reason = "stop" }
                    }
                }), Encoding.UTF8, "application/json")
            };
        }
    }
}
