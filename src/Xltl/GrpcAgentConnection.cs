using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Xltl.Protocol;

namespace Xltl;

internal sealed class GrpcAgentConnection : IAgentConnection
{
    /// <summary>Metadata key carrying the per-sandbox token. Must match the agent's check.</summary>
    public const string TokenHeader = "x-xltl-token";

    private readonly GrpcChannel _channel;
    private readonly Agent.AgentClient _client;
    private readonly Metadata _headers;

    /// <param name="address">Agent endpoint, e.g. http://172.20.0.2:50555.</param>
    /// <param name="token">Shared secret the agent was started with.</param>
    public GrpcAgentConnection(Uri address, string token)
    {
        _channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            MaxReceiveMessageSize = 64 * 1024 * 1024,
            // Surface cancellation as OperationCanceledException so timeouts are reported as timeouts.
            ThrowOperationCanceledOnCancellation = true,
        });
        _client = new Agent.AgentClient(_channel);
        _headers = new Metadata { { TokenHeader, token } };
    }

    /// <summary>Upper bound for any single call (except Run, which uses its own timeout). Guards against a hung agent.</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Upper bound for Hello, which is retried while the sandbox boots.</summary>
    public TimeSpan HelloTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Runs a call, turning gRPC failures into <see cref="AgentException"/> so callers never see Grpc types.</summary>
    private static async Task<T> Invoke<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (RpcException e) { throw new AgentException(e.StatusCode, $"Agent call failed ({e.StatusCode}): {e.Status.Detail}", e); }
    }

    private CallOptions Call(CancellationToken ct, TimeSpan? timeout = null) =>
        new(_headers, DateTime.UtcNow + (timeout ?? CallTimeout), ct);

    public async Task<HelloReply> HelloAsync(CancellationToken ct = default) =>
        await Invoke(async () => await _client.HelloAsync(new HelloRequest { HostVersion = HostVersion.Current }, Call(ct, HelloTimeout)));

    public async Task<RunReply> RunAsync(RunRequest request, CancellationToken ct = default) =>
        await Invoke(async () => await _client.RunAsync(request, Call(ct, TimeSpan.FromMilliseconds(request.TimeoutMs > 0 ? request.TimeoutMs : 300_000) + TimeSpan.FromSeconds(30))));

    public async Task<LaunchReply> LaunchAsync(LaunchRequest request, CancellationToken ct = default) =>
        await Invoke(async () => await _client.LaunchAsync(request, Call(ct)));

    public async Task<ResetReply> ResetAsync(CancellationToken ct = default) =>
        await Invoke(async () => await _client.ResetAsync(new ResetRequest(), Call(ct)));

    public async Task<IReadOnlyList<Protocol.ElementInfo>> QueryAsync(Selector selector, int maxResults, CancellationToken ct = default) =>
        (await Invoke(async () => await _client.QueryAsync(new QueryRequest { Selector = selector, MaxResults = maxResults }, Call(ct)))).Elements;

    public async Task<SnapshotReply> SnapshotAsync(SnapshotRequest request, CancellationToken ct = default) =>
        await Invoke(async () => await _client.SnapshotAsync(request, Call(ct)));

    public async Task<ActReply> ActAsync(ActRequest request, CancellationToken ct = default) =>
        await Invoke(async () => await _client.ActAsync(request, Call(ct)));

    public async Task<byte[]> ScreenshotAsync(Selector? selector, CancellationToken ct = default) =>
        (await Invoke(async () => await _client.ScreenshotAsync(new ScreenshotRequest { Selector = selector }, Call(ct)))).Png.ToByteArray();

    public async Task<byte[]> ReadFileAsync(string path, CancellationToken ct = default) =>
        (await Invoke(async () => await _client.ReadFileAsync(new ReadFileRequest { Path = path }, Call(ct)))).Content.ToByteArray();

    public async Task WriteFileAsync(string path, byte[] content, CancellationToken ct = default) =>
        await Invoke(async () => await _client.WriteFileAsync(new WriteFileRequest { Path = path, Content = ByteString.CopyFrom(content) }, Call(ct)));

    public async Task<DebuggerStatusReply> DebuggerStatusAsync(int processId, CancellationToken ct = default) =>
        await Invoke(async () => await _client.DebuggerStatusAsync(new DebuggerStatusRequest { ProcessId = processId }, Call(ct)));

    public ValueTask DisposeAsync()
    {
        _channel.Dispose();
        return ValueTask.CompletedTask;
    }
}

internal static class HostVersion
{
    public static string Current { get; } =
        typeof(HostVersion).Assembly.GetName().Version?.ToString() ?? "0.0.0";
}
