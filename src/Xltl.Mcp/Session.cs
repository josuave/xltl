using System.Runtime.Versioning;

namespace Xltl.Mcp;

/// <summary>A problem the model can fix, such as a stale ref. Reported as a tool error with this message.</summary>
internal sealed class ToolException(string message) : Exception(message);

/// <summary>An app launched in this session, with the variable name it has in generated code.</summary>
internal sealed record TrackedApp(App App, string Variable, string FileName);

/// <summary>
/// The server's state: one sandbox (Windows allows one per machine), the apps launched in it, the latest snapshot
/// whose refs tools act on, and the recorded test code. Tool calls run one at a time.
/// </summary>
internal sealed class Session(ServerOptions options, Func<SandboxOptions, CancellationToken, Task<WindowsSandbox>> startSandbox) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<TrackedApp> _apps = [];
    private readonly Dictionary<UiNode, GeneratedLocator> _locators = [];
    private WindowsSandbox? _sandbox;

    public ServerOptions Options { get; } = options;
    public TestRecorder Recorder { get; } = new();
    public WindowsSandbox? Sandbox => _sandbox;
    public IReadOnlyList<TrackedApp> Apps => _apps;
    public UiSnapshot? LastSnapshot { get; private set; }
    public SnapshotScope? LastScope { get; private set; }
    public string? TracePath { get; set; }

    /// <summary>What the latest sandbox was started with. Kept after it stops, for the generated test's fixture.</summary>
    public SandboxOptions? StartedWith { get; private set; }

    [SupportedOSPlatform("windows")]
    public static Session Create(ServerOptions options) =>
        new(options, (o, ct) => WindowsSandbox.StartAsync(o, ct));

    /// <summary>Runs one tool call at a time: the sandbox, its UI and the refs are shared state.</summary>
    public async Task<T> ExclusiveAsync<T>(Func<Task<T>> body, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await body(); }
        finally { _gate.Release(); }
    }

    /// <summary>The running sandbox, booting one with the server's options first if there is none.</summary>
    public async Task<WindowsSandbox> EnsureSandboxAsync(IProgress<string>? progress, CancellationToken ct) =>
        _sandbox ?? await StartAsync(null, progress, ct);

    /// <summary>Boots a sandbox. Fails if this session already has one: stop it first.</summary>
    public async Task<WindowsSandbox> StartAsync(Action<SandboxOptions>? configure, IProgress<string>? progress, CancellationToken ct)
    {
        if (_sandbox is not null) throw new ToolException("A sandbox is already running in this session. Call sandbox_stop first to start a new one.");
        var artifacts = Path.Combine(Options.OutputDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var o = Options.ToSandboxOptions(artifacts);
        o.MappedFolders.AddRange(Options.MappedFolders);
        configure?.Invoke(o);

        progress?.Report("Booting Windows Sandbox (usually 20 to 60 seconds)...");
        using var heartbeat = new CancellationTokenSource();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var beats = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), heartbeat.Token);
                    progress?.Report($"Still booting Windows Sandbox ({clock.Elapsed.TotalSeconds:0} s)...");
                }
            }
            catch (OperationCanceledException) { }
        });
        try
        {
            _sandbox = await startSandbox(o, ct);
            StartedWith = o;
        }
        finally
        {
            await heartbeat.CancelAsync();
            await beats;
        }
        progress?.Report("Sandbox ready.");
        return _sandbox;
    }

    public async Task StopAsync()
    {
        var sandbox = _sandbox;
        _sandbox = null;
        ForgetApps();
        TracePath = null;
        if (sandbox is not null) await sandbox.DisposeAsync();
    }

    /// <summary>Forgets launched apps and the snapshot (after a reset or stop, they are gone).</summary>
    public void ForgetApps()
    {
        _apps.Clear();
        LastSnapshot = null;
        LastScope = null;
        _locators.Clear();
    }

    public TrackedApp Track(App app, string fileName)
    {
        var variable = _apps.Count == 0 ? "app" : $"app{_apps.Count + 1}";
        var tracked = new TrackedApp(app, variable, fileName);
        _apps.Add(tracked);
        return tracked;
    }

    /// <summary>The app a snapshot defaults to: the one last snapshotted, else the last launched.</summary>
    public TrackedApp? CurrentApp =>
        LastScope?.App is { } last ? _apps.FirstOrDefault(a => a.App == last) ?? _apps.LastOrDefault() : _apps.LastOrDefault();

    /// <summary>Resolves what to snapshot: an app by process id, the desktop, or the current app.</summary>
    public SnapshotScope ScopeFor(int? processId, bool desktop)
    {
        var sandbox = _sandbox ?? throw new ToolException("No sandbox is running. Call sandbox_start or app_launch first.");
        if (desktop) return DesktopScope(sandbox);
        if (processId is { } pid)
        {
            var app = _apps.FirstOrDefault(a => a.App.ProcessId == pid)
                      ?? throw new ToolException($"No app with process id {pid} was launched in this session. Launched: {DescribeApps()}.");
            return AppScope(app);
        }
        return CurrentApp is { } current ? AppScope(current) : DesktopScope(sandbox);
    }

    private static SnapshotScope DesktopScope(WindowsSandbox sandbox) =>
        new(null, "Sandbox.Desktop", "the sandbox desktop", sandbox.Desktop);

    private static SnapshotScope AppScope(TrackedApp app) =>
        new(app.App, app.Variable, $"{app.FileName} (process {app.App.ProcessId})", null);

    public string DescribeApps() =>
        _apps.Count == 0 ? "none" : string.Join(", ", _apps.Select(a => $"{a.FileName} ({a.App.ProcessId})"));

    /// <summary>Takes a snapshot and makes its refs the ones tools act on.</summary>
    public async Task<UiSnapshot> SnapshotAsync(SnapshotScope scope, CancellationToken ct)
    {
        var snapshot = scope.App is { } app
            ? await app.SnapshotAsync(Options.Snapshot, ct)
            : await scope.Desktop!.SnapshotAsync(Options.Snapshot with { MaxDepth = Math.Min(Options.Snapshot.MaxDepth, 12) }, ct);
        LastSnapshot = snapshot;
        LastScope = scope;
        _locators.Clear();
        return snapshot;
    }

    /// <summary>The element a ref names in the latest snapshot.</summary>
    public UiNode Resolve(string reference)
    {
        if (LastSnapshot is null) throw new ToolException("There is no snapshot yet. Call ui_snapshot first, then use the refs it shows.");
        return LastSnapshot.Find(reference)
               ?? throw new ToolException($"Ref '{reference}' is not in the latest snapshot. Refs change with every snapshot: call ui_snapshot and use a ref from it.");
    }

    /// <summary>The best locator for a snapshot element, checked against the live UI. Cached until the next snapshot.</summary>
    public async Task<GeneratedLocator> LocatorForAsync(UiNode node, CancellationToken ct)
    {
        if (_locators.TryGetValue(node, out var cached)) return cached;
        var generated = await LocatorGenerator.GenerateAsync(node, LastScope!, ct);
        if (!generated.Stable) await EnsureStillThereAsync(node, ct);
        return _locators[node] = generated;
    }

    /// <summary>A positional locator can silently point at another element once the UI changes: refuse that.</summary>
    private static async Task EnsureStillThereAsync(UiNode node, CancellationToken ct)
    {
        ElementInfo actual;
        try
        {
            actual = await node.Locator.InfoAsync(new LocatorOptions { Timeout = TimeSpan.FromSeconds(1) }, ct);
        }
        catch (XltlException)
        {
            throw Stale(node);
        }
        if (actual.ControlType != node.Element.ControlType || actual.Name != node.Element.Name || actual.AutomationId != node.Element.AutomationId)
            throw Stale(node);
    }

    private static ToolException Stale(UiNode node) =>
        new($"The UI changed since the snapshot: {node} is no longer where it was. Call ui_snapshot and use a fresh ref.");

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _gate.Dispose();
    }
}
