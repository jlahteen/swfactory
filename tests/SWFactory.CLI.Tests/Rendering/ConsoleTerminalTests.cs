using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Spectre.Console;
using Spectre.Console.Rendering;
using SWFactory.CLI;
using SWFactory.CLI.Rendering;
using SWFactory.Infrastructure.AgUI;
using SWFactory.Infrastructure.AgUI.Events;
using SWFactory.Infrastructure.Composition;

namespace SWFactory.CLI.Tests;

public class ConsoleTerminalTests
{
    [Fact]
    public async Task Continuing_an_order_uses_its_id_and_instructions_without_creating_a_new_order()
    {
        using var output = new StringWriter();
        var terminal = new ConsoleTerminal(CreateConsole(output, new ScriptedInput(), ansi: false),
            Environment.CurrentDirectory, TimeProvider.System, interactive: false);
        var workOrderId = Guid.NewGuid();
        var continued = false;
        var client = new SWFactoryClient(
            (_, _) => throw new InvalidOperationException("Continuation must not create an order."),
            (id, instructions, _) =>
            {
                Assert.Equal(workOrderId, id);
                Assert.Equal("Add tests", instructions);
                continued = true;
                var runId = Guid.NewGuid().ToString();
                return new CompletedRun(
                    [new AgUIRunFinished("thread", runId, new AgUIRunOutcome("success"))], () => { });
            }, () => { });

        var exit = await Program.RunWorkOrderAsync(client, terminal,
            new CommandLineOptions("--continue-workorder", workOrderId.ToString(), Message: "Add tests"));

        Assert.Equal(0, exit);
        Assert.True(continued);
        Assert.Contains("Finished", output.ToString());
    }

    [Fact]
    public async Task Disposing_the_renderer_ends_a_pending_input_read_and_restores_the_terminal()
    {
        using var output = new StringWriter();
        var terminal = CreateTerminal(output, new ScriptedInput());
        terminal.Setup(() => false, () => { });
        var request = terminal.ReadRequestAsync();

        await terminal.DisposeAsync();

        Assert.Null(await request.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.EndsWith("\u001b[?1049l", output.ToString());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Empty_start_can_be_exited_without_submitting_a_request(bool controlC, bool ansi)
    {
        using var output = new StringWriter();
        var input = new ScriptedInput();
        if (controlC)
        {
            input.EnqueueControlC();
        }
        else
        {
            input.EnqueueRequest("/exit");
        }

        var terminal = CreateTerminal(output, input, ansi: ansi);

        var exit = await RunTerminalAsync(terminal,
            (_, _) => throw new InvalidOperationException("No workflow should start before a request is submitted."),
            () => { }).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, exit);
        Assert.Contains("Ready", output.ToString());
        Assert.DoesNotContain("Saved result", output.ToString());
        if (ansi)
        {
            Assert.StartsWith("\u001b[?1049h", output.ToString());
            Assert.EndsWith("\u001b[?1049l", output.ToString());
        }
        else
        {
            Assert.DoesNotContain("\u001b[?1049", output.ToString());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Control_C_cancels_only_the_active_run_and_a_follow_up_gets_a_fresh_token(bool throwsCancellation)
    {
        using var output = new StringWriter();
        var input = new ScriptedInput();
        input.EnqueueRequest("first");
        var terminal = CreateTerminal(output, input);
        var requests = new List<string>();
        var disposed = false;
        CancellationToken firstToken = default;

        var exit = await RunTerminalAsync(terminal, (request, token) =>
        {
            requests.Add(request);
            Assert.False(token.IsCancellationRequested);
            if (requests.Count == 1)
            {
                firstToken = token;
                return new CancellableRun(token, throwsCancellation, input.EnqueueControlC, () =>
                {
                    disposed = true;
                    input.EnqueueRequest("second");
                });
            }

            Assert.True(disposed);
            Assert.True(firstToken.IsCancellationRequested);
            var id = Guid.NewGuid().ToString();
            return new CompletedRun(
            [
                new AgUIRunStarted(id, id),
                new AgUIRunFinished(id, id, new AgUIRunOutcome("success"))
                {
                    Result = JsonSerializer.SerializeToElement(new { id, status = "Completed" })
                }
            ], input.EnqueueControlC);
        }, () => { }).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, exit);
        Assert.Equal(["first", "second"], requests);
        Assert.True(disposed);
        Assert.Contains("Cancelled", output.ToString());
        Assert.Contains("Completed", output.ToString());
        Assert.EndsWith("\u001b[?1049l", output.ToString());
        Assert.DoesNotContain("Completed | Elapsed", output.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Alternate_screen_is_left_even_when_starting_or_reading_the_stream_fails(bool asynchronous)
    {
        using var output = new StringWriter();
        var input = new ScriptedInput();
        var terminal = CreateTerminal(output, input);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunTerminalAsync(terminal, (_, _) => asynchronous ? Fail() : throw new InvalidOperationException("Run failed."),
                () => { }, initialRequest: "request"));

        Assert.Equal("Run failed.", error.Message);
        Assert.StartsWith("\u001b[?1049h", output.ToString());
        Assert.EndsWith("\u001b[?1049l", output.ToString());

        static async IAsyncEnumerable<AgUIEvent> Fail()
        {
            yield return new AgUIRunStarted("thread", Guid.NewGuid().ToString());
            await Task.Yield();
            throw new InvalidOperationException("Run failed.");
        }
    }

    [Fact]
    public async Task Runs_the_initial_command_without_waiting_for_keyboard_input()
    {
        using var output = new StringWriter();
        var input = new ScriptedInput();
        var terminal = CreateTerminal(output, input);
        var requests = new List<string>();
        var id = Guid.NewGuid().ToString();

        var exit = await RunTerminalAsync(terminal, (request, _) =>
        {
            requests.Add(request);
            return new CompletedRun(
            [
                new AgUIRunStarted(id, id),
                new AgUIRunFinished(id, id, new AgUIRunOutcome("success"))
                {
                    Result = JsonSerializer.SerializeToElement(new { id, status = "Completed" })
                }
            ], () => input.EnqueueRequest("/exit"));
        }, () => { }, initialRequest: "Build a widget").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, exit);
        Assert.Equal(["Build a widget"], requests);
        Assert.Contains("Build a widget", output.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Submits_requests_serially_and_only_resets_history_on_clear(bool clearBetweenRuns)
    {
        using var output = new StringWriter();
        var input = new ScriptedInput();
        var terminal = CreateTerminal(output, input);
        var requests = new List<string>();
        var active = false;
        var clears = 0;
        input.EnqueueRequest("first");

        var exit = await RunTerminalAsync(terminal, Run, () => clears++).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, exit);
        Assert.Equal(["first", "second"], requests);
        Assert.False(active);
        Assert.Equal(clearBetweenRuns ? 1 : 0, clears);
        Assert.Contains("Enter: Send", output.ToString());
        Assert.Contains("Completed", output.ToString());

        IAsyncEnumerable<AgUIEvent> Run(string request, CancellationToken token)
        {
            Assert.False(active);
            active = true;
            requests.Add(request);
            var id = Guid.NewGuid().ToString();
            return new CompletedRun(
            [
                new AgUIRunStarted(id, id),
                new AgUIRunFinished(id, id, new AgUIRunOutcome("success"))
                {
                    Result = JsonSerializer.SerializeToElement(new { id, status = "Completed" })
                }
            ], () =>
            {
                active = false;
                if (requests.Count == 1 && clearBetweenRuns)
                {
                    input.EnqueueRequest("/clear");
                }

                input.EnqueueRequest(requests.Count == 1 ? "second" : "/exit");
            });
        }
    }

    [Fact]
    public async Task Cancellation_reaches_the_active_run_and_drains_its_error_before_disposal()
    {
        using var output = new StringWriter();
        var input = new ScriptedInput();
        input.EnqueueRequest("request");
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = false;
        var terminal = CreateTerminal(output, input);
        var running = RunTerminalAsync(terminal, (_, token) => Run(token), () => { }, cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            cancellation.Cancel();
        }

        Assert.Equal(130, await running.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(disposed);
        Assert.Contains("Cancelled", output.ToString());
        Assert.DoesNotContain("Completed", output.ToString());

        async IAsyncEnumerable<AgUIEvent> Run([EnumeratorCancellation] CancellationToken token)
        {
            try
            {
                yield return new AgUIRunStarted("thread", Guid.NewGuid().ToString());
                started.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }

                yield return new AgUIRunError("Workflow cancelled.", "CANCELLED");
            }
            finally
            {
                disposed = true;
            }
        }
    }

    [Fact]
    public void Clarification_question_is_applied_once_and_attributed_to_the_orchestrator_not_SWFactory()
    {
        const string question = "Do you want net8.0 or net6.0?";
        var id = Guid.NewGuid().ToString();
        var state = new ConsoleState(Environment.CurrentDirectory, TimeProvider.System);

        state.Apply(new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
        {
            phase = "Clarify",
            message = question,
            agent = "Orchestrator"
        })));
        state.Apply(new AgUICustomEvent("swfactory.result", JsonSerializer.SerializeToElement(new
        {
            id,
            status = "NeedsInput",
            question
        })));
        state.Apply(new AgUIRunFinished(id, id, new AgUIRunOutcome("cancelled")));

        var questionMessages = state.Messages.Where(message => message.DisplayText.Contains(question)).ToArray();
        var single = Assert.Single(questionMessages);
        Assert.Equal("Orchestrator", single.Name);
    }

    [Fact]
    public async Task Pre_call_narration_is_suppressed_while_agent_attributed_phases_still_render()
    {
        using var output = new StringWriter();
        var input = new ScriptedInput();
        input.EnqueueRequest("request");
        var terminal = CreateTerminal(output, input);
        var id = Guid.NewGuid().ToString();

        var exit = await RunTerminalAsync(terminal, Run, () => { }).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, exit);
        var rendered = output.ToString();
        Assert.DoesNotContain("Evaluating current evidence", rendered);
        Assert.Contains("TeamBuilder", rendered);
        Assert.Contains("Team picked", rendered);
        Assert.Contains("Orchestrator", rendered);
        Assert.Contains("Work is done", rendered);

        IAsyncEnumerable<AgUIEvent> Run(string request, CancellationToken token)
        {
            return new CompletedRun(
            [
                new AgUIRunStarted(id, id),
                new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
                {
                    phase = "Orchestrating",
                    message = "Evaluating current evidence and deciding the next work.",
                    agent = (string?)null
                })),
                new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
                {
                    phase = "Team selected",
                    message = "Team picked",
                    agent = "TeamBuilder"
                })),
                new AgUICustomEvent("swfactory.phase", JsonSerializer.SerializeToElement(new
                {
                    phase = "Complete",
                    message = "Work is done",
                    agent = "Orchestrator"
                })),
                new AgUIRunFinished(id, id, new AgUIRunOutcome("success"))
                {
                    Result = JsonSerializer.SerializeToElement(new { id, status = "Completed" })
                }
            ], () => input.EnqueueRequest("/exit"));
        }
    }

    [Fact]
    public async Task Shutdown_cancels_and_waits_for_the_execution_task_to_finish_cleanup()
    {
        using var output = new StringWriter();
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminal = CreateTerminal(output, new ScriptedInput());

        var running = RunTerminalAsync(terminal, (_, token) => Run(token),
            () => { }, cancellation.Token, initialRequest: "request");

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await cancelling.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(running.IsCompleted);
        }
        finally
        {
            cancellation.Cancel();
            releaseCleanup.TrySetResult();
            await running.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(130, await running);
        Assert.Contains("Cancelled", output.ToString());
        Assert.EndsWith("\u001b[?1049l", output.ToString());

        async IAsyncEnumerable<AgUIEvent> Run([EnumeratorCancellation] CancellationToken token)
        {
            yield return new AgUIRunStarted("thread", Guid.NewGuid().ToString());
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }

            cancelling.SetResult();
            await releaseCleanup.Task;
            yield return new AgUIRunError("Workflow cancelled.", "CANCELLED");
        }
    }

    [Fact]
    public async Task Live_dashboard_refreshes_elapsed_time_while_waiting_for_more_events()
    {
        var clock = new Clock();
        using var output = new StringWriter();
        var input = new ScriptedInput();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminal = CreateTerminal(output, input, clock);
        var running = RunTerminalAsync(terminal, (_, _) => Paused(), () => { }, initialRequest: "request");
        clock.Advance(TimeSpan.FromSeconds(7));
        try
        {
            await Task.Delay(350);
        }
        finally
        {
            gate.SetResult();
        }

        Assert.Equal(130, await running.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("00:00:07", output.ToString());
        Assert.Contains("SWFactory", output.ToString());

        async IAsyncEnumerable<AgUIEvent> Paused()
        {
            try
            {
                yield return new AgUIRunStarted("thread", Guid.NewGuid().ToString());
                await gate.Task;
                yield return new AgUIRunError("Stopped", "CANCELLED");
            }
            finally
            {
                input.EnqueueRequest("/exit");
            }
        }
    }

    private static Task<int> RunTerminalAsync(
        ConsoleTerminal terminal, Func<string, CancellationToken, IAsyncEnumerable<AgUIEvent>> run,
        Action clearHistory, CancellationToken cancellationToken = default, string? initialRequest = null) =>
        Program.RunWorkOrderAsync(new SWFactoryClient(
            (workOrder, token) => run(workOrder.Description, token),
            (_, message, token) => run(message!, token), clearHistory), terminal,
            new CommandLineOptions(initialRequest is null ? "interactive" : "--new-workorder",
                initialRequest ?? "", Environment.CurrentDirectory), cancellationToken);

    private sealed class Clock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }

    private static ConsoleTerminal CreateTerminal(
        StringWriter output, ScriptedInput input, TimeProvider? clock = null, bool ansi = true)
    {
        var terminal = new ConsoleTerminal(CreateConsole(output, input, ansi),
            Environment.CurrentDirectory, clock ?? TimeProvider.System);
        input.CanSubmit = () => !terminal.IsBusy;
        return terminal;
    }

    private static IAnsiConsole CreateConsole(StringWriter output, IAnsiConsoleInput input, bool ansi = true)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = ansi ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.Yes
        });
        console.Profile.Width = 80;
        console.Profile.Height = 24;
        return new InputConsole(console, input);
    }

    private sealed class ScriptedInput : IAnsiConsoleInput
    {
        private readonly ConcurrentQueue<ConsoleKeyInfo> keys = new();
        public Func<bool> CanSubmit { get; set; } = () => true;

        public void EnqueueControlC() =>
            keys.Enqueue(new ConsoleKeyInfo('\u0003', ConsoleKey.C, false, false, true));

        public void EnqueueRequest(string request)
        {
            foreach (var character in request)
            {
                keys.Enqueue(new ConsoleKeyInfo(character, ConsoleKey.A, false, false, false));
            }

            keys.Enqueue(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));
        }

        public bool IsKeyAvailable() => keys.TryPeek(out var key) &&
            (key.Key == ConsoleKey.C && key.Modifiers.HasFlag(ConsoleModifiers.Control) || CanSubmit());
        public ConsoleKeyInfo? ReadKey(bool intercept) => keys.TryDequeue(out var key) ? key : null;
        public Task<ConsoleKeyInfo?> ReadKeyAsync(bool intercept, CancellationToken cancellationToken) =>
            Task.FromResult(ReadKey(intercept));
    }

    private sealed class InputConsole(IAnsiConsole inner, IAnsiConsoleInput input) : IAnsiConsole
    {
        public Profile Profile => inner.Profile;
        public IAnsiConsoleCursor Cursor { get; } =
            inner.Profile.Capabilities.Ansi ? inner.Cursor : new TestCursor();
        public IAnsiConsoleInput Input => input;
        public IExclusivityMode ExclusivityMode => inner.ExclusivityMode;
        public RenderPipeline Pipeline => inner.Pipeline;
        public void Clear(bool home) => inner.Clear(home);
        public void Write(IRenderable renderable) => inner.Write(renderable);
        public void WriteAnsi(Action<AnsiWriter> action) => inner.WriteAnsi(action);
    }

    private sealed class TestCursor : IAnsiConsoleCursor
    {
        public void Show(bool show) { }
        public void SetPosition(int column, int line) { }
        public void Move(CursorDirection direction, int steps) { }
    }

    private sealed class CancellableRun(
        CancellationToken token, bool throwsCancellation, Action onWaiting, Action onDispose)
        : IAsyncEnumerable<AgUIEvent>, IAsyncEnumerator<AgUIEvent>
    {
        private int index;
        public AgUIEvent Current { get; private set; } = null!;
        public IAsyncEnumerator<AgUIEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default) => this;

        public async ValueTask<bool> MoveNextAsync()
        {
            if (index++ == 0)
            {
                Current = new AgUIRunStarted("thread", Guid.NewGuid().ToString());
                return true;
            }

            if (index != 2)
            {
                return false;
            }

            onWaiting();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (throwsCancellation)
                {
                    throw;
                }
            }

            Current = new AgUIRunError("Workflow cancelled.", "CANCELLED");
            return true;
        }

        public ValueTask DisposeAsync()
        {
            onDispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CompletedRun(AgUIEvent[] updates, Action onDispose)
        : IAsyncEnumerable<AgUIEvent>, IAsyncEnumerator<AgUIEvent>
    {
        private int index = -1;
        public AgUIEvent Current => updates[index];
        public IAsyncEnumerator<AgUIEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default) => this;
        public ValueTask<bool> MoveNextAsync() => ValueTask.FromResult(++index < updates.Length);
        public ValueTask DisposeAsync()
        {
            onDispose();
            return ValueTask.CompletedTask;
        }
    }
}
