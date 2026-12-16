using System.Collections.Concurrent;
using System.Diagnostics;

namespace Xltl.Agent;

/// <summary>Remembers processes started by tests so Reset can kill them.</summary>
public sealed class ProcessTracker
{
    private readonly ConcurrentDictionary<int, Process> _processes = new();

    public Process Start(string fileName, string arguments, string workingDirectory)
    {
        var psi = new ProcessStartInfo(fileName, arguments) { UseShellExecute = true };
        if (workingDirectory.Length > 0) psi.WorkingDirectory = workingDirectory;
        var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {fileName}.");
        _processes[p.Id] = p;
        return p;
    }

    public int KillAll()
    {
        var killed = 0;
        foreach (var (id, p) in _processes)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    // Kill is asynchronous. Wait so the next test does not race the dying process for its files and mutexes.
                    p.WaitForExit(TimeSpan.FromSeconds(10));
                    killed++;
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            _processes.TryRemove(id, out _);
            p.Dispose();
        }
        return killed;
    }
}
