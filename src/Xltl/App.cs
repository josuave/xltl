using Xltl.Protocol;

namespace Xltl;

/// <summary>A process launched in the sandbox. Locators created here are scoped to its windows.</summary>
public sealed class App
{
    private readonly IAgentConnection _agent;
    private readonly TimeSpan _timeout;
    private readonly Tracing? _tracing;

    internal App(IAgentConnection agent, int processId, TimeSpan timeout, Tracing? tracing = null)
    {
        _agent = agent;
        ProcessId = processId;
        _timeout = timeout;
        _tracing = tracing;
    }

    /// <summary>The process id inside the sandbox.</summary>
    public int ProcessId { get; }

    /// <summary>The process's top-level window (strict: fails if the app has several).</summary>
    public Locator MainWindow => Window();

    /// <summary>
    /// Captures the UI Automation tree of every top-level window of this process, without waiting.
    /// Print the result to see the tree; each element in it has a ref and a <see cref="UiNode.Locator"/>.
    /// </summary>
    public async Task<UiSnapshot> SnapshotAsync(SnapshotOptions? options = null, CancellationToken cancellationToken = default)
    {
        var all = new Locator(_agent, ProcessId, [], _timeout, _tracing);
        var reply = await _agent.SnapshotAsync(Locator.Request(all.Selector, options ?? new SnapshotOptions(), maxRoots: 0), cancellationToken);
        return UiSnapshot.Build(reply, i => MainWindow.Nth(i));
    }

    /// <summary>
    /// Top-level windows of this process, optionally filtered by title and/or AutomationId.
    /// WPF sets a window's AutomationId from its x:Name, which helps with windows that have no title.
    /// </summary>
    public Locator Window(string? name = null, bool exact = true, string? automationId = null) =>
        new(_agent, ProcessId, [new SelectorStep
        {
            Kind = SelectorKind.TopWindow, Name = name ?? "", Value = automationId ?? "", Exact = exact, Nth = -1,
        }], _timeout, _tracing);
}
