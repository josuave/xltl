using Xltl.Protocol;

namespace Xltl.Mcp.Tests;

using Wire = Xltl.Protocol;

/// <summary>An element in <see cref="FakeUi"/>'s in-memory desktop.</summary>
internal sealed class FakeElement(string type, string name = "", string id = "")
{
    private static int _nextX;

    public Wire.ElementInfo Info { get; } = new()
    {
        ControlType = type, Name = name, AutomationId = id, IsEnabled = true, ToggleState = -1,
        // Distinct bounds per element, like real screen positions.
        Bounds = new Rect { X = Interlocked.Increment(ref _nextX) * 10, Y = 0, Width = 10, Height = 10 },
    };

    public List<FakeElement> Children { get; } = [];
    public int ProcessId { get; set; }

    public FakeElement Add(params FakeElement[] children)
    {
        Children.AddRange(children);
        return this;
    }

    public FakeElement With(Action<Wire.ElementInfo> change)
    {
        change(Info);
        return this;
    }

    public IEnumerable<FakeElement> Descendants() => Children.SelectMany(c => c.DescendantsAndSelf());
    public IEnumerable<FakeElement> DescendantsAndSelf() => [this, .. Descendants()];
}

/// <summary>
/// An agent over an in-memory desktop that resolves selectors and takes snapshots the way Xltl.Agent's UiEngine does,
/// so the server's locator generation and ref handling run against realistic answers.
/// </summary>
internal sealed class FakeUi : IAgentConnection
{
    private int _nextPid = 1000;

    public FakeElement Desktop { get; } = new("Pane", "Desktop 1");

    /// <summary>Builds the window an executable shows when launched.</summary>
    public Dictionary<string, Func<FakeElement>> Apps { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<ActRequest> Actions { get; } = [];
    public List<RunRequest> Runs { get; } = [];
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Resets { get; private set; }

    public Task<HelloReply> HelloAsync(CancellationToken ct = default) =>
        Task.FromResult(new HelloReply { AgentVersion = typeof(WindowsSandbox).Assembly.GetName().Version!.ToString(), OsVersion = "Fake Windows" });

    public Task<LaunchReply> LaunchAsync(LaunchRequest request, CancellationToken ct = default)
    {
        var pid = _nextPid++;
        if (Apps.TryGetValue(request.FileName, out var make))
        {
            var window = make();
            window.ProcessId = pid;
            Desktop.Children.Add(window);
        }
        return Task.FromResult(new LaunchReply { ProcessId = pid });
    }

    public Task<RunReply> RunAsync(RunRequest request, CancellationToken ct = default)
    {
        Runs.Add(request);
        return Task.FromResult(new RunReply { ExitCode = 3, Stdout = "out", Stderr = "err" });
    }

    public Task<ResetReply> ResetAsync(CancellationToken ct = default)
    {
        Resets++;
        Desktop.Children.RemoveAll(w => w.ProcessId > 0);
        return Task.FromResult(new ResetReply());
    }

    public Task<IReadOnlyList<Wire.ElementInfo>> QueryAsync(Selector selector, int maxResults, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Wire.ElementInfo>>([.. Resolve(selector).Take(maxResults).Select(e => e.Info.Clone())]);

    public Task<ActReply> ActAsync(ActRequest request, CancellationToken ct = default)
    {
        var matches = Resolve(request.Selector).Take(2).ToList();
        if (matches.Count != 1)
            throw new AgentException(Grpc.Core.StatusCode.FailedPrecondition, $"Selector matched {matches.Count} elements; actions need exactly one.");
        Actions.Add(request);
        var e = matches[0].Info;
        switch (request.Action)
        {
            case ActionKind.Fill: e.Value = request.Text; break;
            case ActionKind.Type: e.Value += request.Text; break;
            case ActionKind.Check: e.ToggleState = 1; break;
            case ActionKind.Uncheck: e.ToggleState = 0; break;
        }
        OnAct?.Invoke(request, matches[0]);
        return Task.FromResult(new ActReply());
    }

    /// <summary>Lets a test change the UI in response to an action, like an app would.</summary>
    public Action<ActRequest, FakeElement>? OnAct { get; set; }

    public Task<byte[]> ScreenshotAsync(Selector? selector, CancellationToken ct = default) => Task.FromResult<byte[]>([0x89, 0x50, 0x4E, 0x47]);

    public Task<byte[]> ReadFileAsync(string path, CancellationToken ct = default) =>
        Files.TryGetValue(path, out var bytes) ? Task.FromResult(bytes) : throw new AgentException(Grpc.Core.StatusCode.NotFound, $"Agent call failed (NotFound): {path}");

    public Task WriteFileAsync(string path, byte[] content, CancellationToken ct = default)
    {
        Files[path] = content;
        return Task.CompletedTask;
    }

    public Task<DebuggerStatusReply> DebuggerStatusAsync(int processId, CancellationToken ct = default) => Task.FromResult(new DebuggerStatusReply());

    public Task<SnapshotReply> SnapshotAsync(SnapshotRequest r, CancellationToken ct = default)
    {
        var budget = r.MaxNodes > 0 ? r.MaxNodes : 2000;
        var reply = new SnapshotReply();
        var roots = Resolve(r.Selector).Take(r.MaxRoots > 0 ? r.MaxRoots : 32).ToList();
        for (var i = 0; i < roots.Count && budget > 0; i++)
        {
            budget--;
            var node = new SnapshotNode { Element = roots[i].Info.Clone(), Index = i };
            Walk(roots[i], node, 1);
            reply.Roots.Add(node);
        }
        reply.Truncated = budget <= 0;
        return Task.FromResult(reply);

        void Walk(FakeElement e, SnapshotNode node, int depth)
        {
            if (e.Children.Count == 0) return;
            if (depth > r.MaxDepth)
            {
                node.ChildrenTruncated = true;
                return;
            }
            for (var i = 0; i < e.Children.Count; i++)
            {
                if (budget <= 0)
                {
                    node.ChildrenTruncated = true;
                    return;
                }
                var c = e.Children[i];
                if (c.Info.IsOffscreen && !r.IncludeOffscreen) continue;
                budget--;
                var child = new SnapshotNode { Element = c.Info.Clone(), Index = i };
                node.Children.Add(child);
                Walk(c, child, depth + 1);
            }
        }
    }

    private IEnumerable<FakeElement> Resolve(Selector selector)
    {
        IEnumerable<FakeElement> current = selector.ProcessId > 0
            ? Desktop.Children.Where(w => w.ProcessId == selector.ProcessId)
            : [Desktop];
        foreach (var step in selector.Steps)
        {
            var next = step.Kind switch
            {
                SelectorKind.TopWindow => current.Where(w => Matches(w.Info.Name, step.Name, step.Exact) && (step.Value.Length == 0 || w.Info.AutomationId == step.Value)),
                SelectorKind.Child => current.SelectMany(e => e.Children),
                _ => current.SelectMany(e => e.Descendants()).Where(e => StepMatches(e.Info, step)),
            };
            current = step.Nth >= 0 ? next.Skip(step.Nth).Take(1).ToList() : next.ToList();
        }
        return current;
    }

    private static bool StepMatches(Wire.ElementInfo e, SelectorStep s) => s.Kind switch
    {
        SelectorKind.AutomationId => e.AutomationId == s.Value,
        SelectorKind.Name => Matches(e.Name, s.Value, s.Exact),
        SelectorKind.ClassName => e.ClassName == s.Value,
        SelectorKind.Role or SelectorKind.ControlType => string.Equals(e.ControlType, s.Value, StringComparison.OrdinalIgnoreCase) && Matches(e.Name, s.Name, s.Exact),
        _ => false,
    };

    private static bool Matches(string actual, string wanted, bool exact) =>
        wanted.Length == 0 || (exact ? actual == wanted : actual.Contains(wanted, StringComparison.OrdinalIgnoreCase));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeBackend : ISandboxBackend
{
    public List<string> Calls { get; } = [];
    public Task StartAsync(string id, string configXml, CancellationToken ct) { Calls.Add("start"); return Task.CompletedTask; }
    public Task ConnectAsync(string id, CancellationToken ct) { Calls.Add("connect"); return Task.CompletedTask; }
    public Task<string?> GetIpAsync(string id, CancellationToken ct) => Task.FromResult<string?>("172.20.0.2");
    public Task StopAsync(string id, CancellationToken ct) { Calls.Add("stop"); return Task.CompletedTask; }
}
