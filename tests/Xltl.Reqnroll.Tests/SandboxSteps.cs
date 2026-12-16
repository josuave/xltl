using Reqnroll;
using Xltl.Protocol;
using Xltl.Reqnroll;

[assembly: XltlSandbox(typeof(Xltl.Reqnroll.Tests.FakeSandboxFactory))]
// One sandbox at a time: scenarios must not run in parallel.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace Xltl.Reqnroll.Tests;

using ElementInfo = Xltl.Protocol.ElementInfo;

/// <summary>Launches a real <see cref="WindowsSandbox"/> over a fake backend/agent, so the
/// full Reqnroll lifecycle runs on any OS. State is static so steps can assert on it.</summary>
public sealed class FakeSandboxFactory : IXltlSandboxFactory
{
    internal static FakeAgent Agent { get; } = new();
    public static string Artifacts { get; } = Directory.CreateTempSubdirectory("xltl-reqnroll-artifacts-").FullName;
    public static List<string> HookLog { get; } = [];

    public async Task<WindowsSandbox> StartAsync(CancellationToken ct = default)
    {
        var agentDir = Directory.CreateTempSubdirectory("xltl-reqnroll-agent-").FullName;
        await File.WriteAllTextAsync(Path.Combine(agentDir, "Xltl.Agent.exe"), "", ct);
        var options = new SandboxOptions
        {
            AgentPath = agentDir,
            ArtifactsPath = Artifacts,
            Trace = TraceMode.On,
            StartTimeout = TimeSpan.FromSeconds(10),
        };
        return await WindowsSandbox.StartAsync(options, new FakeBackend(), (_, _) => Agent, ct);
    }

    private sealed class FakeBackend : ISandboxBackend
    {
        public Task StartAsync(string id, string configXml, CancellationToken ct) => Task.CompletedTask;
        public Task ConnectAsync(string id, CancellationToken ct) => Task.CompletedTask;
        public Task<string?> GetIpAsync(string id, CancellationToken ct) => Task.FromResult<string?>("172.20.0.2");
        public Task StopAsync(string id, CancellationToken ct) => Task.CompletedTask;
    }
}

internal sealed class FakeAgent : IAgentConnection
{
    public List<ActRequest> Actions { get; } = [];
    public int Resets { get; private set; }

    public Task<HelloReply> HelloAsync(CancellationToken ct = default) =>
        Task.FromResult(new HelloReply { AgentVersion = typeof(WindowsSandbox).Assembly.GetName().Version!.ToString() });

    public Task<IReadOnlyList<ElementInfo>> QueryAsync(Selector selector, int maxResults, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ElementInfo>>(
            [new ElementInfo { Name = "OK", ControlType = "Button", IsEnabled = true, Bounds = new Rect { X = 10, Y = 10, Width = 80, Height = 24 }, ToggleState = -1 }]);

    public Task<ActReply> ActAsync(ActRequest request, CancellationToken ct = default)
    {
        Actions.Add(request);
        return Task.FromResult(new ActReply());
    }

    public Task<LaunchReply> LaunchAsync(LaunchRequest request, CancellationToken ct = default) =>
        Task.FromResult(new LaunchReply { ProcessId = 42 });
    public Task<RunReply> RunAsync(RunRequest request, CancellationToken ct = default) => Task.FromResult(new RunReply());
    public Task<ResetReply> ResetAsync(CancellationToken ct = default)
    {
        Resets++;
        return Task.FromResult(new ResetReply());
    }
    public Task<byte[]> ScreenshotAsync(Selector? selector, CancellationToken ct = default) =>
        Task.FromResult<byte[]>([1, 2, 3]);
    public Task<byte[]> ReadFileAsync(string path, CancellationToken ct = default) => Task.FromResult(Array.Empty<byte>());
    public Task WriteFileAsync(string path, byte[] content, CancellationToken ct = default) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Records hook ordering relative to xltl's hooks (default order).</summary>
[Binding]
public sealed class UserHooks(XltlContext context)
{
    [BeforeScenario]
    public void Before() => Log($"user-before context={(context.Sandbox is not null)} resets={FakeSandboxFactory.Agent.Resets}");

    [AfterScenario]
    public void After() => Log(
        $"user-after resets={FakeSandboxFactory.Agent.Resets} traces={Directory.GetFiles(FakeSandboxFactory.Artifacts, "*.trace.zip").Length}");

    private static void Log(string entry)
    {
        FakeSandboxFactory.HookLog.Add(entry);
        Console.WriteLine($"hook: {entry}");
    }

    // Runs on assembly unload, after xltl's AfterScenario hooks: the reset and the
    // trace zip (TraceMode.On, one scenario tagged @no-trace) must both have happened.
    [AfterTestRun]
    public static void VerifyLifecycle()
    {
        var traces = Directory.GetFiles(FakeSandboxFactory.Artifacts, "*.trace.zip");
        Console.WriteLine($"hook: after-test-run resets={FakeSandboxFactory.Agent.Resets} traces={traces.Length} log=[{string.Join(" | ", FakeSandboxFactory.HookLog)}]");
        if (FakeSandboxFactory.Agent.Resets != 2)
            throw new InvalidOperationException($"Expected 2 resets, saw {FakeSandboxFactory.Agent.Resets}.");
        if (traces.Length != 1)
            throw new InvalidOperationException($"Expected 1 trace zip, saw {traces.Length} in {FakeSandboxFactory.Artifacts}.");
        // xltl's AfterScenario runs after user After hooks: each user-after must see the resets
        // of earlier scenarios only (0, then 1), never its own.
        var userAfterResets = FakeSandboxFactory.HookLog.Where(e => e.StartsWith("user-after "))
            .Select(e => e.Split(' ')[1]).Order().ToList();
        if (!userAfterResets.SequenceEqual(["resets=0", "resets=1"]))
            throw new InvalidOperationException($"User After hooks ran after xltl's reset: [{string.Join(", ", userAfterResets)}].");
    }
}

[Binding]
public sealed class SandboxSteps(XltlContext context, WindowsSandbox sandbox)
{
    [Given("the sandbox is running")]
    public void GivenTheSandboxIsRunning()
    {
        Assert.NotNull(context.Sandbox);
        Assert.Same(context.Sandbox, sandbox);
    }

    [When("I click {string}")]
    public Task WhenIClick(string name) => context.Sandbox.Desktop.GetByName(name).ClickAsync();

    [Then("the click reached the agent")]
    public async Task ThenTheClickReachedTheAgent()
    {
        Assert.NotEmpty(FakeSandboxFactory.Agent.Actions);
        await Expect(context.Sandbox.Desktop.GetByName("OK")).ToBeVisibleAsync();
    }

    [Then("the sandbox is the shared one")]
    public void ThenTheSandboxIsShared() =>
        Assert.Same(FakeSandboxFactory.Agent, context.Sandbox.Agent);
}

public class HookHelperTests
{
    [Theory]
    [InlineData(new[] { "trace" }, TraceMode.Off, TraceMode.On)]
    [InlineData(new[] { "@no-trace" }, TraceMode.On, TraceMode.Off)]
    [InlineData(new string[0], TraceMode.RetainOnFailure, TraceMode.RetainOnFailure)]
    [InlineData(new[] { "smoke" }, TraceMode.On, TraceMode.On)]
    public void Effective_trace_mode(string[] tags, TraceMode configured, TraceMode expected) =>
        Assert.Equal(expected, XltlHooks.EffectiveTraceMode(tags, configured));

    [Fact]
    public void Outline_rows_get_distinct_artifact_names()
    {
        var a = XltlHooks.ArtifactName("Menu", "Opens", ["Documents"]);
        var b = XltlHooks.ArtifactName("Menu", "Opens", ["Downloads"]);
        Assert.NotEqual(a, b);
        Assert.Equal("Menu - Opens", XltlHooks.ArtifactName("Menu", "Opens", []));
    }

    [Fact]
    public void Repeated_artifact_names_are_suffixed()
    {
        var name = $"dup-{Guid.NewGuid():N}";
        Assert.Equal(name, XltlHooks.UniqueArtifactName(name));
        Assert.Equal($"{name} (2)", XltlHooks.UniqueArtifactName(name));
        Assert.Equal($"{name} (3)", XltlHooks.UniqueArtifactName(name));
    }

    [Fact]
    public void Artifact_name_is_filesystem_safe()
    {
        var name = XltlHooks.ArtifactName("Menu: bar", "Opens \"Places\"?");
        Assert.DoesNotContain(name, c => Path.GetInvalidFileNameChars().Contains(c));
        Assert.Contains("Menu", name);
    }
}
