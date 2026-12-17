using Xunit;

namespace Xltl.Xunit;

/// <summary>
/// Owns one Windows Sandbox. Register as an assembly fixture so every test class shares it:
/// <c>[assembly: AssemblyFixture(typeof(SandboxFixture))]</c>. Subclass and override
/// <see cref="SandboxSession.CreateOptions"/> to configure, and <see cref="SandboxSession.SkipReason"/> to make it opt-in.
/// </summary>
public class SandboxFixture : SandboxSession, IAsyncLifetime
{
    /// <summary>Starts the sandbox unless <see cref="SandboxSession.SkipReason"/> is set. Called by xUnit.</summary>
    public async ValueTask InitializeAsync() => await StartAsync();
}

/// <summary>
/// Optional base class: resets the sandbox after each test (kills launched processes),
/// saves a screenshot to the artifacts folder when a test fails, and records a trace
/// (<c>&lt;test&gt;.trace.zip</c>) according to <see cref="SandboxOptions.Trace"/>.
/// </summary>
public abstract class SandboxTest(SandboxFixture fixture) : IAsyncLifetime
{
    private SandboxTestScope? _scope;

    /// <summary>The shared sandbox.</summary>
    protected WindowsSandbox Sandbox => fixture.Sandbox;

    /// <summary>Skips the test when the fixture has a <see cref="SandboxSession.SkipReason"/>. Call the base first when overriding.</summary>
    public virtual ValueTask InitializeAsync()
    {
        if (fixture.SkipReason is { } reason) Assert.Skip(reason);
        _scope = fixture.BeginTest(TestContext.Current.Test?.TestDisplayName);
        return ValueTask.CompletedTask;
    }

    /// <summary>Saves the trace and a failure screenshot, then resets the sandbox. Call the base when overriding.</summary>
    public virtual async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        if (_scope is null) return;
        var ctx = TestContext.Current;
        var failure = ctx.TestState?.Result == TestResult.Failed
            ? string.Join("\n", ctx.TestState.ExceptionMessages ?? ["Test failed."])
            : null;
        await _scope.EndAsync(failure, ctx.SendDiagnosticMessage);
    }
}
