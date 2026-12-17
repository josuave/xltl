namespace Xltl;

/// <summary>
/// One test's lifecycle in the shared sandbox, independent of the test framework:
/// starts a trace, then on <see cref="EndAsync"/> saves the trace and a failure screenshot to
/// <see cref="WindowsSandbox.ArtifactsDirectory"/> and resets the sandbox (kills launched processes).
/// Runner packages call this from their per-test hooks; use it directly to support another runner.
/// </summary>
public sealed class SandboxTestScope
{
    private readonly TraceMode _trace;
    private bool _ended;

    private SandboxTestScope(WindowsSandbox sandbox, string name, TraceMode trace)
    {
        Sandbox = sandbox;
        _trace = trace;
        ArtifactName = sandbox.ReserveArtifactName(name);
    }

    /// <summary>The shared sandbox.</summary>
    public WindowsSandbox Sandbox { get; }

    /// <summary>File-safe name, unique within this sandbox, used for <c>&lt;name&gt;.trace.zip</c> and <c>&lt;name&gt;.png</c>.</summary>
    public string ArtifactName { get; }

    /// <summary>Starts a test's lifecycle. See <see cref="SandboxSession.BeginTest"/>.</summary>
    /// <param name="sandbox">The shared sandbox.</param>
    /// <param name="testName">Trace title and the base of artifact file names.</param>
    /// <param name="trace">Overrides <see cref="SandboxOptions.Trace"/> for this test.</param>
    public static SandboxTestScope Begin(WindowsSandbox sandbox, string? testName, TraceMode? trace = null)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        var scope = new SandboxTestScope(sandbox, testName ?? "test", trace ?? sandbox.Options.Trace);
        if (scope._trace != TraceMode.Off) sandbox.Tracing.Start(testName);
        return scope;
    }

    /// <summary>
    /// Saves the trace (always with <see cref="TraceMode.On"/>, on failure with <see cref="TraceMode.RetainOnFailure"/>)
    /// and, when the test failed, a screenshot; then resets the sandbox. Saving is best effort: a broken agent
    /// never hides the real failure or skips the reset. Only the first call does anything.
    /// </summary>
    /// <param name="failure">Null when the test passed; otherwise the failure message recorded in the trace.</param>
    /// <param name="log">Receives diagnostics such as where the trace was saved. Defaults to the console.</param>
    /// <param name="cancellationToken">Cancels saving and the reset.</param>
    public async Task EndAsync(string? failure, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        if (_ended) return;
        _ended = true;
        log ??= Console.WriteLine;
        try
        {
            await SaveTraceAsync(failure, log, cancellationToken);
            if (failure is not null)
            {
                try
                {
                    var png = await Sandbox.ScreenshotAsync(cancellationToken);
                    await File.WriteAllBytesAsync(Path.Combine(Sandbox.ArtifactsDirectory, $"{ArtifactName}.png"), png, cancellationToken);
                }
                catch (Exception e)
                {
                    log($"xltl: failure screenshot not saved: {e.Message}");
                }
            }
        }
        finally
        {
            await Sandbox.ResetAsync(cancellationToken);
        }
    }

    private async Task SaveTraceAsync(string? failure, Action<string> log, CancellationToken cancellationToken)
    {
        var tracing = Sandbox.Tracing;
        if (!tracing.IsRecording) return;
        if (failure is null && _trace != TraceMode.On)
        {
            tracing.Discard();
            return;
        }
        try
        {
            var path = await tracing.StopAsync(Path.Combine(Sandbox.ArtifactsDirectory, $"{ArtifactName}.trace.zip"), failure, cancellationToken);
            log($"xltl: trace saved to {path}");
        }
        catch (Exception e)
        {
            tracing.Discard();
            log($"xltl: trace not saved: {e.Message}");
        }
    }
}
