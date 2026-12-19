using System.Xml.Linq;
using Xunit;
using FakeBackend = Xltl.Tests.WindowsSandboxTests.FakeBackend;

namespace Xltl.Tests;

public class DebuggingTests : IDisposable
{
    private readonly string _agentDir = Directory.CreateTempSubdirectory("xltl-agent-").FullName;
    private readonly string _artifacts = Directory.CreateTempSubdirectory("xltl-out-").FullName;
    private readonly string _tools = Directory.CreateTempSubdirectory("xltl-msvsmon-").FullName;

    public DebuggingTests()
    {
        File.WriteAllText(Path.Combine(_agentDir, "Xltl.Agent.exe"), "");
        File.WriteAllText(Path.Combine(_tools, "msvsmon.exe"), "");
    }

    public void Dispose()
    {
        foreach (var d in new[] { _agentDir, _artifacts, _tools })
            try { Directory.Delete(d, true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private SandboxOptions Options(bool debug = true, params IDebuggerAttacher[] attachers)
    {
        var o = new SandboxOptions { AgentPath = _agentDir, ArtifactsPath = _artifacts, StartTimeout = TimeSpan.FromSeconds(10) };
        o.Debugging.Enabled = () => debug;
        o.Debugging.RemoteToolsPath = _tools;
        o.Debugging.Attachers.Clear();
        foreach (var a in attachers) o.Debugging.Attachers.Add(a);
        return o;
    }

    private static Task<WindowsSandbox> Start(SandboxOptions o, FakeBackend backend, FakeAgent? agent = null) =>
        WindowsSandbox.StartAsync(o, backend, (_, _) => agent ?? new FakeAgent(), default);

    private sealed class Recorder(bool result = false, Exception? error = null) : IDebuggerAttacher
    {
        public List<DebugTarget> Targets { get; } = [];

        public Task<bool> AttachAsync(DebugTarget target, CancellationToken cancellationToken)
        {
            Targets.Add(target);
            return error is null ? Task.FromResult(result) : Task.FromException<bool>(error);
        }
    }

    [Fact]
    public async Task Off_maps_no_remote_tools_and_attaches_nothing()
    {
        var backend = new FakeBackend();
        var attacher = new Recorder(true);
        await using var sbx = await Start(Options(debug: false, attacher), backend);

        Assert.Null(sbx.RemoteDebuggerAddress);
        Assert.DoesNotContain(WsbConfig.GuestRemoteToolsDir, backend.Config);
        await sbx.LaunchAsync("app.exe", waitForWindow: false);
        Assert.Empty(attacher.Targets);
        Assert.False(await sbx.AttachDebuggerAsync(42));
    }

    [Fact]
    public async Task On_maps_remote_tools_read_only_and_starts_msvsmon()
    {
        var backend = new FakeBackend();
        var o = Options();
        o.Debugging.Port = 4100;
        await using var sbx = await Start(o, backend);

        Assert.Equal("172.20.0.2:4100", sbx.RemoteDebuggerAddress);
        var folder = XElement.Parse(backend.Config).Descendants("MappedFolder")
            .Single(f => f.Element("SandboxFolder")!.Value == WsbConfig.GuestRemoteToolsDir);
        Assert.Equal(Path.GetFullPath(_tools), folder.Element("HostFolder")!.Value);
        Assert.Equal("true", folder.Element("ReadOnly")!.Value);

        var script = File.ReadAllText(Path.Combine(Path.GetTempPath(), "xltl", sbx.Id, "bootstrap.cmd"));
        Assert.Contains($@"{WsbConfig.GuestRemoteToolsDir}\msvsmon.exe"" /noauth /anyuser", script);
        Assert.Contains("/port 4100", script);
        Assert.Contains("localport=4100,4099 remoteip=localsubnet", script);
        // msvsmon starts before the agent, so it is listening by the time the handshake completes.
        Assert.True(script.IndexOf("msvsmon.exe", StringComparison.Ordinal) < script.IndexOf("Xltl.Agent.exe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task On_without_msvsmon_continues_without_debugging()
    {
        var backend = new FakeBackend();
        var o = Options();
        o.Debugging.RemoteToolsPath = _agentDir;
        await using var sbx = await Start(o, backend);

        Assert.Null(sbx.RemoteDebuggerAddress);
        Assert.Contains("has no msvsmon.exe", File.ReadAllText(Path.Combine(_artifacts, "xltl.log")));
    }

    [Fact]
    public async Task Launch_tries_attachers_in_order_until_one_attaches()
    {
        var failing = new Recorder(error: new InvalidOperationException("boom"));
        var declining = new Recorder(false);
        var attaching = new Recorder(true);
        var never = new Recorder(true);
        await using var sbx = await Start(Options(true, failing, declining, attaching, never), new FakeBackend());

        await sbx.LaunchAsync("app.exe", "--x", waitForWindow: false);

        var target = Assert.Single(attaching.Targets);
        Assert.Equal((42, "app.exe", "--x", "172.20.0.2:4026"), (target.ProcessId, target.FileName, target.Arguments, target.RemoteDebuggerAddress));
        Assert.Same(sbx, target.Sandbox);
        Assert.Single(failing.Targets);
        Assert.Single(declining.Targets);
        Assert.Empty(never.Targets);
        Assert.Contains("boom", File.ReadAllText(Path.Combine(_artifacts, "xltl.log")));
    }

    [Fact]
    public async Task ShouldAttach_filters_launches()
    {
        var attacher = new Recorder(true);
        var o = Options(true, attacher);
        o.Debugging.ShouldAttach = t => t.FileName == "wanted.exe";
        await using var sbx = await Start(o, new FakeBackend());

        await sbx.LaunchAsync("other.exe", waitForWindow: false);
        await sbx.LaunchAsync("wanted.exe", waitForWindow: false);

        Assert.Equal("wanted.exe", Assert.Single(attacher.Targets).FileName);
    }

    [Fact]
    public async Task Hung_attacher_times_out_and_the_next_one_runs()
    {
        var hung = DebuggerAttacher.Create((_, _) => new TaskCompletionSource<bool>().Task);
        var next = new Recorder(true);
        var o = Options(true, hung, next);
        o.Debugging.AttachTimeout = TimeSpan.FromMilliseconds(100);
        await using var sbx = await Start(o, new FakeBackend());

        Assert.True(await sbx.AttachDebuggerAsync(7));
        Assert.Equal(7, Assert.Single(next.Targets).ProcessId);
    }

    [Fact]
    public async Task No_attacher_logs_how_to_attach_by_hand()
    {
        await using var sbx = await Start(Options(true, new Recorder(false)), new FakeBackend());

        Assert.False(await sbx.AttachDebuggerAsync(7));
        Assert.Contains("Attach by hand to 172.20.0.2:4026", File.ReadAllText(Path.Combine(_artifacts, "xltl.log")));
    }

    [Fact]
    public async Task When_runs_the_attacher_only_if_the_condition_holds()
    {
        var inner = new Recorder(true);
        var when = DebuggerAttacher.When(t => t.ProcessId == 2, inner);
        await using var sbx = await Start(Options(true, when), new FakeBackend());

        Assert.False(await sbx.AttachDebuggerAsync(1));
        Assert.True(await sbx.AttachDebuggerAsync(2));
        Assert.Equal(2, Assert.Single(inner.Targets).ProcessId);
    }

    [Fact]
    public async Task WaitForManualAttach_returns_once_the_guest_sees_a_debugger()
    {
        var agent = new FakeAgent { DebuggerAttachesAfter = 2 };
        await using var sbx = await Start(Options(true, DebuggerAttacher.WaitForManualAttach(TimeSpan.FromSeconds(10))), new FakeBackend(), agent);

        Assert.True(await sbx.AttachDebuggerAsync(42));
        Assert.Equal(3, agent.DebuggerStatusCalls);
    }

    [Fact]
    public async Task WaitForManualAttach_gives_up_after_its_timeout()
    {
        await using var sbx = await Start(Options(true, DebuggerAttacher.WaitForManualAttach(TimeSpan.FromMilliseconds(200))), new FakeBackend());

        Assert.False(await sbx.AttachDebuggerAsync(42));
    }

    [Fact]
    public async Task VisualStudioAttacher_declines_off_Windows()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var sbx = await Start(Options(), new FakeBackend());
        Assert.False(await new VisualStudioAttacher().AttachAsync(new DebugTarget(sbx, 1, "a.exe", "", "x:1"), default));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("0", false)]
    [InlineData("FALSE", false)]
    public void XLTL_DEBUG_overrides_the_debugger_check(string value, bool expected)
    {
        var old = Environment.GetEnvironmentVariable(DebugOptions.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(DebugOptions.EnvironmentVariable, value);
            Assert.Equal(expected, DebugOptions.IsRequested());
        }
        finally
        {
            Environment.SetEnvironmentVariable(DebugOptions.EnvironmentVariable, old);
        }
    }

    [Fact]
    public void Default_attacher_is_Visual_Studio() =>
        Assert.IsType<VisualStudioAttacher>(Assert.Single(new DebugOptions().Attachers));

    [Fact]
    public void Bootstrap_without_debugging_has_no_msvsmon() =>
        Assert.DoesNotContain("msvsmon", WsbConfig.BootstrapScript());
}
