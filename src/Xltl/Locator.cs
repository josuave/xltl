using Xltl.Protocol;

namespace Xltl;

/// <summary>
/// A lazy, re-resolvable query for UI elements, like a Playwright locator.
/// Nothing is looked up until an action or assertion runs; each action auto-waits for actionability.
/// </summary>
public sealed class Locator
{
    private readonly IAgentConnection _agent;
    private readonly int _processId;
    private readonly IReadOnlyList<SelectorStep> _steps;

    internal Locator(IAgentConnection agent, int processId, IReadOnlyList<SelectorStep> steps, TimeSpan defaultTimeout,
        Tracing? tracing = null)
    {
        _agent = agent;
        _processId = processId;
        _steps = steps;
        DefaultTimeout = defaultTimeout;
        Tracing = tracing;
    }

    public TimeSpan DefaultTimeout { get; }

    internal Tracing? Tracing { get; }

    internal Selector Selector
    {
        get
        {
            var s = new Selector { ProcessId = _processId };
            s.Steps.AddRange(_steps.Select(x => x.Clone()));
            return s;
        }
    }

    // ---- Composition ----

    public Locator GetByAutomationId(string automationId) =>
        Then(new SelectorStep { Kind = SelectorKind.AutomationId, Value = automationId, Exact = true, Nth = -1 });

    public Locator GetByName(string name, bool exact = true) =>
        Then(new SelectorStep { Kind = SelectorKind.Name, Value = name, Exact = exact, Nth = -1 });

    public Locator GetByRole(ControlType role, string? name = null, bool exact = true) =>
        Then(new SelectorStep { Kind = SelectorKind.Role, Value = role.ToString(), Name = name ?? "", Exact = exact, Nth = -1 });

    public Locator GetByClassName(string className) =>
        Then(new SelectorStep { Kind = SelectorKind.ClassName, Value = className, Exact = true, Nth = -1 });

    public Locator Nth(int index)
    {
        if (_steps.Count == 0) throw new InvalidOperationException("Nth needs a preceding selector.");
        var last = _steps[^1].Clone();
        last.Nth = index;
        return new(_agent, _processId, [.. _steps.Take(_steps.Count - 1), last], DefaultTimeout, Tracing);
    }

    public Locator First => Nth(0);

    private Locator Then(SelectorStep step) => new(_agent, _processId, [.. _steps, step], DefaultTimeout, Tracing);

    // ---- Queries (no waiting) ----

    public async Task<int> CountAsync(CancellationToken ct = default) => (await _agent.QueryAsync(Selector, 1000, ct)).Count;

    /// <summary>True if exactly one element matches and it is on screen; false if none match.</summary>
    /// <exception cref="StrictModeViolationException">More than one element matches.</exception>
    public async Task<bool> IsVisibleAsync(CancellationToken ct = default)
    {
        var el = await QuerySingleAsync(ct);
        return el is not null && !el.IsOffscreen;
    }

    /// <summary>The single match, or null if none. Throws on several matches (strict mode).</summary>
    internal async Task<ElementInfo?> QuerySingleAsync(CancellationToken ct)
    {
        var els = await _agent.QueryAsync(Selector, 8, ct);
        if (els.Count > 1) throw new StrictModeViolationException(this, els);
        return els.Count == 1 ? els[0] : null;
    }

    // ---- Waiting reads ----

    public Task<string> TextAsync(LocatorOptions? o = null, CancellationToken ct = default) =>
        Traced("Text", before: false, async onResolved =>
        {
            var el = await ResolveAsync(Actionability.Attached, o, ct);
            await onResolved(el);
            return el.Text.Length > 0 ? el.Text : el.Name;
        }, ct);

    public Task<string> ValueAsync(LocatorOptions? o = null, CancellationToken ct = default) =>
        Traced("Value", before: false, async onResolved =>
        {
            var el = await ResolveAsync(Actionability.Attached, o, ct);
            await onResolved(el);
            return el.Value;
        }, ct);

    public Task<ElementInfo> InfoAsync(LocatorOptions? o = null, CancellationToken ct = default) =>
        ResolveAsync(Actionability.Attached, o, ct);

    public Task WaitForAsync(LocatorOptions? o = null, CancellationToken ct = default) =>
        Traced("WaitFor", before: false, async onResolved =>
        {
            await onResolved(await ResolveAsync(Actionability.Visible, o, ct));
            return true;
        }, ct);

    // ---- Actions (auto-wait for visible + enabled + stable) ----

    public Task ClickAsync(ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Click, null, o, ct);
    public Task DoubleClickAsync(ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.DoubleClick, null, o, ct);
    public Task RightClickAsync(ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.RightClick, null, o, ct);
    public Task FillAsync(string value, ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Fill, value, o, ct);
    public Task TypeAsync(string text, ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Type, text, o, ct);
    public Task PressAsync(string keys, ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Press, keys, o, ct);
    public Task FocusAsync(ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Focus, null, o, ct);
    public Task CheckAsync(ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Check, null, o, ct);
    public Task UncheckAsync(ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Uncheck, null, o, ct);
    public Task ExpandAsync(ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Expand, null, o, ct);
    public Task CollapseAsync(ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Collapse, null, o, ct);
    public Task SelectAsync(ActionOptions? o = null, CancellationToken ct = default) => ActAsync(ActionKind.Select, null, o, ct);

    public Task<byte[]> ScreenshotAsync(CancellationToken ct = default) => _agent.ScreenshotAsync(Selector, ct);

    private Task ActAsync(ActionKind kind, string? text, ActionOptions? o, CancellationToken ct) =>
        Traced(text is null ? kind.ToString() : $"{kind} \"{text}\"", before: true, async onResolved =>
        {
            var need = o?.Force == true ? Actionability.Attached : Actionability.Stable;
            var timeout = o?.Timeout ?? DefaultTimeout;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var traced = false;
            while (true)
            {
                var left = timeout - clock.Elapsed;
                var el = await ResolveAsync(need, (o ?? new ActionOptions()) with { Timeout = left > TimeSpan.Zero ? left : TimeSpan.Zero }, ct);
                if (!traced)
                {
                    await onResolved(el);
                    traced = true;
                }
                try
                {
                    await _agent.ActAsync(new ActRequest
                    {
                        Selector = Selector,
                        Action = kind,
                        Text = text ?? "",
                        Input = o?.Input ?? Protocol.InputMode.Auto,
                    }, ct);
                    return true;
                }
                // The agent resolves the selector again to act. If the UI rebuilt the element in between
                // (WPF apps do this while starting up), it matches nothing: wait for it again, like Playwright.
                catch (Grpc.Core.RpcException e) when (e.StatusCode == Grpc.Core.StatusCode.FailedPrecondition && clock.Elapsed < timeout)
                {
                }
            }
        }, ct);

    private Task<T> Traced<T>(string title, bool before, Func<Func<ElementInfo, Task>, Task<T>> body, CancellationToken ct) =>
        Tracing is { IsRecording: true } t
            ? t.RecordAsync("action", title, this, before, body, ct)
            : body(static _ => Task.CompletedTask);

    internal async Task<ElementInfo> ResolveAsync(Actionability need, LocatorOptions? o, CancellationToken ct)
    {
        Rect? previous = null;
        return await Poll.UntilAsync<ElementInfo>(async token =>
        {
            var els = await _agent.QueryAsync(Selector, 8, token);
            if (els.Count == 0) return (false, null!, "no element matches");
            if (els.Count > 1)
                throw new StrictModeViolationException(this, els);
            var el = els[0];
            if (need >= Actionability.Visible && el.IsOffscreen) return (false, el, "element is offscreen");
            if (need >= Actionability.Enabled && !el.IsEnabled) return (false, el, "element is disabled");
            if (need >= Actionability.Stable)
            {
                var stable = previous is not null && previous.Equals(el.Bounds);
                previous = el.Bounds;
                if (!stable) return (false, el, "element is not stable");
            }
            return (true, el, null);
        }, o?.Timeout ?? DefaultTimeout, reason => new XltlTimeoutException(
            $"Timed out after {(o?.Timeout ?? DefaultTimeout).TotalMilliseconds} ms waiting for {this}: {reason}."), ct);
    }

    public override string ToString() => SelectorFormatter.Format(_processId, _steps);
}

public record LocatorOptions
{
    public TimeSpan? Timeout { get; init; }
}

public sealed record ActionOptions : LocatorOptions
{
    /// <summary>Skip visible/enabled/stable checks.</summary>
    public bool Force { get; init; }
    public Protocol.InputMode Input { get; init; } = Protocol.InputMode.Auto;
}

internal enum Actionability { Attached, Visible, Enabled, Stable }

public sealed class StrictModeViolationException(Locator locator, IReadOnlyList<ElementInfo> matches)
    : InvalidOperationException(
        $"Strict mode violation: {locator} resolved to {matches.Count}+ elements:\n" +
        string.Join("\n", matches.Take(5).Select((e, i) =>
            $"  {i + 1}) {e.ControlType} name=\"{e.Name}\" automationId=\"{e.AutomationId}\""))
        + "\nUse .Nth(i), .First, or a more specific selector.");

internal static class SelectorFormatter
{
    public static string Format(int processId, IEnumerable<SelectorStep> steps)
    {
        var parts = steps.Select(s =>
        {
            var core = s.Kind switch
            {
                SelectorKind.AutomationId => $"GetByAutomationId(\"{s.Value}\")",
                SelectorKind.Name => $"GetByName(\"{s.Value}\")",
                SelectorKind.Role => s.Name.Length > 0 ? $"GetByRole({s.Value}, \"{s.Name}\")" : $"GetByRole({s.Value})",
                SelectorKind.ClassName => $"GetByClassName(\"{s.Value}\")",
                SelectorKind.TopWindow => (s.Name, s.Value) switch
                {
                    ("", "") => "MainWindow",
                    (var n, "") => $"Window(\"{n}\")",
                    ("", var id) => $"Window(automationId: \"{id}\")",
                    var (n, id) => $"Window(\"{n}\", automationId: \"{id}\")",
                },
                _ => s.Kind.ToString(),
            };
            return s.Nth >= 0 ? $"{core}.Nth({s.Nth})" : core;
        });
        var prefix = processId > 0 ? $"App({processId})" : "Desktop";
        return string.Join(".", [prefix, .. parts]);
    }
}
