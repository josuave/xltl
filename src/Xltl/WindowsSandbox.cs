using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Xltl.Protocol;

namespace Xltl;

/// <summary>
/// One running Windows Sandbox with the xltl agent inside it. Like Playwright's Browser.
/// Windows allows a single sandbox per host, so tests on one machine share or recycle it.
/// </summary>
public sealed class WindowsSandbox : IAsyncDisposable
{
    private readonly ISandboxBackend _backend;
    private readonly string _stagingDir;
    private bool _disposed;
    private readonly HashSet<string> _artifactNames = new(StringComparer.OrdinalIgnoreCase);

    private WindowsSandbox(string id, ISandboxBackend backend, IAgentConnection agent, SandboxOptions options,
        string stagingDir, string artifactsDir, AgentInfo agentInfo)
    {
        Id = id;
        _backend = backend;
        Agent = agent;
        Options = options;
        _stagingDir = stagingDir;
        ArtifactsDirectory = artifactsDir;
        AgentInfo = agentInfo;
        Files = new SandboxFiles(agent);
        Tracing = new Tracing(agent);
    }

    /// <summary>The wsb id of this sandbox. Also names its default artifacts folder.</summary>
    public string Id { get; }

    /// <summary>The options the sandbox was started with.</summary>
    public SandboxOptions Options { get; }

    internal IAgentConnection Agent { get; }

    /// <summary>What the in-sandbox agent reported when it connected.</summary>
    public AgentInfo AgentInfo { get; }

    /// <summary>Host folder for traces, screenshots and logs (mapped into the guest). See <see cref="SandboxOptions.ArtifactsPath"/>.</summary>
    public string ArtifactsDirectory { get; }

    /// <summary>
    /// Makes <paramref name="name"/> file-safe and unique among artifact names used with this sandbox,
    /// appending " (2)", " (3)"... so no test's trace or screenshot overwrites another's.
    /// </summary>
    internal string ReserveArtifactName(string name)
    {
        var safe = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        if (safe.Length == 0) safe = "test";
        lock (_artifactNames)
        {
            var candidate = safe;
            for (var i = 2; !_artifactNames.Add(candidate); i++) candidate = $"{safe} ({i})";
            return candidate;
        }
    }

    /// <summary>Reads and writes files inside the sandbox.</summary>
    public SandboxFiles Files { get; }

    /// <summary>Records actions and assertions into a trace zip. See <see cref="SandboxOptions.Trace"/>.</summary>
    public Tracing Tracing { get; }

    /// <summary>
    /// Boots a new sandbox, starts the agent in it and waits for its handshake, then runs <see cref="SandboxOptions.Setup"/>.
    /// Dispose the result to shut the sandbox down.
    /// </summary>
    /// <exception cref="SandboxException">
    /// Windows Sandbox is missing or busy (only one can run per machine), the sandbox did not become ready within <see cref="SandboxOptions.StartTimeout"/>
    /// (the message names the step it was stuck on), or <see cref="SandboxOptions.Setup"/> took longer than <see cref="SandboxOptions.SetupTimeout"/>.
    /// </exception>
    [SupportedOSPlatform("windows")]
    public static Task<WindowsSandbox> StartAsync(SandboxOptions? options = null, CancellationToken cancellationToken = default) =>
        StartAsync(options ?? new SandboxOptions(), LocalBackend.Requested ? LocalBackend.Create() : new WsbCli(), (addr, token) => new GrpcAgentConnection(addr, token), cancellationToken);

    internal static async Task<WindowsSandbox> StartAsync(SandboxOptions options, ISandboxBackend backend,
        Func<Uri, string, IAgentConnection> connect, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString();
        var agentSource = options.AgentPath ?? Path.Combine(AppContext.BaseDirectory, "xltl-agent");
        if (!File.Exists(Path.Combine(agentSource, "Xltl.Agent.exe")))
            throw new SandboxException($"Agent not found at '{agentSource}'. Publish Xltl.Agent there or set SandboxOptions.AgentPath.");

        var artifacts = options.ArtifactsPath ?? Path.Combine(Environment.CurrentDirectory, "artifacts", id);
        Directory.CreateDirectory(artifacts);
        var log = Path.Combine(artifacts, "xltl.log");

        var remoteTools = ResolveRemoteTools(options.Debugging, log);

        var staging = Path.Combine(Path.GetTempPath(), "xltl", id);
        CopyDirectory(agentSource, staging);
        await File.WriteAllTextAsync(Path.Combine(staging, "bootstrap.cmd"),
            WsbConfig.BootstrapScript(remoteTools is null ? null : options.Debugging.Port), Encoding.ASCII, ct);

        // Per-sandbox secret. The agent reads it from the read-only agent folder and rejects calls without it.
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await File.WriteAllTextAsync(Path.Combine(staging, WsbConfig.TokenFileName), secret, Encoding.ASCII, ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.StartTimeout);
        var token = timeout.Token;

        // Each start step is logged with a timestamp to artifacts/xltl.log, and a start timeout names the step it was stuck on.
        var step = "";
        void Step(string name)
        {
            step = name;
            AppendLog(log, name);
        }

        IAgentConnection? agent = null;
        try
        {
            Step("wsb start");
            await backend.StartAsync(id, WsbConfig.Build(options, staging, artifacts, remoteTools), token);
            Step("wsb connect");
            await backend.ConnectAsync(id, token);
            Step("waiting for the sandbox's IP address (wsb ip)");
            var ip = await Retry(async () => await backend.GetIpAsync(id, token), token)
                     ?? throw new SandboxException("Sandbox never reported an IP address.");
            Step($"waiting for the agent at {ip}:{options.AgentPort} to answer");
            agent = connect(new Uri($"http://{ip}:{options.AgentPort}"), secret);
            var hello = await Retry(async () =>
            {
                try { return await agent.HelloAsync(token); }
                catch (AgentException e) when (e.StatusCode != Grpc.Core.StatusCode.Unauthenticated) { return null; }
                // The per-call Hello deadline surfaces as OperationCanceledException (ThrowOperationCanceledOnCancellation).
                // While the guest is still logging on, connects can hang until that deadline: keep retrying.
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
            }, token) ?? throw new SandboxException("Agent did not answer.");

            if (hello.AgentVersion != HostVersion.Current)
                throw new SandboxException($"Agent version {hello.AgentVersion} does not match host {HostVersion.Current}.");

            var sandbox = new WindowsSandbox(id, backend, agent, options, staging, artifacts, AgentInfo.From(hello))
            {
                RemoteDebuggerAddress = remoteTools is null ? null : $"{ip}:{options.Debugging.Port}",
            };
            Step("agent ready");
            if (sandbox.RemoteDebuggerAddress is { } dbg) sandbox.Log($"xltl: remote debugger (msvsmon) at {dbg}, from {remoteTools}");
            if (options.Setup is not null)
            {
                Step("SandboxOptions.Setup");
                try
                {
                    await options.Setup(sandbox).WaitAsync(options.SetupTimeout, ct);
                }
                catch (TimeoutException)
                {
                    throw new SandboxException(
                        $"SandboxOptions.Setup did not finish within {options.SetupTimeout}. Raise SandboxOptions.SetupTimeout " +
                        $"for slow installers, or pass a timeout to the RunAsync calls inside it. Start log: {log}");
                }
                Step("setup done");
            }
            return sandbox;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var stuck = step;
            Step("start timed out, stopping the sandbox");
            await SafeStop(backend, id, agent);
            DeleteQuietly(staging);
            throw new SandboxException(
                $"Sandbox did not become ready within {options.StartTimeout} (stuck at: {stuck}). Start log: {log}");
        }
        catch (Exception e)
        {
            Step($"start failed at '{step}': {e.GetType().Name}: {e.Message}");
            await SafeStop(backend, id, agent);
            DeleteQuietly(staging);
            throw;
        }
    }

    /// <summary>
    /// Starts a process in the sandbox, waits until it shows a window, and returns an <see cref="App"/> to drive its UI.
    /// </summary>
    /// <param name="fileName">Executable path inside the sandbox, or a name on the guest's PATH.</param>
    /// <param name="arguments">Command-line arguments.</param>
    /// <param name="workingDirectory">Working directory inside the sandbox. Empty for the default.</param>
    /// <param name="waitForWindow">
    /// Wait up to <see cref="SandboxOptions.LaunchTimeout"/> for the process's first visible top-level window. Default true.
    /// Pass false for processes that show no window of their own: console programs (their window belongs to the console host),
    /// background processes, and launchers that start another process and exit.
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="AgentException">The process could not be started.</exception>
    /// <exception cref="XltlTimeoutException">The process showed no window in time.</exception>
    public async Task<App> LaunchAsync(string fileName, string arguments = "", string workingDirectory = "", bool waitForWindow = true,
        CancellationToken cancellationToken = default)
    {
        var title = arguments.Length > 0 ? $"Launch {fileName} {arguments}" : $"Launch {fileName}";
        return Tracing.IsRecording
            ? await Tracing.RecordAsync("launch", title, null, before: false, _ => Launch(), cancellationToken)
            : await Launch();

        async Task<App> Launch()
        {
            var reply = await Agent.LaunchAsync(
                new LaunchRequest { FileName = fileName, Arguments = arguments, WorkingDirectory = workingDirectory }, cancellationToken);
            var app = new App(Agent, reply.ProcessId, Options.DefaultTimeout, Tracing);
            if (RemoteDebuggerAddress is { } address)
            {
                var target = new DebugTarget(this, reply.ProcessId, fileName, arguments, address);
                if (Options.Debugging.ShouldAttach?.Invoke(target) ?? true) await AttachDebuggerAsync(target, cancellationToken);
            }
            if (waitForWindow) await WaitForFirstWindowAsync(app, fileName, cancellationToken);
            return app;
        }
    }

    /// <summary>
    /// Where the remote debugger (msvsmon) listens inside the sandbox, as <c>ip:port</c>, or null when
    /// <see cref="SandboxOptions.Debugging"/> did not enable remote debugging for this sandbox.
    /// </summary>
    public string? RemoteDebuggerAddress { get; private init; }

    /// <summary>
    /// Attaches a debugger to a sandbox process with <see cref="DebugOptions.Attachers"/>, such as a process the app
    /// under test started itself. <see cref="LaunchAsync(string, string, string, bool, CancellationToken)"/> already does
    /// this for the processes it starts. Failures are logged, never thrown.
    /// </summary>
    /// <param name="processId">Process id inside the sandbox.</param>
    /// <param name="cancellationToken">Cancels the attach.</param>
    /// <returns>True when an attacher attached; false when remote debugging is off or every attacher declined or failed.</returns>
    public Task<bool> AttachDebuggerAsync(int processId, CancellationToken cancellationToken = default) =>
        RemoteDebuggerAddress is { } address
            ? AttachDebuggerAsync(new DebugTarget(this, processId, $"process {processId}", "", address), cancellationToken)
            : Task.FromResult(false);

    private async Task<bool> AttachDebuggerAsync(DebugTarget target, CancellationToken cancellationToken)
    {
        foreach (var attacher in Options.Debugging.Attachers)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(Options.Debugging.AttachTimeout);
            try
            {
                if (await attacher.AttachAsync(target, cts.Token).WaitAsync(cts.Token)) return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Log($"xltl: {attacher.GetType().Name} did not attach within {Options.Debugging.AttachTimeout}.");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log($"xltl: {attacher.GetType().Name} failed to attach to process {target.ProcessId}: {e.Message}");
            }
        }
        Log($"xltl: no debugger attached to {target.FileName} (process {target.ProcessId}). " +
            $"Attach by hand to {target.RemoteDebuggerAddress} with the 'Remote (no authentication)' connection type.");
        return false;
    }

    /// <summary>Whether a debugger (local or remote) is attached to a sandbox process. False once it has exited.</summary>
    /// <param name="processId">Process id inside the sandbox.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<bool> IsDebuggerAttachedAsync(int processId, CancellationToken cancellationToken = default) =>
        (await Agent.DebuggerStatusAsync(processId, cancellationToken)).Attached;

    /// <summary>Writes to this sandbox's xltl.log, to trace listeners, and to the attached debugger's output window.</summary>
    internal void Log(string message)
    {
        AppendLog(Path.Combine(ArtifactsDirectory, "xltl.log"), message);
        Trace.WriteLine(message);
        if (Debugger.IsLogging()) Debugger.Log(0, "xltl", message + Environment.NewLine);
    }

    private static void AppendLog(string path, string message)
    {
        try { File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); } catch (IOException) { }
    }

    /// <summary>The msvsmon folder to map in, or null when remote debugging is off or no Remote Tools were found.</summary>
    private static string? ResolveRemoteTools(DebugOptions debugging, string log)
    {
        if (!debugging.Enabled()) return null;
        var dir = debugging.RemoteToolsPath ?? VisualStudioAttacher.FindRemoteTools();
        if (dir is not null && File.Exists(Path.Combine(dir, "msvsmon.exe"))) return dir;
        var message = dir is null
            ? "xltl: remote debugging requested but no Visual Studio Remote Tools were found; set SandboxOptions.Debugging.RemoteToolsPath. Continuing without it."
            : $"xltl: remote debugging requested but '{dir}' has no msvsmon.exe. Continuing without it.";
        AppendLog(log, message);
        Trace.TraceWarning(message);
        if (Debugger.IsLogging()) Debugger.Log(0, "xltl", message + Environment.NewLine);
        return null;
    }

    private async Task WaitForFirstWindowAsync(App app, string fileName, CancellationToken cancellationToken)
    {
        try
        {
            // First, not MainWindow: apps that open a splash screen or several windows at once must not trip strict mode.
            await app.Window().First.ResolveAsync(Actionability.Visible, new LocatorOptions { Timeout = Options.LaunchTimeout }, cancellationToken);
        }
        catch (XltlTimeoutException e)
        {
            throw new XltlTimeoutException(
                $"{fileName} (process {app.ProcessId}) showed no window within {Options.LaunchTimeout.TotalSeconds:0.#} s. " +
                "Raise SandboxOptions.LaunchTimeout for a slow-starting app, or pass waitForWindow: false for a process " +
                "without a window of its own (console programs, launchers that exit).", e);
        }
    }

    /// <summary>Runs a command in the sandbox to completion and returns its exit code and output. Good for setup (installers, <c>reg.exe</c>).</summary>
    /// <param name="fileName">Executable path inside the sandbox, or a name on the guest's PATH.</param>
    /// <param name="arguments">Command-line arguments.</param>
    /// <param name="workingDirectory">Working directory inside the sandbox. Empty for the default.</param>
    /// <param name="timeout">Kill the process after this long and set <see cref="RunResult.TimedOut"/>. Default 5 minutes.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>A non-zero exit code does not throw: check <see cref="RunResult.ExitCode"/>.</remarks>
    public async Task<RunResult> RunAsync(string fileName, string arguments = "", string workingDirectory = "", TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        RunResult.From(await Agent.RunAsync(new RunRequest
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            TimeoutMs = (int)(timeout ?? TimeSpan.FromMinutes(5)).TotalMilliseconds,
        }, cancellationToken));

    /// <summary>Locators over the whole guest desktop, not scoped to one process. Use for shells, dialogs from other processes, and the like.</summary>
    public Locator Desktop => new(Agent, 0, [], Options.DefaultTimeout, Tracing);

    /// <summary>A PNG of the whole guest screen.</summary>
    public Task<byte[]> ScreenshotAsync(CancellationToken cancellationToken = default) => Agent.ScreenshotAsync(null, cancellationToken);

    /// <summary>Kills every process started with <see cref="LaunchAsync(string, string, string, bool, CancellationToken)"/> since the last reset. Cheap per-test isolation.</summary>
    public async Task ResetAsync(CancellationToken cancellationToken = default) => await Agent.ResetAsync(cancellationToken);

    /// <summary>Stops the sandbox and deletes its staging folder. The artifacts folder is kept.</summary>

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await SafeStop(_backend, Id, Agent);
        DeleteQuietly(_stagingDir);
    }

    private static void DeleteQuietly(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Upper bound on stopping the sandbox, so a stuck <c>wsb stop</c> can't hang test cleanup forever.</summary>
    internal static TimeSpan StopTimeout { get; set; } = TimeSpan.FromMinutes(1);

    private static async Task SafeStop(ISandboxBackend backend, string id, IAgentConnection? agent)
    {
        if (agent is not null) await agent.DisposeAsync();
        using var cts = new CancellationTokenSource(StopTimeout);
        try { await backend.StopAsync(id, cts.Token).WaitAsync(cts.Token); }
        catch (OperationCanceledException) { Trace.TraceWarning($"xltl: stopping sandbox {id} took longer than {StopTimeout}; gave up. Close its window by hand."); }
        catch (Exception e) { Trace.TraceWarning($"xltl: failed to stop sandbox {id}: {e.Message}"); }
    }

    private static async Task<T?> Retry<T>(Func<Task<T?>> attempt, CancellationToken ct) where T : class
    {
        while (true)
        {
            var result = await attempt();
            if (result is not null) return result;
            await Task.Delay(500, ct);
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest, overwrite: true);
        }
    }
}

/// <summary>File access inside the sandbox, through the agent. Paths are guest paths, such as <c>C:\Users\WDAGUtilityAccount\Desktop\a.txt</c>.</summary>
public sealed class SandboxFiles
{
    private readonly IAgentConnection _agent;

    internal SandboxFiles(IAgentConnection agent) => _agent = agent;

    /// <summary>Reads a guest file as UTF-8 text.</summary>
    /// <exception cref="AgentException">The file does not exist or cannot be read.</exception>
    public async Task<string> ReadAllTextAsync(string guestPath, CancellationToken cancellationToken = default) =>
        Encoding.UTF8.GetString(await _agent.ReadFileAsync(guestPath, cancellationToken));

    /// <summary>Reads a guest file's bytes.</summary>
    /// <exception cref="AgentException">The file does not exist or cannot be read.</exception>
    public Task<byte[]> ReadAllBytesAsync(string guestPath, CancellationToken cancellationToken = default) =>
        _agent.ReadFileAsync(guestPath, cancellationToken);

    /// <summary>Writes UTF-8 text to a guest file, creating its folder and replacing any existing file.</summary>
    public Task WriteAllTextAsync(string guestPath, string content, CancellationToken cancellationToken = default) =>
        _agent.WriteFileAsync(guestPath, Encoding.UTF8.GetBytes(content), cancellationToken);

    /// <summary>Writes bytes to a guest file, creating its folder and replacing any existing file.</summary>
    public Task WriteAllBytesAsync(string guestPath, byte[] content, CancellationToken cancellationToken = default) =>
        _agent.WriteFileAsync(guestPath, content, cancellationToken);
}
