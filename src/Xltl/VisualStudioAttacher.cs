using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace Xltl;

/// <summary>
/// Attaches Visual Studio's debugger to a sandbox process through msvsmon, using Visual Studio's automation (DTE) API.
/// Picks the Visual Studio instance that is debugging the tests; with none, the only running instance.
/// </summary>
/// <remarks>Windows only; returns false elsewhere, or when no suitable Visual Studio is running.</remarks>
public sealed class VisualStudioAttacher : IDebuggerAttacher
{
    /// <summary>
    /// Debug engines to attach with, as named in Visual Studio's Attach to Process dialog, such as
    /// <c>Managed (.NET Core, .NET 5+)</c> or <c>Native</c>. Null (the default) lets Visual Studio choose.
    /// </summary>
    public IReadOnlyList<string>? Engines { get; set; }

    /// <summary>How long to keep retrying while Visual Studio is busy and rejects automation calls. Default 15 seconds.</summary>
    public TimeSpan BusyRetry { get; set; } = TimeSpan.FromSeconds(15);

    /// <inheritdoc />
    public Task<bool> AttachAsync(DebugTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return OperatingSystem.IsWindows() ? AttachOnWindows(target, cancellationToken) : Task.FromResult(false);
    }

    [SupportedOSPlatform("windows")]
    private Task<bool> AttachOnWindows(DebugTarget target, CancellationToken cancellationToken) =>
        Task.Run(() => RetryWhileBusy(() => Attach(target), cancellationToken), cancellationToken);

    [SupportedOSPlatform("windows")]
    private bool Attach(DebugTarget target)
    {
        // Late-bound through each member's own interface: dynamic binds to the default IDispatch, which hides
        // Debugger2 members and, on some VS collections, has no type info at all.
        var dte = Dte.Find();
        if (dte is null)
        {
            target.Sandbox.Log("xltl: no running Visual Studio found to attach with.");
            return false;
        }

        var debugger = Dispatch.Get(dte, Dispatch.Dte, Dispatch.DteDebugger)!;
        var transports = Dispatch.Get(debugger, Dispatch.Debugger2, Dispatch.Debugger2Transports)!;
        var transport = Dispatch.Items(transports, Dispatch.Transports).FirstOrDefault(t =>
                ((string?)Dispatch.Get(t, Dispatch.Transport, Dispatch.TransportName) ?? "").Contains("no authentication", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Visual Studio has no 'Remote (no authentication)' connection type.");
        var processes = Dispatch.Call(debugger, Dispatch.Debugger2, Dispatch.Debugger2GetProcesses, transport, target.RemoteDebuggerAddress)!;
        foreach (var process in Dispatch.Items(processes, Dispatch.Processes))
        {
            if ((int)Dispatch.Get(process, Dispatch.Process, Dispatch.ProcessId)! != target.ProcessId) continue;
            if (Engines is { Count: > 0 } engines) Dispatch.Call(process, Dispatch.Process2, Dispatch.Process2Attach2, engines.ToArray());
            else Dispatch.Call(process, Dispatch.Process, Dispatch.ProcessAttach);
            target.Sandbox.Log($"xltl: Visual Studio attached to {target.FileName} (process {target.ProcessId}) at {target.RemoteDebuggerAddress}.");
            return true;
        }
        target.Sandbox.Log($"xltl: msvsmon at {target.RemoteDebuggerAddress} does not list process {target.ProcessId}; it may have exited.");
        return false;
    }

    private T RetryWhileBusy<T>(Func<T> call, CancellationToken ct)
    {
        var until = Stopwatch.StartNew();
        while (true)
        {
            try { return call(); }
            catch (COMException e) when (IsBusy(e) && until.Elapsed < BusyRetry)
            {
                ct.WaitHandle.WaitOne(250);
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    private const int RpcCallRejected = unchecked((int)0x80010001);
    private const int RpcServerCallRetryLater = unchecked((int)0x8001010A);

    private static bool IsBusy(COMException e) => e.HResult is RpcCallRejected or RpcServerCallRetryLater;

    /// <summary>
    /// The Remote Tools folder for this machine's architecture from the Visual Studio debugging the tests,
    /// else the newest installed Visual Studio. Null when none is found.
    /// </summary>
    internal static string? FindRemoteTools()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        foreach (var ide in CandidateIdeFolders())
        {
            var dir = Path.Combine(ide, "Remote Debugger", arch);
            if (File.Exists(Path.Combine(dir, "msvsmon.exe"))) return dir;
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> CandidateIdeFolders()
    {
        string? fromDte = null;
        try
        {
            if (Dte.Find() is { } dte) fromDte = Path.GetDirectoryName((string)Dispatch.Get(dte, Dispatch.Dte, Dispatch.DteFullName)!);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { }
        if (fromDte is not null) yield return fromDte;
        if (VsWhereInstallPath() is { } install) yield return Path.Combine(install, "Common7", "IDE");
    }

    private static string? VsWhereInstallPath()
    {
        var vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere)) return null;
        try
        {
            var psi = new ProcessStartInfo(vswhere) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (var a in new[] { "-latest", "-prerelease", "-products", "*", "-property", "installationPath" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(10_000);
            return output.Length > 0 ? output : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>Finds Visual Studio automation objects in the Running Object Table.</summary>
    [SupportedOSPlatform("windows")]
    private static class Dte
    {
        /// <summary>The instance debugging this process; with none, the only running instance.</summary>
        public static object? Find()
        {
            var all = All();
            var self = Environment.ProcessId;
            foreach (var dte in all)
            {
                try
                {
                    var debugger = Dispatch.Get(dte, Dispatch.Dte, Dispatch.DteDebugger)!;
                    var processes = Dispatch.Get(debugger, Dispatch.Debugger, Dispatch.DebuggerDebuggedProcesses)!;
                    if (Dispatch.Items(processes, Dispatch.Processes).Any(p => (int)Dispatch.Get(p, Dispatch.Process, Dispatch.ProcessId)! == self))
                        return dte;
                }
                catch (COMException) { }
            }
            return all.Count == 1 ? all[0] : null;
        }

        private static List<object> All()
        {
            var found = new List<object>();
            if (GetRunningObjectTable(0, out var rot) != 0 || CreateBindCtx(0, out var ctx) != 0) return found;
            rot.EnumRunning(out var monikers);
            var one = new IMoniker[1];
            while (monikers.Next(1, one, IntPtr.Zero) == 0)
            {
                try
                {
                    one[0].GetDisplayName(ctx, null, out var name);
                    if (!name.StartsWith("!VisualStudio.DTE.", StringComparison.Ordinal)) continue;
                    if (rot.GetObject(one[0], out var dte) == 0) found.Add(dte);
                }
                catch (COMException) { }
            }
            return found;
        }

        [DllImport("ole32.dll")]
        private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable prot);

        [DllImport("ole32.dll")]
        private static extern int CreateBindCtx(int reserved, out IBindCtx ppbc);
    }
}
