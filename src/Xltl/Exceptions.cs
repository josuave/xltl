namespace Xltl;

/// <summary>Base class for every exception xltl throws. Catch this to handle any xltl failure.</summary>
public class XltlException : Exception
{
    /// <summary>Creates an exception with a message and an optional cause.</summary>
    public XltlException(string message, Exception? innerException = null) : base(message, innerException) { }
}

/// <summary>The sandbox could not be started, reached or stopped (wsb errors, boot timeout, agent mismatch).</summary>
public class SandboxException : XltlException
{
    /// <summary>Creates an exception with a message and an optional cause.</summary>
    public SandboxException(string message, Exception? innerException = null) : base(message, innerException) { }
}

/// <summary>The in-sandbox agent rejected or failed a call (for example, a process could not be started).</summary>
public sealed class AgentException : XltlException
{
    internal AgentException(Grpc.Core.StatusCode statusCode, string message, Exception? innerException = null)
        : base(message, innerException) => StatusCode = statusCode;

    internal Grpc.Core.StatusCode StatusCode { get; }
}

/// <summary>A locator action or wait did not succeed within its timeout.</summary>
public sealed class XltlTimeoutException : XltlException
{
    internal XltlTimeoutException(string message, Exception? innerException = null) : base(message, innerException) { }
}

/// <summary>An <c>Expect(...)</c> assertion did not hold within its timeout.</summary>
public sealed class XltlAssertionException : XltlException
{
    internal XltlAssertionException(string message) : base(message) { }
}

/// <summary>A locator that must match one element matched several. Narrow it, or use <see cref="Locator.Nth"/> or <see cref="Locator.First"/>.</summary>
public sealed class StrictModeViolationException : XltlException
{
    internal StrictModeViolationException(Locator locator, IReadOnlyList<ElementInfo> matches)
        : base(
            $"Strict mode violation: {locator} resolved to {matches.Count}+ elements:\n" +
            string.Join("\n", matches.Take(5).Select((e, i) =>
                $"  {i + 1}) {e.ControlType} name=\"{e.Name}\" automationId=\"{e.AutomationId}\""))
            + "\nUse .Nth(i), .First, or a more specific selector.")
        => Matches = matches;

    /// <summary>The first few elements that matched.</summary>
    public IReadOnlyList<ElementInfo> Matches { get; }
}
