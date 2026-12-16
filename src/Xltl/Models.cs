using Wire = Xltl.Protocol;

namespace Xltl;

/// <summary>A snapshot of one UI Automation element, taken when it was queried.</summary>
public sealed record ElementInfo
{
    /// <summary>UIA AutomationId (WPF: the element's <c>x:Name</c>).</summary>
    public string AutomationId { get; init; } = "";

    /// <summary>UIA Name, usually the label or accessible name.</summary>
    public string Name { get; init; } = "";

    /// <summary>UIA control type name, such as <c>Button</c>. See <see cref="Xltl.ControlType"/>.</summary>
    public string ControlType { get; init; } = "";

    /// <summary>UIA ClassName.</summary>
    public string ClassName { get; init; } = "";

    /// <summary>Bounding rectangle in screen pixels inside the sandbox.</summary>
    public ElementBounds Bounds { get; init; }

    /// <summary>Whether the element accepts input.</summary>
    public bool IsEnabled { get; init; }

    /// <summary>Whether the element is scrolled out of view or hidden.</summary>
    public bool IsOffscreen { get; init; }

    /// <summary>Whether the element has keyboard focus.</summary>
    public bool HasKeyboardFocus { get; init; }

    /// <summary>Value pattern value (text boxes, combo boxes), or empty.</summary>
    public string Value { get; init; } = "";

    /// <summary>Text pattern content (documents, rich text), or empty.</summary>
    public string Text { get; init; } = "";

    /// <summary>Toggle pattern state (check boxes, toggle buttons).</summary>
    public ToggleState ToggleState { get; init; } = ToggleState.Unsupported;

    internal static ElementInfo From(Wire.ElementInfo e) => new()
    {
        AutomationId = e.AutomationId,
        Name = e.Name,
        ControlType = e.ControlType,
        ClassName = e.ClassName,
        Bounds = e.Bounds is { } b ? new ElementBounds(b.X, b.Y, b.Width, b.Height) : default,
        IsEnabled = e.IsEnabled,
        IsOffscreen = e.IsOffscreen,
        HasKeyboardFocus = e.HasKeyboardFocus,
        Value = e.Value,
        Text = e.Text,
        ToggleState = e.ToggleState is >= 0 and <= 2 ? (ToggleState)e.ToggleState : ToggleState.Unsupported,
    };
}

/// <summary>An element's bounding rectangle in screen pixels.</summary>
public readonly record struct ElementBounds(double X, double Y, double Width, double Height);

/// <summary>State of an element that supports the UIA Toggle pattern.</summary>
public enum ToggleState
{
    /// <summary>The element has no toggle state.</summary>
    Unsupported = -1,
    /// <summary>Unchecked.</summary>
    Off = 0,
    /// <summary>Checked.</summary>
    On = 1,
    /// <summary>Neither checked nor unchecked (three-state check boxes).</summary>
    Indeterminate = 2,
}

/// <summary>How an action drives the element.</summary>
public enum InputMode
{
    /// <summary>Use a UI Automation pattern when the element supports one, otherwise real mouse and keyboard input.</summary>
    Auto = 0,
    /// <summary>Only UI Automation patterns. Works without a visible sandbox window.</summary>
    Pattern = 1,
    /// <summary>Only real mouse and keyboard input, like a user. Needs a visible, unlocked sandbox window.</summary>
    Real = 2,
}

/// <summary>Result of <see cref="WindowsSandbox.RunAsync"/>.</summary>
/// <param name="ExitCode">The process exit code.</param>
/// <param name="StandardOutput">Everything the process wrote to stdout.</param>
/// <param name="StandardError">Everything the process wrote to stderr.</param>
/// <param name="TimedOut">True if the process was killed because it ran past its timeout.</param>
public sealed record RunResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut)
{
    internal static RunResult From(Wire.RunReply r) => new(r.ExitCode, r.Stdout, r.Stderr, r.TimedOut);
}

/// <summary>What the in-sandbox agent reported when it connected.</summary>
/// <param name="AgentVersion">Agent assembly version. Always equals the host library version.</param>
/// <param name="OsVersion">Windows version inside the sandbox.</param>
/// <param name="UserName">The guest user the agent runs as.</param>
/// <param name="InteractiveSession">True if the agent runs in an interactive desktop session (needed for real input).</param>
public sealed record AgentInfo(string AgentVersion, string OsVersion, string UserName, bool InteractiveSession)
{
    internal static AgentInfo From(Wire.HelloReply h) => new(h.AgentVersion, h.OsVersion, h.UserName, h.InteractiveSession);
}
