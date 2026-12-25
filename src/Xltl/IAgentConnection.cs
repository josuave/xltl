using Xltl.Protocol;

namespace Xltl;

/// <summary>Calls into the in-sandbox agent. The gRPC implementation is <see cref="GrpcAgentConnection"/>.</summary>
internal interface IAgentConnection : IAsyncDisposable
{
    Task<HelloReply> HelloAsync(CancellationToken ct = default);
    Task<RunReply> RunAsync(RunRequest request, CancellationToken ct = default);
    Task<LaunchReply> LaunchAsync(LaunchRequest request, CancellationToken ct = default);
    Task<ResetReply> ResetAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Protocol.ElementInfo>> QueryAsync(Selector selector, int maxResults, CancellationToken ct = default);
    Task<ActReply> ActAsync(ActRequest request, CancellationToken ct = default);
    Task<byte[]> ScreenshotAsync(Selector? selector, CancellationToken ct = default);
    Task<byte[]> ReadFileAsync(string path, CancellationToken ct = default);
    Task WriteFileAsync(string path, byte[] content, CancellationToken ct = default);
    Task<SnapshotReply> SnapshotAsync(SnapshotRequest request, CancellationToken ct = default);
    Task<DebuggerStatusReply> DebuggerStatusAsync(int processId, CancellationToken ct = default);
}
