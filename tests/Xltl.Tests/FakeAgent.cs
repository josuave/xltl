using Xltl.Protocol;

namespace Xltl.Tests;

using ElementInfo = Xltl.Protocol.ElementInfo;

/// <summary>Scriptable agent: each Query returns the next queued result (the last one repeats).</summary>
internal sealed class FakeAgent : IAgentConnection
{
    private readonly Queue<ElementInfo[]> _queries = new();
    private ElementInfo[] _last = [];
    public List<ActRequest> Actions { get; } = [];
    public List<Selector> Selectors { get; } = [];
    public string Version { get; set; } = typeof(WindowsSandbox).Assembly.GetName().Version!.ToString();

    public FakeAgent Returns(params ElementInfo[][] results)
    {
        foreach (var r in results) _queries.Enqueue(r);
        return this;
    }

    public static ElementInfo El(string name = "OK", bool enabled = true, bool offscreen = false, double x = 10) => new()
    {
        Name = name, ControlType = "Button", IsEnabled = enabled, IsOffscreen = offscreen,
        Bounds = new Rect { X = x, Y = 10, Width = 80, Height = 24 }, ToggleState = -1,
    };

    /// <summary>When true, Query never completes until cancelled (simulates a hung UIA call).</summary>
    public bool Hang { get; set; }

    public async Task<IReadOnlyList<ElementInfo>> QueryAsync(Selector selector, int maxResults, CancellationToken ct = default)
    {
        Selectors.Add(selector);
        if (Hang) await Task.Delay(Timeout.Infinite, ct);
        if (_queries.Count > 0) _last = _queries.Dequeue();
        return _last;
    }

    /// <summary>Number of initial Act calls that fail as if the element vanished between resolve and act.</summary>
    public int ActDetaches { get; set; }

    public Task<ActReply> ActAsync(ActRequest request, CancellationToken ct = default)
    {
        Actions.Add(request);
        return ActDetaches-- > 0
            ? Task.FromException<ActReply>(new AgentException(
                Grpc.Core.StatusCode.FailedPrecondition, "Selector matched 0 elements; actions need exactly one."))
            : Task.FromResult(new ActReply());
    }

    /// <summary>Number of initial Hello calls that time out, like a guest that is still logging on.</summary>
    public int HelloTimeouts { get; set; }

    public Task<HelloReply> HelloAsync(CancellationToken ct = default) =>
        HelloTimeouts-- > 0
            ? Task.FromException<HelloReply>(new OperationCanceledException("deadline"))
            : Task.FromResult(new HelloReply { AgentVersion = Version });
    public Task<RunReply> RunAsync(RunRequest request, CancellationToken ct = default) => Task.FromResult(new RunReply());
    public Task<LaunchReply> LaunchAsync(LaunchRequest request, CancellationToken ct = default) => Task.FromResult(new LaunchReply { ProcessId = 42 });
    public int Resets { get; private set; }
    public Task<ResetReply> ResetAsync(CancellationToken ct = default)
    {
        Resets++;
        return Task.FromResult(new ResetReply());
    }
    /// <summary>Bytes returned by Screenshot (empty by default). <see cref="ScreenshotError"/> makes it throw instead.</summary>
    public byte[] Png { get; set; } = [];
    public Exception? ScreenshotError { get; set; }
    public int Screenshots { get; private set; }

    public Task<byte[]> ScreenshotAsync(Selector? selector, CancellationToken ct = default)
    {
        Screenshots++;
        return ScreenshotError is null ? Task.FromResult(Png) : Task.FromException<byte[]>(ScreenshotError);
    }
    public Task<byte[]> ReadFileAsync(string path, CancellationToken ct = default) => Task.FromResult(Array.Empty<byte>());
    public Task WriteFileAsync(string path, byte[] content, CancellationToken ct = default) => Task.CompletedTask;
    /// <summary>Number of DebuggerStatus calls that report no debugger before reporting one attached.</summary>
    public int DebuggerAttachesAfter { get; set; } = int.MaxValue;
    public int DebuggerStatusCalls { get; private set; }
    public Task<DebuggerStatusReply> DebuggerStatusAsync(int processId, CancellationToken ct = default) =>
        Task.FromResult(new DebuggerStatusReply { Attached = DebuggerStatusCalls++ >= DebuggerAttachesAfter });
    /// <summary>Reply for Snapshot calls. The requests are kept in <see cref="SnapshotRequests"/>.</summary>
    public SnapshotReply Snapshot { get; set; } = new();
    public List<SnapshotRequest> SnapshotRequests { get; } = [];
    public Task<SnapshotReply> SnapshotAsync(SnapshotRequest request, CancellationToken ct = default)
    {
        SnapshotRequests.Add(request);
        return Task.FromResult(Snapshot);
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
