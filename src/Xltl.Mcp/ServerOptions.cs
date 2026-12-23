namespace Xltl.Mcp;

/// <summary>Command-line options for the server. They set the defaults for every sandbox it starts.</summary>
internal sealed class ServerOptions
{
    public const string GuestDesktop = @"C:\Users\WDAGUtilityAccount\Desktop";

    public bool Networking { get; set; } = true;
    public int? MemoryMb { get; set; }
    public bool VGpu { get; set; }
    public List<MappedFolder> MappedFolders { get; } = [];
    public string? AgentPath { get; set; }

    /// <summary>Where traces, screenshots and sandbox logs go. Default <c>./.xltl-mcp</c>.</summary>
    public string OutputDirectory { get; set; } = Path.Combine(Environment.CurrentDirectory, ".xltl-mcp");

    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromMinutes(3);
    public bool AgentTray { get; set; }

    /// <summary>Wait after an action before the follow-up snapshot, so the UI can react.</summary>
    public TimeSpan SettleDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    public SnapshotOptions Snapshot { get; set; } = new() { MaxDepth = 40, MaxNodes = 1500 };

    public SandboxOptions ToSandboxOptions(string artifacts) => new()
    {
        Networking = Networking,
        MemoryMb = MemoryMb,
        VGpu = VGpu,
        AgentPath = AgentPath,
        ArtifactsPath = artifacts,
        DefaultTimeout = DefaultTimeout,
        StartTimeout = StartTimeout,
        AgentTray = AgentTray,
        // Traces are recorded on request (trace_start / trace_stop), not per test.
        Trace = TraceMode.Off,
    };

    /// <summary>A host folder mapped to the guest desktop under its own name, unless a guest path is given.</summary>
    public static MappedFolder Map(string hostPath, string? sandboxPath, bool writable)
    {
        var full = Path.GetFullPath(hostPath);
        var name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return new MappedFolder(full, string.IsNullOrWhiteSpace(sandboxPath) ? $@"{GuestDesktop}\{name}" : sandboxPath, ReadOnly: !writable);
    }

    public const string Usage = """
        xltl-mcp: an MCP server (stdio) that drives Windows apps inside a throwaway Windows Sandbox.

        Usage: xltl-mcp [options]

          --map <host>[=<guest>][:rw]  Map a host folder into the sandbox, read-only unless :rw.
                                       Default guest path: the sandbox desktop\<folder name>. Repeatable.
          --no-networking              Start sandboxes with networking off.
          --memory <MB>                Sandbox memory.
          --vgpu                       Enable the virtual GPU.
          --output <dir>               Folder for traces, screenshots and logs. Default ./.xltl-mcp
          --timeout <seconds>          Default wait for actions and checks. Default 5.
          --start-timeout <seconds>    How long a sandbox may take to boot. Default 180.
          --max-nodes <n>              Most elements in one snapshot. Default 1500.
          --agent <dir>                Folder with Xltl.Agent.exe. Default: next to this server.
          --agent-tray                 Show the agent's tray icon in the sandbox.
          -h, --help                   Show this help.

        Needs Windows 11 24H2 or later with Windows Sandbox enabled. Only one sandbox can run per machine.
        """;

    /// <summary>Parses the command line. Returns null with an error message when it is invalid.</summary>
    public static (ServerOptions? Options, string? Error) Parse(IReadOnlyList<string> args)
    {
        var o = new ServerOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            string Next() => i + 1 < args.Count ? args[++i] : throw new FormatException($"{a} needs a value.");
            int Int() => int.TryParse(Next(), out var v) && v > 0 ? v : throw new FormatException($"{a} needs a positive number.");
            try
            {
                switch (a)
                {
                    case "--map": o.MappedFolders.Add(ParseMap(Next())); break;
                    case "--no-networking": o.Networking = false; break;
                    case "--memory": o.MemoryMb = Int(); break;
                    case "--vgpu": o.VGpu = true; break;
                    case "--output": o.OutputDirectory = Path.GetFullPath(Next()); break;
                    case "--timeout": o.DefaultTimeout = TimeSpan.FromSeconds(Int()); break;
                    case "--start-timeout": o.StartTimeout = TimeSpan.FromSeconds(Int()); break;
                    case "--max-nodes": o.Snapshot = o.Snapshot with { MaxNodes = Int() }; break;
                    case "--agent": o.AgentPath = Path.GetFullPath(Next()); break;
                    case "--agent-tray": o.AgentTray = true; break;
                    default: return (null, $"Unknown option '{a}'.");
                }
            }
            catch (FormatException e)
            {
                return (null, e.Message);
            }
        }
        return (o, null);
    }

    /// <summary><c>C:\build\out</c>, <c>C:\build\out=C:\app</c>, <c>C:\build\out:rw</c> or <c>C:\build\out=C:\app:rw</c>.</summary>
    internal static MappedFolder ParseMap(string value)
    {
        var writable = value.EndsWith(":rw", StringComparison.OrdinalIgnoreCase);
        if (writable) value = value[..^3];
        var eq = value.IndexOf('=');
        return eq < 0 ? Map(value, null, writable) : Map(value[..eq], value[(eq + 1)..], writable);
    }
}
