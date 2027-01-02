using System.ComponentModel;
using System.Diagnostics;
using System.Xml.Linq;

namespace Xltl;

/// <summary>
/// Spike: runs the agent on this machine instead of in Windows Sandbox, for CI runners that are throwaway machines themselves.
/// It reads the same sandbox configuration: mapped folders become directory junctions at their guest paths, and the logon
/// command runs in the current session. Nothing isolates the tests from the machine, so it only turns on inside GitHub Actions.
/// </summary>
internal sealed class LocalBackend : ISandboxBackend
{
    public const string Variable = "XLTL_BACKEND";

    private readonly List<string> _junctions = [];

    public static bool Requested => Environment.GetEnvironmentVariable(Variable) == "local";

    public static ISandboxBackend Create() =>
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
            ? new LocalBackend()
            : throw new SandboxException($"{Variable}=local runs tests directly on this machine, so it only works on GitHub Actions runners.");

    public Task StartAsync(string id, string configXml, CancellationToken ct)
    {
        var config = XElement.Parse(configXml);
        foreach (var folder in config.Descendants("MappedFolder"))
        {
            var guest = folder.Element("SandboxFolder")!.Value;
            if (Path.Exists(guest)) throw new SandboxException($"'{guest}' already exists on this machine, so a folder can't be mapped there.");
            Directory.CreateDirectory(Path.GetDirectoryName(guest)!);
            Run("cmd.exe", $"/c mklink /J \"{guest}\" \"{folder.Element("HostFolder")!.Value}\"");
            _junctions.Add(guest);
        }

        // Shell execute: the agent outlives this call and must not inherit the test process's output handles.
        var command = config.Element("LogonCommand")!.Element("Command")!.Value;
        var split = command.IndexOf(' ', StringComparison.Ordinal);
        using var _ = Process.Start(new ProcessStartInfo(command[..split], command[(split + 1)..])
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
        return Task.CompletedTask;
    }

    public Task ConnectAsync(string id, CancellationToken ct) => Task.CompletedTask;

    public Task<string?> GetIpAsync(string id, CancellationToken ct) => Task.FromResult<string?>("127.0.0.1");

    public async Task StopAsync(string id, CancellationToken ct)
    {
        foreach (var agent in Process.GetProcessesByName("Xltl.Agent"))
        {
            using (agent)
            {
                try
                {
                    agent.Kill(entireProcessTree: true);
                    await agent.WaitForExitAsync(ct);
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        }
        // Not recursive: removes the junction and leaves the folder it points to.
        foreach (var junction in _junctions) Directory.Delete(junction);
        _junctions.Clear();
    }

    private static void Run(string fileName, string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new SandboxException($"{fileName} {arguments} failed with exit code {p.ExitCode}.");
    }
}
