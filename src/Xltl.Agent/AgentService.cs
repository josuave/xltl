using System.Diagnostics;
using Google.Protobuf;
using Grpc.Core;
using Xltl.Protocol;

namespace Xltl.Agent;

public sealed class AgentService(UiEngine ui, ProcessTracker processes) : Protocol.Agent.AgentBase
{
    private static readonly string AgentVersion = typeof(AgentService).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    public override Task<HelloReply> Hello(HelloRequest request, ServerCallContext context) =>
        Task.FromResult(new HelloReply
        {
            AgentVersion = AgentVersion,
            OsVersion = Environment.OSVersion.VersionString,
            UserName = Environment.UserName,
            InteractiveSession = Environment.UserInteractive,
        });

    public override async Task<RunReply> Run(RunRequest r, ServerCallContext context)
    {
        var psi = new ProcessStartInfo(r.FileName, r.Arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (r.WorkingDirectory.Length > 0) psi.WorkingDirectory = r.WorkingDirectory;
        using var p = Process.Start(psi) ?? throw new RpcException(new Status(StatusCode.InvalidArgument, $"Could not start {r.FileName}."));
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        cts.CancelAfter(r.TimeoutMs > 0 ? r.TimeoutMs : 300_000);
        var timedOut = false;
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            timedOut = true;
            p.Kill(entireProcessTree: true);
        }
        return new RunReply { ExitCode = timedOut ? -1 : p.ExitCode, Stdout = await stdout, Stderr = await stderr, TimedOut = timedOut };
    }

    public override Task<LaunchReply> Launch(LaunchRequest r, ServerCallContext context) =>
        Task.FromResult(new LaunchReply { ProcessId = processes.Start(r.FileName, r.Arguments, r.WorkingDirectory).Id });

    public override Task<ResetReply> Reset(ResetRequest request, ServerCallContext context) =>
        Task.FromResult(new ResetReply { Killed = processes.KillAll() });

    public override Task<QueryReply> Query(QueryRequest r, ServerCallContext context)
    {
        var reply = new QueryReply();
        reply.Elements.AddRange(ui.Query(r.Selector, r.MaxResults > 0 ? r.MaxResults : 100));
        return Task.FromResult(reply);
    }

    public override Task<SnapshotReply> Snapshot(SnapshotRequest r, ServerCallContext context) =>
        Task.FromResult(ui.Snapshot(r));

    public override Task<ActReply> Act(ActRequest r, ServerCallContext context)
    {
        var matches = ui.Resolve(r.Selector, 2);
        if (matches.Count != 1)
            throw new RpcException(new Status(StatusCode.FailedPrecondition, $"Selector matched {matches.Count} elements; actions need exactly one."));
        return Task.FromResult(new ActReply { UsedRealInput = ui.Act(matches[0], r.Action, r.Text, r.Input) });
    }

    public override Task<ScreenshotReply> Screenshot(ScreenshotRequest r, ServerCallContext context)
    {
        var target = r.Selector is { Steps.Count: > 0 } ? ui.Resolve(r.Selector, 1).FirstOrDefault() : null;
        return Task.FromResult(new ScreenshotReply { Png = ByteString.CopyFrom(ui.Screenshot(target)) });
    }

    public override async Task<ReadFileReply> ReadFile(ReadFileRequest r, ServerCallContext context) =>
        new() { Content = ByteString.CopyFrom(await File.ReadAllBytesAsync(r.Path, context.CancellationToken)) };

    public override async Task<WriteFileReply> WriteFile(WriteFileRequest r, ServerCallContext context)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(r.Path))!);
        await File.WriteAllBytesAsync(r.Path, r.Content.ToByteArray(), context.CancellationToken);
        return new WriteFileReply();
    }

    public override Task<DebuggerStatusReply> DebuggerStatus(DebuggerStatusRequest r, ServerCallContext context)
    {
        try
        {
            using var p = Process.GetProcessById(r.ProcessId);
            if (p.HasExited) return Task.FromResult(new DebuggerStatusReply { Exited = true });
            return Task.FromResult(new DebuggerStatusReply { Attached = CheckRemoteDebuggerPresent(p.Handle, out var attached) && attached });
        }
        catch (ArgumentException)
        {
            return Task.FromResult(new DebuggerStatusReply { Exited = true });
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CheckRemoteDebuggerPresent(IntPtr process, out bool debuggerPresent);
}
