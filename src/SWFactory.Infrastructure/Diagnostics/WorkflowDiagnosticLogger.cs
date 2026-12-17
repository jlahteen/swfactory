using Microsoft.Extensions.Logging;
using SWFactory.Infrastructure.AgUI;

namespace SWFactory.Infrastructure.Diagnostics;

public sealed class WorkflowDiagnosticLogger(TextWriter output, string apiKey) : ILogger<AgUIWorkflowAdapter>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var message = formatter(state, exception);
        if (exception is not null)
        {
            message += Environment.NewLine + exception;
        }

        if (!string.IsNullOrEmpty(apiKey))
        {
            message = message.Replace(apiKey, "[REDACTED]", StringComparison.Ordinal);
        }

        output.WriteLine(message);
        output.Flush();
    }
}
