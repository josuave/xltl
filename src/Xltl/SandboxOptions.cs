namespace Xltl;

/// <summary>A host folder exposed inside the sandbox.</summary>
public sealed record MappedFolder(string HostPath, string SandboxPath, bool ReadOnly = true);

public enum TraceMode { Off, On, RetainOnFailure }

/// <summary>Settings for one Windows Sandbox instance. Maps onto the .wsb configuration schema.</summary>
public sealed class SandboxOptions
{
    /// <summary>Required for the gRPC channel to the agent. Default true.</summary>
    public bool Networking { get; set; } = true;
    public bool VGpu { get; set; }
    public int? MemoryMb { get; set; }
    public bool ClipboardRedirection { get; set; }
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

    /// <summary>Default timeout for locator actions and Expect assertions.</summary>
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Runs once after the agent is ready (install MSI/MSIX, seed registry, ...).</summary>
    public Func<WindowsSandbox, Task>? Setup { get; set; }

    public TraceMode Trace { get; set; } = TraceMode.RetainOnFailure;
}
