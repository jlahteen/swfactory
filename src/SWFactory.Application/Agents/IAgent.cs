namespace SWFactory.Application.Agents;

public interface IAgent
{
    Task<string> RespondAsync(string input, CancellationToken cancellationToken);
    IAsyncEnumerable<string> RespondStreamingAsync(string input, CancellationToken cancellationToken);
}
