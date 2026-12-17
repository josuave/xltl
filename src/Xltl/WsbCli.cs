using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Xltl;

/// <summary>Lifecycle operations on Windows Sandbox. Abstracted so tests can fake it.</summary>
internal interface ISandboxBackend
{
    Task StartAsync(string id, string configXml, CancellationToken ct);
    Task ConnectAsync(string id, CancellationToken ct);
    Task<string?> GetIpAsync(string id, CancellationToken ct);
    Task StopAsync(string id, CancellationToken ct);
}

/// <summary>Wraps the wsb.exe CLI (Windows 11 24H2+, Store version of Windows Sandbox).</summary>
internal sealed partial class WsbCli(string executable = "wsb.exe") : ISandboxBackend
{
    /// <summary>The Windows build that ships the wsb CLI (Windows 11 24H2).</summary>
    public const int MinimumBuild = 26100;

    private const int AppSingleUse = unchecked((int)0x800401F6); // CO_E_APPSINGLEUSE: a sandbox is already running.

    private const string SetupHint =
        "xltl needs Windows 11 24H2 (build 26100) or later, Pro/Enterprise/Education, with Windows Sandbox enabled: " +
        "run 'Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM' as admin, reboot, " +
        "then update Windows Sandbox from the Microsoft Store.";

    public async Task StartAsync(string id, string configXml, CancellationToken ct)
    {
        // Windows allows one sandbox per host, and a second `wsb start` fails with an opaque CO_E_APPSINGLEUSE.
        var running = await ListAsync(ct);
        if (running.Count > 0) throw new SandboxException(BusyMessage(running));

        var (code, stdout, stderr) = await TryRunAsync(ct, "start", "--id", id, "--config", configXml);
        if (code == AppSingleUse) throw new SandboxException(BusyMessage(await ListAsync(ct)));
        if (code != 0) throw new SandboxException(FailureMessage("start", code, stdout, stderr) + $" {SetupHint}");
    }

    /// <summary>IDs of the sandboxes running on this host, whether xltl started them or not.</summary>
    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken ct)
    {
        var (code, stdout, stderr) = await TryRunAsync(ct, "list");
        if (code != 0) throw new SandboxException(FailureMessage("list", code, stdout, stderr) + $" {SetupHint}");
        return ParseIds(stdout);
    }

    internal static IReadOnlyList<string> ParseIds(string output) =>
        SandboxId().Matches(output).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    internal static string BusyMessage(IReadOnlyList<string> running) =>
        running.Count == 0
            ? "Another Windows Sandbox started at the same time. Windows allows one sandbox per host: retry once it has closed."
            : $"Another Windows Sandbox is already running (id {string.Join(", ", running)}). Windows allows one sandbox per host: " +
              $"wait for it to close, or close its window (or run 'wsb stop --id {running[0]}') if it is yours, then retry.";

    internal static string NotFoundMessage(string executable, Version os) =>
        os.Build < MinimumBuild
            ? $"Windows Sandbox's wsb CLI needs build {MinimumBuild} or later, and this is build {os.Build}. {SetupHint}"
            : $"Could not run '{executable}', so Windows Sandbox looks missing or disabled. {SetupHint}";

    private static string FailureMessage(string command, int code, string stdout, string stderr) =>
        $"wsb {command} failed with exit code 0x{code:X8}: {stderr.Trim()} {stdout.Trim()}".TrimEnd();

    /// <summary>Opens the client window. Needed for an interactive desktop (real input, screenshots).</summary>
    public async Task ConnectAsync(string id, CancellationToken ct)
    {
        // `wsb connect` opens a window and may not return until it closes, so do not await exit.
        var psi = Psi("connect", "--id", id);
        using var _ = Start(psi);
        await Task.Delay(TimeSpan.FromSeconds(1), ct);
    }

    public async Task<string?> GetIpAsync(string id, CancellationToken ct)
    {
        var (code, stdout, _) = await TryRunAsync(ct, "ip", "--id", id);
        return code == 0 ? ParseIp(stdout) : null;
    }

    public Task StopAsync(string id, CancellationToken ct) => RunAsync(ct, "stop", "--id", id);

    internal static string? ParseIp(string output)
    {
        var m = Ipv4().Match(output);
        return m.Success ? m.Value : null;
    }

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b")]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\b")]
    private static partial Regex SandboxId();

    private async Task RunAsync(CancellationToken ct, params string[] args)
    {
        var (code, stdout, stderr) = await TryRunAsync(ct, args);
        if (code != 0)
            throw new SandboxException($"wsb {args[0]} failed with exit code {code}: {stderr.Trim()} {stdout.Trim()}");
    }

    private async Task<(int Code, string Stdout, string Stderr)> TryRunAsync(CancellationToken ct, params string[] args)
    {
        var psi = Psi(args);
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        using var p = Start(psi);
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // Don't leave a stuck wsb.exe behind after a timeout.
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { }
            throw;
        }
        return (p.ExitCode, await stdout, await stderr);
    }

    private Process Start(ProcessStartInfo psi)
    {
        try
        {
            return Process.Start(psi) ?? throw new SandboxException(NotFoundMessage(executable, Environment.OSVersion.Version));
        }
        catch (Win32Exception e)
        {
            throw new SandboxException(NotFoundMessage(executable, Environment.OSVersion.Version), e);
        }
    }

    private ProcessStartInfo Psi(params string[] args)
    {
        var psi = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }
}

