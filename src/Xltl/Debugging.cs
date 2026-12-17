using System.Diagnostics;

namespace Xltl;

/// <summary>
/// Remote debugging of apps launched in the sandbox. When <see cref="Enabled"/> says so, xltl maps the Visual Studio
/// Remote Tools into the sandbox, starts <c>msvsmon.exe</c> there, and after each
/// <see cref="WindowsSandbox.LaunchAsync(string, string, string, bool, CancellationToken)"/> asks <see cref="Attachers"/>
/// to attach a debugger to the new process, so breakpoints in the code under test hit.
/// </summary>
/// <remarks>
/// msvsmon runs in No Authentication mode: the sandbox is disposable, and the guest firewall only lets the
/// sandbox's own subnet (which includes the host) reach it. Code that runs before the attach finishes,
/// such as the first lines of <c>Main</c>, can run before breakpoints are bound.
/// </remarks>
public sealed class DebugOptions
{
    /// <summary>Environment variable that forces remote debugging on (<c>1</c>) or off (<c>0</c>), whatever <see cref="Debugger.IsAttached"/> says.</summary>
    public const string EnvironmentVariable = "XLTL_DEBUG";

    /// <summary>
    /// Decides, once per <see cref="WindowsSandbox.StartAsync(SandboxOptions?, CancellationToken)"/>, whether to set up remote debugging.
    /// Default <see cref="IsRequested"/>: on when a debugger is attached to the test process, unless <c>XLTL_DEBUG</c> says otherwise.
    /// </summary>
    public Func<bool> Enabled { get; set; } = IsRequested;

    /// <summary>
    /// Decides, per launched process, whether to attach. Null (the default) attaches to every process started with
    /// <see cref="WindowsSandbox.LaunchAsync(string, string, string, bool, CancellationToken)"/>.
    /// </summary>
    public Func<DebugTarget, bool>? ShouldAttach { get; set; }

    /// <summary>
    /// Tried in order until one returns true. Default: one <see cref="VisualStudioAttacher"/>.
    /// Add your own (see <see cref="DebuggerAttacher"/>) for other IDEs or to attach only under some conditions.
    /// </summary>
    public IList<IDebuggerAttacher> Attachers { get; } = [new VisualStudioAttacher()];

    /// <summary>
    /// Host folder that contains <c>msvsmon.exe</c> for the sandbox's architecture, such as
    /// <c>...\Common7\IDE\Remote Debugger\x64</c>. Null (the default) uses the Remote Tools of the Visual Studio
    /// debugging the tests, then of the newest installed Visual Studio. Its version must match the debugging IDE.
    /// </summary>
    public string? RemoteToolsPath { get; set; }

    /// <summary>TCP port msvsmon listens on inside the sandbox. Default 4026 (Visual Studio 2022 and later).</summary>
    public int Port { get; set; } = 4026;

    /// <summary>Upper bound on each attacher. Default 1 minute.</summary>
    public TimeSpan AttachTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The default <see cref="Enabled"/>: true when <c>XLTL_DEBUG</c> is <c>1</c> or <c>true</c>, false when it is <c>0</c> or <c>false</c>,
    /// otherwise <see cref="Debugger.IsAttached"/>.
    /// </summary>
    public static bool IsRequested() => Environment.GetEnvironmentVariable(EnvironmentVariable)?.Trim().ToLowerInvariant() switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        _ => Debugger.IsAttached,
    };
}

/// <summary>A process in the sandbox that a debugger should attach to.</summary>
/// <param name="Sandbox">The sandbox it runs in.</param>
/// <param name="ProcessId">Its process id inside the sandbox.</param>
/// <param name="FileName">What was launched, as passed to <see cref="WindowsSandbox.LaunchAsync(string, string, string, bool, CancellationToken)"/>.</param>
/// <param name="Arguments">Its command-line arguments.</param>
/// <param name="RemoteDebuggerAddress">Where msvsmon listens, as <c>ip:port</c>: the connection target for a "Remote (no authentication)" attach.</param>
public sealed record DebugTarget(WindowsSandbox Sandbox, int ProcessId, string FileName, string Arguments, string RemoteDebuggerAddress);

/// <summary>Attaches a debugger to a process in the sandbox. See <see cref="DebugOptions.Attachers"/>.</summary>
public interface IDebuggerAttacher
{
    /// <summary>Attaches to <paramref name="target"/>.</summary>
    /// <returns>True when a debugger is attached; false to let the next attacher try.</returns>
    /// <remarks>Exceptions are logged and treated as false: a failed attach never fails the test.</remarks>
    Task<bool> AttachAsync(DebugTarget target, CancellationToken cancellationToken);
}

/// <summary>Builds <see cref="IDebuggerAttacher"/>s from code, for <see cref="DebugOptions.Attachers"/>.</summary>
public static class DebuggerAttacher
{
    /// <summary>An attacher that runs <paramref name="attach"/>, such as a script that drives another IDE.</summary>
    public static IDebuggerAttacher Create(Func<DebugTarget, CancellationToken, Task<bool>> attach)
    {
        ArgumentNullException.ThrowIfNull(attach);
        return new DelegateAttacher(attach);
    }

    /// <summary>Runs <paramref name="attacher"/> only when <paramref name="condition"/> holds for the target; otherwise passes to the next attacher.</summary>
    public static IDebuggerAttacher When(Func<DebugTarget, bool> condition, IDebuggerAttacher attacher)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(attacher);
        return new DelegateAttacher((t, ct) => condition(t) ? attacher.AttachAsync(t, ct) : Task.FromResult(false));
    }

    /// <summary>
    /// Logs the remote debugger address and process id, then waits until any debugger attaches to the process
    /// (checked inside the sandbox), for up to <paramref name="timeout"/>. Use it to attach by hand from any IDE that
    /// can talk to msvsmon, or put it last as a fallback.
    /// </summary>
    public static IDebuggerAttacher WaitForManualAttach(TimeSpan timeout) => new DelegateAttacher(async (t, ct) =>
    {
        t.Sandbox.Log($"xltl: attach a debugger to {t.FileName} (process {t.ProcessId}) at {t.RemoteDebuggerAddress} " +
                      $"(Remote, no authentication). Waiting up to {timeout.TotalSeconds:0} s.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                if (await t.Sandbox.IsDebuggerAttachedAsync(t.ProcessId, cts.Token)) return true;
                await Task.Delay(500, cts.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    });

    private sealed class DelegateAttacher(Func<DebugTarget, CancellationToken, Task<bool>> attach) : IDebuggerAttacher
    {
        public Task<bool> AttachAsync(DebugTarget target, CancellationToken cancellationToken) => attach(target, cancellationToken);
    }
}
