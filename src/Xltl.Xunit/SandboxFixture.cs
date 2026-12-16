using System.Runtime.Versioning;
using Xunit;

namespace Xltl.Xunit;

/// <summary>
/// Owns one Windows Sandbox. Register as an assembly fixture so every test class shares it:
/// <c>[assembly: AssemblyFixture(typeof(SandboxFixture))]</c>. Subclass and override <see cref="CreateOptions"/> to configure.
/// </summary>
[SupportedOSPlatform("windows")]
public class SandboxFixture : IAsyncLifetime
{
    private WindowsSandbox? _sandbox;

    /// <summary>The running sandbox.</summary>
    /// <exception cref="InvalidOperationException">The fixture skipped starting it (see <see cref="SkipReason"/>).</exception>
    public WindowsSandbox Sandbox => _sandbox ?? throw new InvalidOperationException("Sandbox not started.");

    /// <summary>
    /// When non-null, no sandbox is launched and every <see cref="SandboxTest"/> skips with this reason.
    /// Null by default. Return <see cref="SkipUnlessOptedIn"/> to make the suite opt-in with <c>XLTL_E2E=1</c>.
    /// </summary>
    public virtual string? SkipReason => null;

    /// <summary>A <see cref="SkipReason"/> that skips unless <c>XLTL_E2E=1</c>.</summary>
    protected static string? SkipUnlessOptedIn => SandboxOptIn.SkipReason;

    /// <summary>Options for the sandbox. Override to map your app in, install it in <see cref="SandboxOptions.Setup"/>, or change timeouts.</summary>
    protected virtual SandboxOptions CreateOptions() => new();

    /// <summary>Starts the sandbox unless <see cref="SkipReason"/> is set. Called by xUnit.</summary>
    public async ValueTask InitializeAsync()
    {
        if (SkipReason is null) _sandbox = await WindowsSandbox.StartAsync(CreateOptions());
    }

    /// <summary>Stops the sandbox. Called by xUnit.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_sandbox is not null) await _sandbox.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// Optional base class: resets the sandbox after each test (kills launched processes),
/// saves a screenshot to the artifacts folder when a test fails, and records a trace
/// (<c>&lt;test&gt;.trace.zip</c>) according to <see cref="SandboxOptions.Trace"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public abstract class SandboxTest(SandboxFixture fixture) : IAsyncLifetime
{
    /// <summary>The shared sandbox.</summary>
    protected WindowsSandbox Sandbox => fixture.Sandbox;

    /// <summary>Skips the test when the fixture has a <see cref="SandboxFixture.SkipReason"/>. Call the base first when overriding.</summary>
    public virtual ValueTask InitializeAsync()
    {
        if (fixture.SkipReason is { } reason) Assert.Skip(reason);
        if (Sandbox.Options.Trace != TraceMode.Off)
            Sandbox.Tracing.Start(TestContext.Current.Test?.TestDisplayName);
        return ValueTask.CompletedTask;
    }

    /// <summary>Saves the trace and a failure screenshot, then resets the sandbox. Call the base when overriding.</summary>
    public virtual async ValueTask DisposeAsync()
    {
        if (fixture.SkipReason is not null)
        {
            GC.SuppressFinalize(this);
            return;
        }
        try
        {
            var ctx = TestContext.Current;
            var failed = ctx.TestState?.Result == TestResult.Failed;
            var name = string.Concat((ctx.Test?.TestDisplayName ?? "test").Split(Path.GetInvalidFileNameChars()));
            await SaveTraceAsync(ctx, name, failed);
            if (failed)
            {
                // Best effort: a broken agent must not hide the real test failure or skip the reset.
                try
                {
                    var png = await Sandbox.ScreenshotAsync();
                    await File.WriteAllBytesAsync(Path.Combine(Sandbox.ArtifactsDirectory, $"{name}.png"), png);
                }
                catch (Exception e)
                {
                    ctx.SendDiagnosticMessage($"xltl: failure screenshot not saved: {e.Message}");
                }
            }
        }
        finally
        {
            await Sandbox.ResetAsync();
            GC.SuppressFinalize(this);
        }
    }

    private async Task SaveTraceAsync(ITestContext ctx, string name, bool failed)
    {
        var tracing = Sandbox.Tracing;
        if (!tracing.IsRecording) return;
        if (!failed && Sandbox.Options.Trace != TraceMode.On)
        {
            tracing.Discard();
            return;
        }
        try
        {
            var error = failed ? string.Join("\n", ctx.TestState?.ExceptionMessages ?? ["Test failed."]) : null;
            var path = await tracing.StopAsync(Path.Combine(Sandbox.ArtifactsDirectory, $"{name}.trace.zip"), error);
            ctx.SendDiagnosticMessage($"xltl: trace saved to {path}");
        }
        catch (Exception e)
        {
            tracing.Discard();
            ctx.SendDiagnosticMessage($"xltl: trace not saved: {e.Message}");
        }
    }
}
