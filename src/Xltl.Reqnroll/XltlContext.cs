namespace Xltl.Reqnroll;

/// <summary>
/// Creates the one <see cref="WindowsSandbox"/> shared by every scenario in the test run.
/// Implement this in the test project (mapped folders, setup, timeouts — the same
/// configuration a <c>SandboxFixture.CreateOptions</c> override would carry) and name the
/// type with <see cref="XltlSandboxAttribute"/>.
/// </summary>
public interface IXltlSandboxFactory
{
    Task<WindowsSandbox> LaunchAsync(CancellationToken ct = default);

    /// <summary>
    /// When non-null, no sandbox is launched and every scenario is skipped with this reason.
    /// Return <see cref="SandboxOptIn.SkipReason"/> to make the suite opt-in with <c>XLTL_E2E=1</c>.
    /// </summary>
    string? SkipReason => null;
}

/// <summary>
/// Names the <see cref="IXltlSandboxFactory"/> that owns the sandbox for this test assembly,
/// mirroring how <c>AssemblyFixture</c> names a fixture for plain xUnit tests:
/// <c>[assembly: XltlSandbox(typeof(CairoSandboxFactory))]</c>.
/// The factory type needs a public parameterless constructor.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class XltlSandboxAttribute(Type factoryType) : Attribute
{
    public Type FactoryType { get; } = factoryType;
}

/// <summary>
/// Per-scenario state injected into step definition classes. Take this (or
/// <see cref="WindowsSandbox"/> directly) as a constructor parameter in a
/// <c>[Binding]</c> class.
/// </summary>
public sealed class XltlContext(WindowsSandbox sandbox)
{
    public WindowsSandbox Sandbox { get; } = sandbox;

    /// <summary>The most recently launched app, if any. Cleared when the scenario ends.</summary>
    public App? App { get; set; }

    /// <summary>Launches a process in the sandbox and remembers it as <see cref="App"/>.</summary>
    public async Task<App> LaunchAsync(string fileName, string arguments = "", string workingDirectory = "", CancellationToken ct = default) =>
        App = await Sandbox.LaunchAsync(fileName, arguments, workingDirectory, ct);
}
