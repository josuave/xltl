using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xltl;

/// <summary>
/// Records actions and assertions with timings, locators, results and before/after screenshots,
/// and writes them as a trace zip with a static HTML viewer. Like Playwright's <c>context.tracing</c>.
/// </summary>
/// <remarks>
/// Open a trace by extracting the zip and opening <c>index.html</c>, or by dropping the zip onto any copy of that page.
/// Tracing never fails a test: screenshot errors are recorded on the event and ignored.
/// </remarks>
public sealed class Tracing
{
    internal const string ViewerResource = "Xltl.TraceViewer.html";
    private static readonly TimeSpan ScreenshotBudget = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Func<CancellationToken, Task<byte[]>> _screenshot;
    private readonly Lock _gate = new();
    private Session? _session;

    internal Tracing(IAgentConnection agent) : this(ct => agent.ScreenshotAsync(null, ct)) { }

    internal Tracing(Func<CancellationToken, Task<byte[]>> screenshot) => _screenshot = screenshot;

    /// <summary>Capture a full-screen PNG before and after each action and after each assertion. Default true.</summary>
    public bool Screenshots { get; set; } = true;

    /// <summary>True between <see cref="Start"/> and <see cref="StopAsync"/> or <see cref="Discard"/>.</summary>
    public bool IsRecording => _session is not null;

    /// <summary>Starts a new trace, dropping any trace in progress.</summary>
    public void Start(string? title = null)
    {
        lock (_gate) _session = new Session(title ?? "trace");
    }

    /// <summary>Stops recording and writes the trace zip. <paramref name="error"/> marks the trace as failed.</summary>
    /// <returns>The zip path.</returns>
    public async Task<string> StopAsync(string zipPath, string? error = null, CancellationToken cancellationToken = default)
    {
        Session s;
        lock (_gate)
        {
            s = _session ?? throw new InvalidOperationException("Tracing was not started.");
            _session = null;
        }
        await WriteAsync(s, zipPath, error, cancellationToken);
        return zipPath;
    }

    /// <summary>Stops recording without writing anything.</summary>
    public void Discard()
    {
        lock (_gate) _session = null;
    }

    /// <summary>Groups the actions run until the returned scope is disposed, like Playwright's <c>test.step</c>.</summary>
    public IDisposable Group(string title)
    {
        var s = _session;
        if (s is null) return NoopScope.Instance;
        var ev = s.Begin("group", title, null);
        s.Groups.Push(ev.Id);
        return new GroupScope(s, ev);
    }

    internal async Task<T> RecordAsync<T>(string kind, string title, Locator? locator, bool before,
        Func<Func<Protocol.ElementInfo, Task>, Task<T>> body, CancellationToken ct)
    {
        var s = _session;
        if (s is null) return await body(static _ => Task.CompletedTask);

        var ev = s.Begin(kind, title, locator?.ToString());
        // Actions report the resolved element just before they act, so the "before" shot shows the target state.
        async Task Resolved(Protocol.ElementInfo el)
        {
            if (el.Bounds is { } b) ev.Bounds = new TraceRect(b.X, b.Y, b.Width, b.Height);
            if (before) ev.Before = await CaptureAsync(s, ev, "before", ct);
        }
        try
        {
            var result = await body(Resolved);
            ev.After = await CaptureAsync(s, ev, "after", ct);
            s.End(ev, null);
            return result;
        }
        catch (Exception e)
        {
            ev.After = await CaptureAsync(s, ev, "after", CancellationToken.None);
            s.End(ev, e);
            throw;
        }
    }

    internal Task RecordAsync(string kind, string title, Locator? locator, bool before,
        Func<Func<Protocol.ElementInfo, Task>, Task> body, CancellationToken ct) =>
        RecordAsync<bool>(kind, title, locator, before, async r => { await body(r); return true; }, ct);

    private async Task<string?> CaptureAsync(Session s, TraceEvent ev, string which, CancellationToken ct)
    {
        if (!Screenshots) return null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(ScreenshotBudget);
            var png = await _screenshot(cts.Token);
            if (png.Length == 0) return null;
            var name = $"screenshots/{ev.Id:D4}-{which}.png";
            lock (s.Files) s.Files[name] = png;
            return name;
        }
        catch (Exception e)
        {
            ev.Warnings ??= [];
            ev.Warnings.Add($"{which} screenshot failed: {e.Message}");
            return null;
        }
    }

    private static async Task WriteAsync(Session s, string zipPath, string? error, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(zipPath));
        if (dir is not null) Directory.CreateDirectory(dir);

        var model = new TraceFile(
            Version: 1,
            Title: s.Title,
            StartTime: s.StartTime,
            DurationMs: s.Clock.Elapsed.TotalMilliseconds,
            Status: error is null ? "passed" : "failed",
            Error: error,
            Events: [.. s.Events]);
        var json = JsonSerializer.Serialize(model, Json);

        var tmp = zipPath + ".tmp";
        await using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            await AddAsync(zip, "trace.json", System.Text.Encoding.UTF8.GetBytes(json), CompressionLevel.Optimal, ct);
            await AddAsync(zip, "trace.js", System.Text.Encoding.UTF8.GetBytes($"window.XLTL_TRACE = {json};\n"), CompressionLevel.Optimal, ct);
            await AddAsync(zip, "index.html", ViewerHtml(), CompressionLevel.Optimal, ct);
            KeyValuePair<string, byte[]>[] files;
            lock (s.Files) files = [.. s.Files];
            foreach (var (name, bytes) in files)
                await AddAsync(zip, name, bytes, CompressionLevel.NoCompression, ct); // PNG is already compressed
        }
        File.Move(tmp, zipPath, overwrite: true);
    }

    private static async Task AddAsync(ZipArchive zip, string name, byte[] content, CompressionLevel level, CancellationToken ct)
    {
        await using var e = zip.CreateEntry(name, level).Open();
        await e.WriteAsync(content, ct);
    }

    internal static byte[] ViewerHtml()
    {
        using var stream = typeof(Tracing).Assembly.GetManifestResourceStream(ViewerResource)
                           ?? throw new InvalidOperationException("Trace viewer resource missing.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private sealed class Session(string title)
    {
        private int _nextId;
        public string Title { get; } = title;
        public DateTimeOffset StartTime { get; } = DateTimeOffset.UtcNow;
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public List<TraceEvent> Events { get; } = [];
        public Dictionary<string, byte[]> Files { get; } = [];
        public Stack<int> Groups { get; } = new();

        public TraceEvent Begin(string kind, string title, string? locator)
        {
            var ev = new TraceEvent
            {
                Id = Interlocked.Increment(ref _nextId),
                Kind = kind,
                Title = title,
                Locator = locator,
                StartMs = Clock.Elapsed.TotalMilliseconds,
            };
            lock (Events)
            {
                ev.Parent = Groups.TryPeek(out var p) ? p : null;
                Events.Add(ev);
            }
            return ev;
        }

        public void End(TraceEvent ev, Exception? e)
        {
            ev.DurationMs = Clock.Elapsed.TotalMilliseconds - ev.StartMs;
            if (e is not null) ev.Error = $"{e.GetType().Name}: {e.Message}";
        }
    }

    private sealed class GroupScope(Session s, TraceEvent ev) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            lock (s.Events) if (s.Groups.TryPeek(out var top) && top == ev.Id) s.Groups.Pop();
            s.End(ev, null);
        }
    }

    private sealed class NoopScope : IDisposable
    {
        public static readonly NoopScope Instance = new();
        public void Dispose() { }
    }
}

internal sealed record TraceFile(int Version, string Title, DateTimeOffset StartTime, double DurationMs,
    string Status, string? Error, List<TraceEvent> Events);

internal sealed record TraceRect(double X, double Y, double Width, double Height);

internal sealed class TraceEvent
{
    public int Id { get; init; }
    public int? Parent { get; set; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public string? Locator { get; init; }
    public double StartMs { get; init; }
    public double DurationMs { get; set; }
    public string? Error { get; set; }
    public TraceRect? Bounds { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
    public List<string>? Warnings { get; set; }
}
