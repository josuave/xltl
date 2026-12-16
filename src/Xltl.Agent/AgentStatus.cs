namespace Xltl.Agent;

public enum AgentState { Starting, Listening, Stopping, Error }

/// <summary>Read-only server status shown by the tray icon. Written by the host lifetime and the token interceptor.</summary>
public sealed class AgentStatus(int port, string artifactsDir)
{
    private long _calls;
    private long _rejected;
    private long _lastCallTicks;

    public int Port { get; } = port;
    public string ArtifactsDir { get; } = artifactsDir;
    public DateTime StartedUtc { get; } = DateTime.UtcNow;
    public AgentState State { get; set; } = AgentState.Starting;
    public string? Error { get; set; }

    public long Calls => Interlocked.Read(ref _calls);
    public long Rejected => Interlocked.Read(ref _rejected);

    public DateTime? LastCallUtc =>
        Interlocked.Read(ref _lastCallTicks) is var t and > 0 ? new DateTime(t, DateTimeKind.Utc) : null;

    public void RecordCall()
    {
        Interlocked.Increment(ref _calls);
        Interlocked.Exchange(ref _lastCallTicks, DateTime.UtcNow.Ticks);
    }

    public void RecordRejected() => Interlocked.Increment(ref _rejected);
}
