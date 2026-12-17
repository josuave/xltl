using TUnit.Core;
using TUnit.Core.Interfaces;

namespace Xltl.TUnit;

/// <summary>
/// Owns one Windows Sandbox. Share it across the test session with
/// <c>[ClassDataSource&lt;MyFixture&gt;(Shared = SharedType.PerTestSession)]</c> on each test class.
/// Subclass and override <see cref="SandboxSession.CreateOptions"/> to configure, and
/// <see cref="SandboxSession.SkipReason"/> to make it opt-in.
/// </summary>
/// <remarks>There is one sandbox per machine: mark the assembly <c>[assembly: NotInParallel]</c>.</remarks>
public class SandboxFixture : SandboxSession, IAsyncInitializer
{
    /// <summary>Starts the sandbox unless <see cref="SandboxSession.SkipReason"/> is set. Called by TUnit.</summary>
    public Task InitializeAsync() => StartAsync();
}

/// <summary>
/// Optional base class: resets the sandbox after each test (kills launched processes),
/// saves a screenshot to the artifacts folder when a test fails, and records a trace
/// (<c>&lt;test&gt;.trace.zip</c>) according to <see cref="SandboxOptions.Trace"/>.
/// </summary>
public abstract class SandboxTest(SandboxFixture fixture)
{
    private SandboxTestScope? _scope;

    /// <summary>The shared sandbox.</summary>
    protected WindowsSandbox Sandbox => fixture.Sandbox;

    /// <summary>Skips the test when the fixture has a <see cref="SandboxSession.SkipReason"/>, otherwise starts its trace.</summary>
    [Before(HookType.Test)]
    public Task XltlBeforeTestAsync(TestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (fixture.SkipReason is { } reason) Skip.Test(reason);
        _scope = fixture.BeginTest(context.Metadata.DisplayName);
        return Task.CompletedTask;
    }

    /// <summary>Saves the trace and a failure screenshot, then resets the sandbox.</summary>
    [After(HookType.Test)]
    public async Task XltlAfterTestAsync(TestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_scope is not { } scope) return;
        _scope = null;
        var result = context.Execution.Result;
        var failure = result?.State is TestState.Failed or TestState.Timeout
            ? result.Exception?.Message ?? $"Test {result.State}."
            : null;
        await scope.EndAsync(failure, context.Output.WriteLine);
    }
}
