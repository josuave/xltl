using Xltl.Tests;
using Xltl.TUnit;

// One sandbox at a time, as with a real one.
[assembly: NotInParallel]

namespace Xltl.TUnit.Tests;

/// <summary>Starts a real <see cref="WindowsSandbox"/> over a fake backend and agent, so the TUnit lifecycle runs on any OS.</summary>
public sealed class FakeFixture : SandboxFixture
{
    internal static FakeAgent Agent { get; } = new() { Png = [1, 2, 3] };
    public static string Artifacts { get; } = Directory.CreateTempSubdirectory("xltl-tunit-artifacts-").FullName;
    public int Launches { get; private set; }

    protected override async Task<WindowsSandbox> LaunchAsync(CancellationToken cancellationToken)
    {
        Launches++;
        var agentDir = Directory.CreateTempSubdirectory("xltl-tunit-agent-").FullName;
        await File.WriteAllTextAsync(Path.Combine(agentDir, "Xltl.Agent.exe"), "", cancellationToken);
        var options = new SandboxOptions { AgentPath = agentDir, ArtifactsPath = Artifacts, Trace = TraceMode.On, StartTimeout = TimeSpan.FromSeconds(10) };
        return await WindowsSandbox.StartAsync(options, new FakeBackend(), (_, _) => Agent, cancellationToken);
    }

    private sealed class FakeBackend : ISandboxBackend
    {
        public Task StartAsync(string id, string configXml, CancellationToken ct) => Task.CompletedTask;
        public Task ConnectAsync(string id, CancellationToken ct) => Task.CompletedTask;
        public Task<string?> GetIpAsync(string id, CancellationToken ct) => Task.FromResult<string?>("172.20.0.2");
        public Task StopAsync(string id, CancellationToken ct) => Task.CompletedTask;
    }
}

public sealed class SkippedFixture : SandboxFixture
{
    public override string? SkipReason => "opted out";
}

[ClassDataSource<FakeFixture>(Shared = SharedType.PerTestSession)]
public class SandboxTestTests(FakeFixture fixture) : SandboxTest(fixture)
{
    [Test]
    public async Task First_test_records_a_trace()
    {
        await Assert.That(fixture.Launches).IsEqualTo(1);
        await Assert.That(Sandbox.Tracing.IsRecording).IsTrue();
        await Sandbox.RunAsync("cmd.exe", "/c echo hi");
    }

    [Test, DependsOn(nameof(First_test_records_a_trace))]
    public async Task Previous_test_saved_its_trace_and_reset()
    {
        await Assert.That(fixture.Launches).IsEqualTo(1);
        await Assert.That(FakeFixture.Agent.Resets).IsEqualTo(1);
        var zip = Path.Combine(FakeFixture.Artifacts, $"{nameof(First_test_records_a_trace)}.trace.zip");
        await Assert.That(File.Exists(zip)).IsTrue();
        await Assert.That(File.Exists(Path.ChangeExtension(zip, null).Replace(".trace", ".png"))).IsFalse();
    }
}

[ClassDataSource<SkippedFixture>(Shared = SharedType.PerTestSession)]
public class SkippedTests(SkippedFixture fixture) : SandboxTest(fixture)
{
    [Test]
    public void Never_runs() => throw new InvalidOperationException("should have been skipped");
}
