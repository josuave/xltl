using System.Diagnostics;

namespace Xltl;

/// <summary>Retry loop behind auto-wait and Expect. Backs off 0, 20, 50, 100, 100, 250, 500 ms...</summary>
internal static class Poll
{
    private static readonly int[] Delays = [0, 20, 50, 100, 100, 250, 500];

    /// <summary>Budget for the single attempt made when the timeout is zero.</summary>
    internal static readonly TimeSpan MinAttemptBudget = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Runs <paramref name="attempt"/> until it returns (true, value) or the timeout elapses.
    /// The token passed to each attempt is cancelled at the deadline, so a hung agent call cannot outlive the timeout.
    /// </summary>
    public static async Task<T> UntilAsync<T>(
        Func<CancellationToken, Task<(bool Done, T Value, string? Reason)>> attempt,
        TimeSpan timeout,
        Func<string?, Exception> onTimeout,
        CancellationToken ct = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout > TimeSpan.Zero ? timeout : MinAttemptBudget);
        var token = deadline.Token;

        var sw = Stopwatch.StartNew();
        string? lastReason = null;
        try
        {
            for (var i = 0; ; i++)
            {
                var delay = Delays[Math.Min(i, Delays.Length - 1)];
                if (delay > 0) await Task.Delay(delay, token);
                var (done, value, reason) = await attempt(token);
                if (done) return value;
                lastReason = reason ?? lastReason;
                if (sw.Elapsed >= timeout) throw onTimeout(lastReason);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw onTimeout(lastReason ?? "agent did not respond in time");
        }
    }
}

public sealed class XltlTimeoutException(string message) : TimeoutException(message);
