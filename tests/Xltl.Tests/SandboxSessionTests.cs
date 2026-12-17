using Xunit;

namespace Xltl.Tests;

public class SandboxSessionTests : IDisposable
{
    private readonly string _agentDir = Directory.CreateTempSubdirectory("xltl-agent-").FullName;
    private readonly string _artifacts = Directory.CreateTempSubdirectory("xltl-out-").FullName;
    private readonly FakeAgent _agent = new() { Png = [1, 2, 3] };

    public SandboxSessionTests() => File.WriteAllText(Path.Combine(_agentDir, "Xltl.Agent.exe"), "");

    private sealed class FakeSession(SandboxSessionTests t, TraceMode trace, string? skip = null) : SandboxSession
    {
        public int Launches { get; private set; }
        public override string? SkipReason => skip;

        protected override SandboxOptions CreateOptions() =>
            new() { AgentPath = t._agentDir, ArtifactsPath = t._artifacts, Trace = trace, StartTimeout = TimeSpan.FromSeconds(10) };

        protected override Task<WindowsSandbox> LaunchAsync(CancellationToken cancellationToken)
        {
            Launches++;
            return WindowsSandbox.StartAsync(CreateOptions(), new WindowsSandboxTests.FakeBackend(), (_, _) => t._agent, cancellationToken);
        }
    }

    [Fact]
    public async Task Skipped_session_launches_nothing()
    {
        await using var session = new FakeSession(this, TraceMode.Off, "no sandbox here");
        await session.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, session.Launches);
        Assert.False(session.IsRunning);
        Assert.Contains("no sandbox here", Assert.Throws<InvalidOperationException>(() => session.Sandbox).Message);
    }

    [Fact]
    public async Task Start_is_idempotent_and_dispose_stops()
    {
        var session = new FakeSession(this, TraceMode.Off);
        await session.StartAsync(TestContext.Current.CancellationToken);
        await session.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, session.Launches);
        Assert.True(session.IsRunning);
        await session.DisposeAsync();
        Assert.False(session.IsRunning);
    }

    [Fact]
    public async Task Passing_test_resets_and_discards_retained_trace()
    {
        await using var session = new FakeSession(this, TraceMode.RetainOnFailure);
        await session.StartAsync(TestContext.Current.CancellationToken);
        var scope = session.BeginTest("passes");
        Assert.True(session.Sandbox.Tracing.IsRecording);

        await scope.EndAsync(null, _ => { });

        Assert.False(session.Sandbox.Tracing.IsRecording);
        Assert.Equal(1, _agent.Resets);
        Assert.Empty(Directory.GetFiles(_artifacts, "passes*"));
    }

    [Fact]
    public async Task Failing_test_saves_trace_and_screenshot_then_resets()
    {
        await using var session = new FakeSession(this, TraceMode.RetainOnFailure);
        await session.StartAsync(TestContext.Current.CancellationToken);
        var log = new List<string>();
        var scope = session.BeginTest("fails");

        await scope.EndAsync("boom", log.Add);
        await scope.EndAsync("again", log.Add); // only the first call counts

        Assert.True(File.Exists(Path.Combine(_artifacts, "fails.trace.zip")));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(_artifacts, "fails.png")));
        Assert.Equal(1, _agent.Resets);
        Assert.Contains(log, l => l.Contains("trace saved"));
    }

    [Fact]
    public async Task Broken_screenshot_still_resets()
    {
        _agent.ScreenshotError = new InvalidOperationException("agent gone");
        await using var session = new FakeSession(this, TraceMode.Off);
        await session.StartAsync(TestContext.Current.CancellationToken);
        var log = new List<string>();

        await session.BeginTest("broken").EndAsync("boom", log.Add);

        Assert.Equal(1, _agent.Resets);
        Assert.Contains(log, l => l.Contains("screenshot not saved: agent gone"));
    }

    [Fact]
    public async Task Trace_override_and_unique_artifact_names()
    {
        await using var session = new FakeSession(this, TraceMode.Off);
        await session.StartAsync(TestContext.Current.CancellationToken);

        var a = session.BeginTest("same/name", TraceMode.On);
        Assert.True(session.Sandbox.Tracing.IsRecording);
        await a.EndAsync(null, _ => { });
        var b = session.BeginTest("same/name");
        Assert.False(session.Sandbox.Tracing.IsRecording);
        await b.EndAsync(null, _ => { });

        Assert.Equal("samename", a.ArtifactName);
        Assert.Equal("samename (2)", b.ArtifactName);
        Assert.True(File.Exists(Path.Combine(_artifacts, "samename.trace.zip")));
    }

    public void Dispose()
    {
        Directory.Delete(_agentDir, true);
        Directory.Delete(_artifacts, true);
        GC.SuppressFinalize(this);
    }
}
