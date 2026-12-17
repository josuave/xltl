namespace Xltl;

/// <summary>A host folder exposed inside the sandbox.</summary>
/// <param name="HostPath">Folder on the host. Must exist.</param>
/// <param name="SandboxPath">Where it appears inside the sandbox, such as <c>C:\MyApp</c>.</param>
/// <param name="ReadOnly">Whether the sandbox can only read it. Default true.</param>
public sealed record MappedFolder(string HostPath, string SandboxPath, bool ReadOnly = true);

/// <summary>When a <see cref="SandboxTestScope"/> (used by every test framework integration) saves a trace zip. See <see cref="SandboxOptions.Trace"/>.</summary>
public enum TraceMode
{
    /// <summary>Never record (no screenshots taken).</summary>
    Off,
    /// <summary>Record and save a trace for every test.</summary>
    On,
    /// <summary>Record every test, save the trace only when it fails.</summary>
    RetainOnFailure,
}

/// <summary>Settings for one Windows Sandbox instance. Maps onto the .wsb configuration schema.</summary>
public sealed class SandboxOptions
{
    /// <summary>Guest networking. Required for the host to reach the agent, so leave it on. Default true.</summary>
    public bool Networking { get; set; } = true;

    /// <summary>GPU acceleration in the guest (.wsb <c>VGpu</c>). Default false.</summary>
    public bool VGpu { get; set; }

    /// <summary>Guest memory in MB (.wsb <c>MemoryInMB</c>). Null for the Windows default.</summary>
    public int? MemoryMb { get; set; }

    /// <summary>Share the clipboard between host and guest (.wsb <c>ClipboardRedirection</c>). Default false, so tests can't read or clobber yours.</summary>
    public bool ClipboardRedirection { get; set; }

    /// <summary>Host folders to expose in the guest, such as the build of the app under test.</summary>
    public List<MappedFolder> MappedFolders { get; } = [];

    /// <summary>Folder containing the published agent (Xltl.Agent.exe). Defaults to "xltl-agent" next to the test assembly.</summary>
    public string? AgentPath { get; set; }

    /// <summary>Host folder for traces, screenshots and logs. Defaults to ./artifacts/&lt;sandbox id&gt;.</summary>
    public string? ArtifactsPath { get; set; }

    /// <summary>TCP port the agent listens on inside the guest.</summary>
    public int AgentPort { get; set; } = 50555;

    /// <summary>Experimental: show the agent's notification-area icon (status, console toggle, About) and start its console hidden. Default false.</summary>
    public bool AgentTray { get; set; }

    /// <summary>Max time to wait for boot + agent handshake.</summary>
    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>How long <see cref="WindowsSandbox.LaunchAsync(string, string, string, bool, CancellationToken)"/> waits for the app's first window. Default 30 seconds.</summary>
    /// <remarks>Separate from <see cref="DefaultTimeout"/> because a cold start (especially a self-contained .NET app loading from a mapped folder) often takes several seconds.</remarks>
    public TimeSpan LaunchTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Default timeout for locator actions and Expect assertions.</summary>
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Max time for <see cref="Setup"/>. Default 10 minutes. Separate from <see cref="StartTimeout"/> because installers can be slow.</summary>
    public TimeSpan SetupTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Runs once after the agent is ready (install MSI/MSIX, seed registry, ...). Bounded by <see cref="SetupTimeout"/>.</summary>
    public Func<WindowsSandbox, Task>? Setup { get; set; }

    /// <summary>When the test integrations save a trace zip to <see cref="WindowsSandbox.ArtifactsDirectory"/>. Default <see cref="TraceMode.RetainOnFailure"/>.</summary>
    public TraceMode Trace { get; set; } = TraceMode.RetainOnFailure;

    /// <summary>
    /// Remote debugging of launched apps from the IDE debugging the tests. On by default only while a debugger is
    /// attached to the test process (or <c>XLTL_DEBUG=1</c>). See <see cref="DebugOptions"/>.
    /// </summary>
    public DebugOptions Debugging { get; set; } = new();
}
