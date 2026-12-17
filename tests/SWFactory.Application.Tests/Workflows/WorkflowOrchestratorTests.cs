using System.Text.Json;
using SWFactory.Application.Agents;
using SWFactory.Application.Workflows;
using SWFactory.Domain.Agents;
using SWFactory.Domain.Workflows;

namespace SWFactory.Application.Tests;

public class WorkflowOrchestratorTests
{
    [Fact]
    public async Task Selection_uses_descriptions_and_chat_context_without_requesting_a_graph()
    {
        var agent = new OrchestrationAgent("""{"agentIds":["Writer"],"rationale":"Small change"}""");
        var orchestrator = new WorkflowOrchestrator(agent, "TeamBuilder", "Orchestrator");
        var request = new WorkflowRequest("Now change that")
        {
            History = [new WorkflowHistoryEntry(Guid.NewGuid(), "Create a client", WorkflowStatus.Completed, [])]
        };

        var selected = await orchestrator.SelectAsync(request, [new AgentDescriptor("Writer", "Edits existing code")],
            CancellationToken.None);

        Assert.Equal(["Writer"], selected.AgentIds);
        Assert.Equal(typeof(AgentSelection), agent.ResponseType);
        Assert.Contains("Edits existing code", agent.Input);
        Assert.Contains("Create a client", agent.Input);
    }

    [Fact]
    public async Task Selection_and_decision_calls_route_to_their_own_configured_role()
    {
        var agent = new OrchestrationAgent("""{"agentIds":["Writer"],"rationale":"Small change"}""");
        var orchestrator = new WorkflowOrchestrator(agent, "TeamBuilder", "Orchestrator");

        await orchestrator.SelectAsync(new WorkflowRequest("Request"), [new("Writer", "Edits")], CancellationToken.None);
        Assert.Equal("TeamBuilder", agent.LastAgentId);

        agent.Response = """{"action":"Complete","rationale":"Done"}""";
        await orchestrator.DecideAsync(
            new WorkflowOrchestrationContext(new WorkflowRequest("Request"), [], [], null, [], []), CancellationToken.None);
        Assert.Equal("Orchestrator", agent.LastAgentId);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"rationale":"Missing action"}""")]
    [InlineData("not json")]
    public async Task Missing_or_malformed_decisions_fail_explicitly(string response)
    {
        var orchestrator = new WorkflowOrchestrator(new OrchestrationAgent(response), "TeamBuilder", "Orchestrator");
        await Assert.ThrowsAsync<InvalidDataException>(() => orchestrator.DecideAsync(
            new WorkflowOrchestrationContext(new WorkflowRequest("Request"), [], [], null, [], []), CancellationToken.None));
    }

    [Fact]
    public async Task Decisions_request_the_decision_schema_and_support_null_unused_payloads()
    {
        var agent = new OrchestrationAgent("""
            {"action":"Clarify","rationale":"Ambiguous request","assignment":null,"plan":null,
             "question":"Which project?"}
            """);

        var result = await new WorkflowOrchestrator(agent, "TeamBuilder", "Orchestrator").DecideAsync(
            new WorkflowOrchestrationContext(new WorkflowRequest("Request"), [], [], null, [], []), CancellationToken.None);

        Assert.Equal(typeof(OrchestrationDecision), agent.ResponseType);
        Assert.Equal(OrchestrationAction.Clarify, result.Action);
        Assert.Equal("Which project?", result.Question);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("""{"agentIds":"not an array","rationale":"PRIVATE_RESPONSE_CONTENT"}""")]
    [InlineData("```json\n{\"agentIds\":[\"Writer\"],\"rationale\":\"PRIVATE_RESPONSE_CONTENT\"}\n```")]
    public async Task Invalid_selection_has_phase_specific_diagnostics_without_response_content(string response)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new WorkflowOrchestrator(new OrchestrationAgent(response), "TeamBuilder", "Orchestrator").SelectAsync(
                new WorkflowRequest("Request"), [new("Writer", "Edits")], CancellationToken.None));

        Assert.Contains("selection", error.Message);
        Assert.Contains("AgentSelection", error.Message);
        Assert.DoesNotContain("PRIVATE_RESPONSE_CONTENT", error.Message);
    }

    private sealed class OrchestrationAgent(string response) : IAgentFactory, IAgent
    {
        public string? Input;
        public string? LastAgentId;
        public Type? ResponseType;
        public string Response = response;
        public IReadOnlyList<AgentDescriptor> Discover() =>
            throw new NotSupportedException("These tests do not exercise agent discovery.");
        public IAgent Create(string agentId) =>
            throw new NotSupportedException("These tests do not exercise execution-time agent creation.");
        public IAgent CreateOrchestration(string agentId) => this;
        public IAgent CreateOrchestration(string agentId, Type responseType)
        {
            LastAgentId = agentId;
            ResponseType = responseType;
            return this;
        }
        public Task<string> RespondAsync(string input, CancellationToken cancellationToken)
        {
            Input = input;
            return Task.FromResult(Response);
        }
        public IAsyncEnumerable<string> RespondStreamingAsync(string input, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
