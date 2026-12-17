namespace Xltl.Reqnroll;

/// <summary>
/// Names the <see cref="SandboxSession"/> subclass that owns the sandbox for this test assembly
/// (mapped folders, setup, timeouts in its <c>CreateOptions</c> override; opt-in via <c>SkipReason</c>):
/// <c>[assembly: XltlSandbox(typeof(CairoSession))]</c>.
/// The type needs a public parameterless constructor. An <c>Xltl.Xunit</c> <c>SandboxFixture</c> subclass works too.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class XltlSandboxAttribute(Type sessionType) : Attribute
{
    /// <summary>The <see cref="SandboxSession"/> subclass.</summary>
    public Type SessionType { get; } = sessionType;
}

/// <summary>
/// Per-scenario state injected into step definition classes. Take this (or
/// <see cref="WindowsSandbox"/> directly) as a constructor parameter in a
/// <c>[Binding]</c> class.
/// </summary>
public sealed class XltlContext(WindowsSandbox sandbox)
{
    /// <summary>The shared sandbox.</summary>
    public WindowsSandbox Sandbox { get; } = sandbox;

    /// <summary>The most recently launched app, if any. Cleared when the scenario ends.</summary>
    public App? App { get; set; }

    /// <summary>Launches a process in the sandbox and remembers it as <see cref="App"/>.</summary>
    /// <remarks>Waits for the app's first window, like <see cref="WindowsSandbox.LaunchAsync(string, string, string, bool, CancellationToken)"/>.</remarks>
    public async Task<App> LaunchAsync(string fileName, string arguments = "", string workingDirectory = "", bool waitForWindow = true,
        CancellationToken cancellationToken = default) =>
        App = await Sandbox.LaunchAsync(fileName, arguments, workingDirectory, waitForWindow, cancellationToken);
}
