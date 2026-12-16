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

    private WindowsSandbox(string id, ISandboxBackend backend, IAgentConnection agent, SandboxOptions options,
        string stagingDir, string artifactsDir, HelloReply hello)
    {
        Id = id;
        _backend = backend;
        Agent = agent;
        Options = options;
        _stagingDir = stagingDir;
        ArtifactsDirectory = artifactsDir;
        AgentInfo = hello;
        Files = new SandboxFiles(agent);
        Tracing = new Tracing(agent);
    }

    public string Id { get; }
    public SandboxOptions Options { get; }
    public IAgentConnection Agent { get; }
    public HelloReply AgentInfo { get; }
    public string ArtifactsDirectory { get; }
    public SandboxFiles Files { get; }

    /// <summary>Records actions and assertions into a trace zip. See <see cref="SandboxOptions.Trace"/>.</summary>
    public Tracing Tracing { get; }

    /// <summary>Boots a new sandbox, starts the agent and waits for its handshake.</summary>
    [SupportedOSPlatform("windows")]
    public static Task<WindowsSandbox> LaunchAsync(SandboxOptions? options = null, CancellationToken ct = default) =>
        LaunchAsync(options ?? new SandboxOptions(), new WsbCli(), (addr, token) => new GrpcAgentConnection(addr, token), ct);

    internal static async Task<WindowsSandbox> LaunchAsync(SandboxOptions options, ISandboxBackend backend,
        Func<Uri, string, IAgentConnection> connect, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString();
        var agentSource = options.AgentPath ?? Path.Combine(AppContext.BaseDirectory, "xltl-agent");
        if (!File.Exists(Path.Combine(agentSource, "Xltl.Agent.exe")))
            throw new SandboxException($"Agent not found at '{agentSource}'. Publish Xltl.Agent there or set SandboxOptions.AgentPath.");

        var staging = Path.Combine(Path.GetTempPath(), "xltl", id);
        CopyDirectory(agentSource, staging);
        await File.WriteAllTextAsync(Path.Combine(staging, "bootstrap.cmd"), WsbConfig.BootstrapScript(), Encoding.ASCII, ct);

        // Per-sandbox secret. The agent reads it from the read-only agent folder and rejects calls without it.
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await File.WriteAllTextAsync(Path.Combine(staging, WsbConfig.TokenFileName), secret, Encoding.ASCII, ct);

        var artifacts = options.ArtifactsPath ?? Path.Combine(Environment.CurrentDirectory, "artifacts", id);
        Directory.CreateDirectory(artifacts);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.StartTimeout);
        var token = timeout.Token;

        IAgentConnection? agent = null;
        try
        {
            await backend.StartAsync(id, WsbConfig.Build(options, staging, artifacts), token);
            await backend.ConnectAsync(id, token);
            var ip = await Retry(async () => await backend.GetIpAsync(id, token), token)
                     ?? throw new SandboxException("Sandbox never reported an IP address.");
            agent = connect(new Uri($"http://{ip}:{options.AgentPort}"), secret);
            var hello = await Retry(async () =>
            {
                try { return await agent.HelloAsync(token); }
                catch (Grpc.Core.RpcException e) when (e.StatusCode != Grpc.Core.StatusCode.Unauthenticated) { return null; }
                // The per-call Hello deadline surfaces as OperationCanceledException (ThrowOperationCanceledOnCancellation).
                // While the guest is still logging on, connects can hang until that deadline: keep retrying.
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
            }, token) ?? throw new SandboxException("Agent did not answer.");

            if (hello.AgentVersion != HostVersion.Current)
                throw new SandboxException($"Agent version {hello.AgentVersion} does not match host {HostVersion.Current}.");

            var sandbox = new WindowsSandbox(id, backend, agent, options, staging, artifacts, hello);
            if (options.Setup is not null) await options.Setup(sandbox);
            return sandbox;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await SafeStop(backend, id, agent);
            DeleteQuietly(staging);
            throw new SandboxException($"Sandbox did not become ready within {options.StartTimeout}.");
        }
        catch
        {
            await SafeStop(backend, id, agent);
            DeleteQuietly(staging);
            throw;
        }
    }

    /// <summary>Starts a process and returns an <see cref="App"/> to drive its UI.</summary>
    public async Task<App> LaunchAsync(string fileName, string arguments = "", string workingDirectory = "", CancellationToken ct = default)
    {
        var title = arguments.Length > 0 ? $"Launch {fileName} {arguments}" : $"Launch {fileName}";
        var reply = Tracing.IsRecording
            ? await Tracing.RecordAsync("launch", title, null, before: false, _ => Launch(), ct)
            : await Launch();
        return new App(Agent, reply.ProcessId, Options.DefaultTimeout, Tracing);

        Task<LaunchReply> Launch() =>
            Agent.LaunchAsync(new LaunchRequest { FileName = fileName, Arguments = arguments, WorkingDirectory = workingDirectory }, ct);
    }

    /// <summary>Runs a command to completion and returns its output.</summary>
    public async Task<RunReply> RunAsync(string fileName, string arguments = "", TimeSpan? timeout = null, CancellationToken ct = default) =>
        await Agent.RunAsync(new RunRequest
        {
            FileName = fileName,
            Arguments = arguments,
            TimeoutMs = (int)(timeout ?? TimeSpan.FromMinutes(5)).TotalMilliseconds,
        }, ct);

    /// <summary>Locators over the whole guest desktop (not scoped to one process).</summary>
    public Locator Desktop => new(Agent, 0, [], Options.DefaultTimeout, Tracing);

    public Task<byte[]> ScreenshotAsync(CancellationToken ct = default) => Agent.ScreenshotAsync(null, ct);

    /// <summary>Kills everything launched since the last reset. Cheap per-test isolation.</summary>
    public async Task ResetAsync(CancellationToken ct = default) => await Agent.ResetAsync(ct);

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

    private static async Task SafeStop(ISandboxBackend backend, string id, IAgentConnection? agent)
    {
        if (agent is not null) await agent.DisposeAsync();
        try { await backend.StopAsync(id, CancellationToken.None); }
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

public sealed class SandboxFiles(IAgentConnection agent)
{
    public async Task<string> ReadAllTextAsync(string guestPath, CancellationToken ct = default) =>
        Encoding.UTF8.GetString(await agent.ReadFileAsync(guestPath, ct));

    public Task WriteAllTextAsync(string guestPath, string content, CancellationToken ct = default) =>
        agent.WriteFileAsync(guestPath, Encoding.UTF8.GetBytes(content), ct);

    public Task<byte[]> ReadAllBytesAsync(string guestPath, CancellationToken ct = default) => agent.ReadFileAsync(guestPath, ct);
}
