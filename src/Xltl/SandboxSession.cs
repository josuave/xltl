namespace Xltl;

/// <summary>
/// Owns the one <see cref="WindowsSandbox"/> shared by a test run, independent of the test framework.
/// Runner packages (<c>Xltl.Xunit</c>, <c>Xltl.Reqnroll</c>) wrap it in their own fixture or hook model;
/// subclass it, or their fixture type, and override <see cref="CreateOptions"/> to configure the sandbox.
/// </summary>
public class SandboxSession : IAsyncDisposable
{
    private WindowsSandbox? _sandbox;

    /// <summary>The running sandbox.</summary>
    /// <exception cref="InvalidOperationException">The sandbox was not started, or <see cref="SkipReason"/> skipped it.</exception>
    public WindowsSandbox Sandbox => _sandbox ?? throw new InvalidOperationException(
        SkipReason is { } reason ? $"Sandbox skipped: {reason}" : "Sandbox not started.");

    /// <summary>True once <see cref="StartAsync"/> has launched the sandbox and until it is disposed.</summary>
    public bool IsRunning => _sandbox is not null;

    /// <summary>
    /// When non-null, <see cref="StartAsync"/> launches nothing and every test skips with this reason.
    /// Null by default. Return <see cref="SkipUnlessOptedIn"/> to make the suite opt-in with <c>XLTL_E2E=1</c>.
    /// </summary>
    public virtual string? SkipReason => null;

    /// <summary>A <see cref="SkipReason"/> that skips unless <c>XLTL_E2E=1</c>.</summary>
    protected static string? SkipUnlessOptedIn => SandboxOptIn.SkipReason;

    /// <summary>Options for the sandbox. Override to map your app in, install it in <see cref="SandboxOptions.Setup"/>, or change timeouts.</summary>
    protected virtual SandboxOptions CreateOptions() => new();

    /// <summary>Launches the sandbox. The default calls <see cref="WindowsSandbox.StartAsync(SandboxOptions?, CancellationToken)"/> with <see cref="CreateOptions"/>.</summary>
    /// <exception cref="PlatformNotSupportedException">Not running on Windows.</exception>
    protected virtual Task<WindowsSandbox> LaunchAsync(CancellationToken cancellationToken) =>
        OperatingSystem.IsWindows()
            ? WindowsSandbox.StartAsync(CreateOptions(), cancellationToken)
            : throw new PlatformNotSupportedException("Windows Sandbox needs Windows.");

    /// <summary>Starts the sandbox unless <see cref="SkipReason"/> is set or it is already running.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_sandbox is null && SkipReason is null) _sandbox = await LaunchAsync(cancellationToken);
    }

    /// <summary>
    /// Starts one test's lifecycle: a trace when tracing is on. Dispose of the returned scope with
    /// <see cref="SandboxTestScope.EndAsync"/> when the test ends.
    /// </summary>
    /// <param name="testName">Trace title and the base of artifact file names.</param>
    /// <param name="trace">Overrides <see cref="SandboxOptions.Trace"/> for this test.</param>
    public SandboxTestScope BeginTest(string? testName, TraceMode? trace = null) => SandboxTestScope.Begin(Sandbox, testName, trace);

    /// <summary>Stops the sandbox.</summary>
    public async ValueTask DisposeAsync()
    {
        var sandbox = _sandbox;
        _sandbox = null;
        if (sandbox is not null) await sandbox.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
