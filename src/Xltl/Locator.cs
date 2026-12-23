using Xltl.Protocol;
using Wire = Xltl.Protocol;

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

    /// <summary>Timeout for actions, waits and <c>Expect</c> assertions on this locator when none is passed. From <see cref="SandboxOptions.DefaultTimeout"/>.</summary>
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

    /// <summary>Descendants whose UIA AutomationId equals <paramref name="automationId"/>. WPF sets it from <c>x:Name</c>; this is the most stable selector.</summary>
    public Locator GetByAutomationId(string automationId) =>
        Then(new SelectorStep { Kind = SelectorKind.AutomationId, Value = automationId, Exact = true, Nth = -1 });

    /// <summary>Descendants whose UIA Name (label or accessible name) matches.</summary>
    /// <param name="name">The name to match.</param>
    /// <param name="exact">True for a whole-string, case-sensitive match; false for a case-insensitive substring match.</param>
    public Locator GetByName(string name, bool exact = true) =>
        Then(new SelectorStep { Kind = SelectorKind.Name, Value = name, Exact = exact, Nth = -1 });

    /// <summary>Descendants of a control type, optionally with a matching name. Like Playwright's <c>GetByRole</c>.</summary>
    /// <param name="role">The UIA control type.</param>
    /// <param name="name">Optional UIA Name to match.</param>
    /// <param name="exact">True for a whole-string, case-sensitive name match; false for a case-insensitive substring match.</param>
    public Locator GetByRole(ControlType role, string? name = null, bool exact = true) =>
        Then(new SelectorStep { Kind = SelectorKind.Role, Value = role.ToString(), Name = name ?? "", Exact = exact, Nth = -1 });

    /// <summary>Descendants whose UIA ClassName equals <paramref name="className"/>.</summary>
    public Locator GetByClassName(string className) =>
        Then(new SelectorStep { Kind = SelectorKind.ClassName, Value = className, Exact = true, Nth = -1 });

    /// <summary>The match at a zero-based index, in UI Automation tree order. Opts out of strict mode for the last selector.</summary>
    /// <exception cref="InvalidOperationException">This locator has no selector to index.</exception>
    public Locator Nth(int index)
    {
        if (_steps.Count == 0) throw new InvalidOperationException("Nth needs a preceding selector.");
        var last = _steps[^1].Clone();
        last.Nth = index;
        return new(_agent, _processId, [.. _steps.Take(_steps.Count - 1), last], DefaultTimeout, Tracing);
    }

    /// <summary>The first match. Same as <c>Nth(0)</c>.</summary>
    public Locator First => Nth(0);

    private Locator Then(SelectorStep step) => new(_agent, _processId, [.. _steps, step], DefaultTimeout, Tracing);

    /// <summary>The <paramref name="index"/>-th direct child in UIA tree order. Addresses snapshot nodes by position.</summary>
    internal Locator ChildAt(int index) => Then(new SelectorStep { Kind = SelectorKind.Child, Nth = index });

    // ---- Queries (no waiting) ----

    /// <summary>How many elements match right now. Does not wait.</summary>
    public async Task<int> CountAsync(CancellationToken cancellationToken = default) =>
        (await _agent.QueryAsync(Selector, 1000, cancellationToken)).Count;

    /// <summary>True if exactly one element matches and it is on screen; false if none match. Does not wait.</summary>
    /// <exception cref="StrictModeViolationException">More than one element matches.</exception>
    public async Task<bool> IsVisibleAsync(CancellationToken cancellationToken = default)
    {
        var el = await QuerySingleAsync(cancellationToken);
        return el is not null && !el.IsOffscreen;
    }

    /// <summary>The single match, or null if none. Throws on several matches (strict mode).</summary>
    internal async Task<Wire.ElementInfo?> QuerySingleAsync(CancellationToken ct)
    {
        var els = await _agent.QueryAsync(Selector, 8, ct);
        if (els.Count > 1) throw Strict(els);
        return els.Count == 1 ? els[0] : null;
    }

    /// <summary>
    /// Waits for the element, then captures the UI Automation tree under it, like Playwright's aria snapshot.
    /// Print the result to see the tree; each element in it has a ref and a <see cref="UiNode.Locator"/>.
    /// </summary>
    /// <exception cref="XltlTimeoutException">No single element matched in time.</exception>
    /// <exception cref="StrictModeViolationException">More than one element matches.</exception>
    public async Task<UiSnapshot> SnapshotAsync(SnapshotOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new SnapshotOptions();
        if (_steps.Count > 0) await ResolveAsync(Actionability.Attached, options, cancellationToken);
        var reply = await _agent.SnapshotAsync(Request(Selector, options, maxRoots: 1), cancellationToken);
        return UiSnapshot.Build(reply, _ => this);
    }

    internal static Wire.SnapshotRequest Request(Selector selector, SnapshotOptions o, int maxRoots) => new()
    {
        Selector = selector,
        MaxDepth = Math.Max(1, o.MaxDepth),
        MaxNodes = Math.Max(1, o.MaxNodes),
        IncludeOffscreen = o.IncludeOffscreen,
        MaxRoots = maxRoots,
    };

    // ---- Waiting reads ----

    /// <summary>Waits for the element and returns its text (Text pattern content, or its Name when it has none).</summary>
    public Task<string> TextAsync(LocatorOptions? options = null, CancellationToken cancellationToken = default) =>
        Traced("Text", before: false, async onResolved =>
        {
            var el = await ResolveAsync(Actionability.Attached, options, cancellationToken);
            await onResolved(el);
            return el.Text.Length > 0 ? el.Text : el.Name;
        }, cancellationToken);

    /// <summary>Waits for the element and returns its Value pattern value (text boxes, combo boxes).</summary>
    public Task<string> ValueAsync(LocatorOptions? options = null, CancellationToken cancellationToken = default) =>
        Traced("Value", before: false, async onResolved =>
        {
            var el = await ResolveAsync(Actionability.Attached, options, cancellationToken);
            await onResolved(el);
            return el.Value;
        }, cancellationToken);

    /// <summary>Waits for the element to exist and returns a snapshot of its properties.</summary>
    public async Task<ElementInfo> InfoAsync(LocatorOptions? options = null, CancellationToken cancellationToken = default) =>
        ElementInfo.From(await ResolveAsync(Actionability.Attached, options, cancellationToken));

    /// <summary>Waits until exactly one element matches and it is visible.</summary>
    /// <exception cref="XltlTimeoutException">It did not become visible in time.</exception>
    public Task WaitForAsync(LocatorOptions? options = null, CancellationToken cancellationToken = default) =>
        Traced("WaitFor", before: false, async onResolved =>
        {
            await onResolved(await ResolveAsync(Actionability.Visible, options, cancellationToken));
            return true;
        }, cancellationToken);

    // ---- Actions (auto-wait for visible + enabled + stable) ----
    // Every action waits until exactly one element matches and it is visible, enabled and not moving,
    // unless ActionOptions.Force is set. They throw XltlTimeoutException when that doesn't happen in time.

    /// <summary>Clicks the element (Invoke, Toggle or SelectionItem pattern, or a real left click).</summary>
    public Task ClickAsync(ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Click, null, options, cancellationToken);

    /// <summary>Double-clicks the element with real input.</summary>
    public Task DoubleClickAsync(ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.DoubleClick, null, options, cancellationToken);

    /// <summary>Right-clicks the element with real input.</summary>
    public Task RightClickAsync(ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.RightClick, null, options, cancellationToken);

    /// <summary>Replaces the element's value (Value pattern, or select-all and type).</summary>
    public Task FillAsync(string value, ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Fill, value, options, cancellationToken);

    /// <summary>Focuses the element and types <paramref name="text"/> key by key with real keyboard input.</summary>
    public Task TypeAsync(string text, ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Type, text, options, cancellationToken);

    /// <summary>Focuses the element and presses a key or chord, such as <c>"Enter"</c> or <c>"Control+S"</c>.</summary>
    public Task PressAsync(string keys, ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Press, keys, options, cancellationToken);

    /// <summary>Gives the element keyboard focus.</summary>
    public Task FocusAsync(ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Focus, null, options, cancellationToken);

    /// <summary>Turns a check box or toggle on. Does nothing if it already is.</summary>
    public Task CheckAsync(ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Check, null, options, cancellationToken);

    /// <summary>Turns a check box or toggle off. Does nothing if it already is.</summary>
    public Task UncheckAsync(ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Uncheck, null, options, cancellationToken);

    /// <summary>Expands a tree item, combo box or menu (ExpandCollapse pattern).</summary>
    public Task ExpandAsync(ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Expand, null, options, cancellationToken);

    /// <summary>Collapses a tree item, combo box or menu (ExpandCollapse pattern).</summary>
    public Task CollapseAsync(ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Collapse, null, options, cancellationToken);

    /// <summary>Selects a list item, tab or radio button (SelectionItem pattern).</summary>
    public Task SelectAsync(ActionOptions? options = null, CancellationToken cancellationToken = default) =>
        ActAsync(ActionKind.Select, null, options, cancellationToken);

    /// <summary>A PNG of the element's bounds. Does not wait.</summary>
    public Task<byte[]> ScreenshotAsync(CancellationToken cancellationToken = default) =>
        _agent.ScreenshotAsync(Selector, cancellationToken);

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
                        Input = (Wire.InputMode)(o?.Input ?? InputMode.Auto),
                    }, ct);
                    return true;
                }
                // The agent resolves the selector again to act. If the UI rebuilt the element in between
                // (WPF apps do this while starting up), it matches nothing: wait for it again, like Playwright.
                catch (AgentException e) when (e.StatusCode == Grpc.Core.StatusCode.FailedPrecondition && clock.Elapsed < timeout)
                {
                }
            }
        }, ct);

    private Task<T> Traced<T>(string title, bool before, Func<Func<Wire.ElementInfo, Task>, Task<T>> body, CancellationToken ct) =>
        Tracing is { IsRecording: true } t
            ? t.RecordAsync("action", title, this, before, body, ct)
            : body(static _ => Task.CompletedTask);

    internal async Task<Wire.ElementInfo> ResolveAsync(Actionability need, LocatorOptions? o, CancellationToken ct)
    {
        Rect? previous = null;
        return await Poll.UntilAsync<Wire.ElementInfo>(async token =>
        {
            var els = await _agent.QueryAsync(Selector, 8, token);
            if (els.Count == 0) return (false, null!, "no element matches");
            if (els.Count > 1)
                throw Strict(els);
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

    private StrictModeViolationException Strict(IReadOnlyList<Wire.ElementInfo> matches) =>
        new(this, [.. matches.Select(ElementInfo.From)]);

    /// <summary>The locator as code, such as <c>App(1234).MainWindow.GetByName("OK")</c>. Used in error messages and traces.</summary>
    public override string ToString() => SelectorFormatter.Format(_processId, _steps);
}

/// <summary>Options for locator waits and reads.</summary>
public record LocatorOptions
{
    /// <summary>How long to wait. Defaults to <see cref="Locator.DefaultTimeout"/>.</summary>
    public TimeSpan? Timeout { get; init; }
}

/// <summary>Options for locator actions.</summary>
public sealed record ActionOptions : LocatorOptions
{
    /// <summary>Skip visible/enabled/stable checks.</summary>
    public bool Force { get; init; }
    /// <summary>Whether to use UI Automation patterns, real input, or either. Default <see cref="InputMode.Auto"/>.</summary>
    public InputMode Input { get; init; } = InputMode.Auto;
}

internal enum Actionability { Attached, Visible, Enabled, Stable }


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
                SelectorKind.Child => $"Child({s.Nth})",
                SelectorKind.TopWindow => (s.Name, s.Value) switch
                {
                    ("", "") => "MainWindow",
                    (var n, "") => $"Window(\"{n}\")",
                    ("", var id) => $"Window(automationId: \"{id}\")",
                    var (n, id) => $"Window(\"{n}\", automationId: \"{id}\")",
                },
                _ => s.Kind.ToString(),
            };
            return s.Nth >= 0 && s.Kind != SelectorKind.Child ? $"{core}.Nth({s.Nth})" : core;
        });
        var prefix = processId > 0 ? $"App({processId})" : "Desktop";
        return string.Join(".", [prefix, .. parts]);
    }
}
