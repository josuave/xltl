using Xunit;

namespace Xltl.Tests;

public class WindowsSandboxTests : IDisposable
{
    private readonly string _agentDir = Directory.CreateTempSubdirectory("xltl-agent-").FullName;
    private readonly string _artifacts = Directory.CreateTempSubdirectory("xltl-out-").FullName;

    public WindowsSandboxTests() => File.WriteAllText(Path.Combine(_agentDir, "Xltl.Agent.exe"), "");

    private SandboxOptions Options() => new() { AgentPath = _agentDir, ArtifactsPath = _artifacts, StartTimeout = TimeSpan.FromSeconds(10) };

    [Fact]
    public async Task Launch_starts_connects_handshakes_and_runs_setup()
    {
        var backend = new FakeBackend();
        var setupRan = false;
        var o = Options();
        o.Setup = _ => { setupRan = true; return Task.CompletedTask; };
        Uri? address = null;
        string? token = null;

        await using (var sbx = await WindowsSandbox.StartAsync(o, backend, (a, t) => { address = a; token = t; return new FakeAgent(); }, default))
        {
            Assert.Equal(["start", "connect", "ip"], backend.Calls);
            Assert.Equal(new Uri("http://172.20.0.2:50555"), address);
            Assert.True(setupRan);
            Assert.Contains("bootstrap.cmd", backend.Config);
            Assert.False(string.IsNullOrEmpty(token));
            Assert.Equal(token, File.ReadAllText(Path.Combine(StagingDir(sbx), WsbConfig.TokenFileName)));
        }
        Assert.Equal("stop", backend.Calls[^1]);
    }

    [Fact]
    public async Task Version_mismatch_stops_the_sandbox()
    {
        var backend = new FakeBackend();
        var ex = await Assert.ThrowsAsync<SandboxException>(() =>
            WindowsSandbox.StartAsync(Options(), backend, (_, _) => new FakeAgent { Version = "9.9.9" }, default));
        Assert.Contains("does not match", ex.Message);
        Assert.Equal("stop", backend.Calls[^1]);
    }

    [Fact]
    public async Task Missing_agent_fails_before_starting()
    {
        var backend = new FakeBackend();
        var o = Options();
        o.AgentPath = Path.Combine(_agentDir, "nope");
        await Assert.ThrowsAsync<SandboxException>(() => WindowsSandbox.StartAsync(o, backend, (_, _) => new FakeAgent(), default));
        Assert.Empty(backend.Calls);
    }

    private static string StagingDir(WindowsSandbox s) => Path.Combine(Path.GetTempPath(), "xltl", s.Id);

    [Fact]
    public async Task Failed_launch_removes_staging_dir()
    {
        var backend = new FakeBackend();
        await Assert.ThrowsAsync<SandboxException>(() =>
            WindowsSandbox.StartAsync(Options(), backend, (_, _) => new FakeAgent { Version = "9.9.9" }, default));
        var staging = System.Xml.Linq.XElement.Parse(backend.Config).Descendants("HostFolder").First().Value;
        Assert.False(Directory.Exists(staging));
    }

    [Fact]
    public async Task LaunchAsync_waits_for_the_first_window()
    {
        var agent = new FakeAgent().Returns([], [], [FakeAgent.El("Notes")]);
        await using var sbx = await WindowsSandbox.StartAsync(Options(), new FakeBackend(), (_, _) => agent, default);

        var app = await sbx.LaunchAsync("notes.exe");

        Assert.Equal(42, app.ProcessId);
        Assert.Equal(3, agent.Selectors.Count);
        var step = Assert.Single(agent.Selectors[^1].Steps);
        Assert.Equal((Protocol.SelectorKind.TopWindow, 0), (step.Kind, step.Nth)); // first window, not strict
    }

    [Fact]
    public async Task LaunchAsync_fails_when_no_window_appears()
    {
        var o = Options();
        o.LaunchTimeout = TimeSpan.FromMilliseconds(300);
        await using var sbx = await WindowsSandbox.StartAsync(o, new FakeBackend(), (_, _) => new FakeAgent(), default);

        var e = await Assert.ThrowsAsync<XltlTimeoutException>(() => sbx.LaunchAsync("tool.exe"));

        Assert.Contains("tool.exe (process 42) showed no window", e.Message);
        Assert.Contains("waitForWindow: false", e.Message);
    }

    [Fact]
    public async Task LaunchAsync_can_skip_the_window_wait()
    {
        var agent = new FakeAgent();
        await using var sbx = await WindowsSandbox.StartAsync(Options(), new FakeBackend(), (_, _) => agent, default);

        await sbx.LaunchAsync("cmd.exe", "/c exit", waitForWindow: false);

        Assert.Empty(agent.Selectors);
    }

    public void Dispose()
    {
        Directory.Delete(_agentDir, true);
        Directory.Delete(_artifacts, true);
    }

    [Fact]
    public async Task Start_timeout_names_the_stuck_step_and_logs_it()
    {
        var backend = new FakeBackend { HangOn = "ip" };
        var o = Options();
        o.StartTimeout = TimeSpan.FromMilliseconds(300);

        var ex = await Assert.ThrowsAsync<SandboxException>(() => WindowsSandbox.StartAsync(o, backend, (_, _) => new FakeAgent(), default));

        Assert.Contains("stuck at: waiting for the sandbox's IP address", ex.Message);
        Assert.Equal("stop", backend.Calls[^1]);
        var log = File.ReadAllText(Path.Combine(_artifacts, "xltl.log"));
        Assert.Contains("wsb start", log);
        Assert.Contains("start timed out", log);
    }

    [Fact]
    public async Task Setup_that_never_finishes_times_out_with_a_clear_message()
    {
        var backend = new FakeBackend();
        var o = Options();
        o.SetupTimeout = TimeSpan.FromMilliseconds(200);
        o.Setup = _ => Task.Delay(Timeout.Infinite, TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<SandboxException>(() => WindowsSandbox.StartAsync(o, backend, (_, _) => new FakeAgent(), default));

        Assert.Contains("SandboxOptions.Setup did not finish", ex.Message);
        Assert.Equal("stop", backend.Calls[^1]);
    }

    [Fact]
    public async Task Stuck_stop_does_not_hang_dispose()
    {
        var backend = new FakeBackend();
        var before = WindowsSandbox.StopTimeout;
        WindowsSandbox.StopTimeout = TimeSpan.FromMilliseconds(200);
        try
        {
            var sbx = await WindowsSandbox.StartAsync(Options(), backend, (_, _) => new FakeAgent(), default);
            backend.HangOn = "stop";
            await sbx.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal("stop", backend.Calls[^1]);
        }
        finally
        {
            WindowsSandbox.StopTimeout = before;
        }
    }

    internal sealed class FakeBackend : ISandboxBackend
    {
        public List<string> Calls { get; } = [];
        public string Config { get; private set; } = "";
        /// <summary>Call name ("start", "connect", "ip", "stop") that never returns, ignoring cancellation, like a stuck wsb.exe.</summary>
        public string? HangOn { get; set; }

        private Task Do(string call)
        {
            Calls.Add(call);
            return HangOn == call ? new TaskCompletionSource().Task : Task.CompletedTask;
        }

        public Task StartAsync(string id, string configXml, CancellationToken ct) { Config = configXml; return Do("start"); }
        public Task ConnectAsync(string id, CancellationToken ct) => Do("connect");
        public async Task<string?> GetIpAsync(string id, CancellationToken ct)
        {
            if (HangOn == "ip") { Calls.Add("ip"); await Task.Delay(Timeout.Infinite, ct); }
            await Do("ip");
            return "172.20.0.2";
        }
        public Task StopAsync(string id, CancellationToken ct) => Do("stop");
    }
}
