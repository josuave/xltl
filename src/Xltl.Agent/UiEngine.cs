using System.Drawing;
using System.Drawing.Imaging;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using System.Runtime.InteropServices;
using Xltl.Protocol;
using ControlType = FlaUI.Core.Definitions.ControlType;

namespace Xltl.Agent;

/// <summary>UI Automation (UIA3 via FlaUI): resolves selectors and performs actions.</summary>
public sealed class UiEngine : IDisposable
{
    /// <summary>How long a request waits for another in-flight UIA call before failing fast instead of queueing forever.</summary>
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(15);

    private readonly UIA3Automation _automation = new()
    {
        // Bound calls into hung or unresponsive providers (UIA defaults are 2 s / 20 s).
        ConnectionTimeout = TimeSpan.FromSeconds(2),
        TransactionTimeout = TimeSpan.FromSeconds(5),
    };
    private readonly Lock _gate = new();

    /// <summary>Resolves the selector and describes the matches in one critical section.</summary>
    public IReadOnlyList<ElementInfo> Query(Selector selector, int max)
    {
        using var _ = Enter();
        return ResolveCore(selector, max).Select(e => Describe(e)).ToList();
    }

    public IReadOnlyList<AutomationElement> Resolve(Selector selector, int max)
    {
        using var _ = Enter();
        return ResolveCore(selector, max);
    }

    private IReadOnlyList<AutomationElement> ResolveCore(Selector selector, int max)
    {
        {
            IEnumerable<AutomationElement> current = selector.ProcessId > 0
                ? TopWindows(selector.ProcessId)
                : [_automation.GetDesktop()];
            var cf = _automation.ConditionFactory;

            foreach (var step in selector.Steps)
            {
                IEnumerable<AutomationElement> next = step.Kind switch
                {
                    SelectorKind.TopWindow => current.Where(w => NameMatches(w, step.Name, step.Exact) && AutomationIdMatches(w, step.Value)),
                    SelectorKind.Child => current.SelectMany(root => root.FindAllChildren()),
                    _ => current.SelectMany(root => root.FindAllDescendants(Condition(cf, step))).Where(e => PostFilter(e, step)),
                };
                current = step.Nth >= 0 ? next.Skip(step.Nth).Take(1).ToList() : next.ToList();
            }
            return current.Take(max).ToList();
        }
    }

    /// <summary>
    /// Walks the UIA tree under each element the selector matches, depth first, in the same child order that
    /// <see cref="SelectorKind.Child"/> steps resolve, so each node can be addressed again by its index path.
    /// </summary>
    public SnapshotReply Snapshot(SnapshotRequest r)
    {
        var maxDepth = r.MaxDepth > 0 ? r.MaxDepth : 40;
        var budget = r.MaxNodes > 0 ? r.MaxNodes : 2000;
        var reply = new SnapshotReply();
        using var _ = Enter();
        var roots = ResolveCore(r.Selector, r.MaxRoots > 0 ? r.MaxRoots : 32);
        for (var i = 0; i < roots.Count && budget > 0; i++)
        {
            budget--;
            var root = new SnapshotNode { Element = Describe(roots[i], SnapshotTextLimit), Index = i };
            Walk(roots[i], root, 1);
            reply.Roots.Add(root);
        }
        reply.Truncated = budget <= 0;
        return reply;

        void Walk(AutomationElement element, SnapshotNode node, int depth)
        {
            AutomationElement[] children;
            try { children = element.FindAllChildren(); }
            catch (Exception e) when (e is COMException or TimeoutException or FlaUI.Core.Exceptions.ElementNotAvailableException)
            {
                return; // The element went away or its provider is not answering: keep what we have.
            }
            if (children.Length == 0) return;
            if (depth > maxDepth)
            {
                node.ChildrenTruncated = true;
                return;
            }
            for (var i = 0; i < children.Length; i++)
            {
                if (budget <= 0)
                {
                    node.ChildrenTruncated = true;
                    return;
                }
                ElementInfo info;
                try { info = Describe(children[i], SnapshotTextLimit); }
                catch (Exception e) when (e is COMException or TimeoutException or FlaUI.Core.Exceptions.ElementNotAvailableException)
                {
                    continue;
                }
                if (info.IsOffscreen && !r.IncludeOffscreen) continue;
                budget--;
                var child = new SnapshotNode { Element = info, Index = i };
                node.Children.Add(child);
                Walk(children[i], child, depth + 1);
            }
        }
    }

    /// <summary>Text pattern content per snapshot node. Documents can be huge; a snapshot only needs a hint.</summary>
    private const int SnapshotTextLimit = 512;

    public ElementInfo Describe(AutomationElement e) => Describe(e, 4096);

    private static ElementInfo Describe(AutomationElement e, int textLimit)
    {
        var r = e.BoundingRectangle;
        var info = new ElementInfo
        {
            AutomationId = e.Properties.AutomationId.ValueOrDefault ?? "",
            Name = e.Properties.Name.ValueOrDefault ?? "",
            ControlType = e.Properties.ControlType.ValueOrDefault.ToString(),
            ClassName = e.Properties.ClassName.ValueOrDefault ?? "",
            Bounds = new Protocol.Rect { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height },
            IsEnabled = e.Properties.IsEnabled.ValueOrDefault,
            IsOffscreen = e.Properties.IsOffscreen.ValueOrDefault,
            HasKeyboardFocus = e.Properties.HasKeyboardFocus.ValueOrDefault,
            ToggleState = -1,
        };
        if (e.Patterns.Value.TryGetPattern(out var value)) info.Value = value.Value.ValueOrDefault ?? "";
        if (e.Patterns.Text.TryGetPattern(out var text)) info.Text = text.DocumentRange.GetText(textLimit);
        if (e.Patterns.Toggle.TryGetPattern(out var toggle)) info.ToggleState = (int)toggle.ToggleState.ValueOrDefault;
        // UIA reports a minimized window as on screen (parked at -32000,-32000). Nobody can see it, so call it offscreen.
        if (e.Patterns.Window.TryGetPattern(out var window)
            && window.WindowVisualState.ValueOrDefault == FlaUI.Core.Definitions.WindowVisualState.Minimized)
            info.IsOffscreen = true;
        return info;
    }

    /// <summary>Performs an action. Returns true if real (SendInput) input was used.</summary>
    public bool Act(AutomationElement e, ActionKind action, string text, Protocol.InputMode input)
    {
        using var _ = Enter();
        {
            var patternOk = input != Protocol.InputMode.Real;
            var realOk = input != Protocol.InputMode.Pattern;
            switch (action)
            {
                case ActionKind.Click:
                    if (patternOk && e.Patterns.Invoke.TryGetPattern(out var inv)) { inv.Invoke(); return false; }
                    if (patternOk && e.Patterns.Toggle.TryGetPattern(out var tg)) { tg.Toggle(); return false; }
                    if (patternOk && e.Patterns.SelectionItem.TryGetPattern(out var si)) { si.Select(); return false; }
                    return Real(realOk, () => e.Click());
                case ActionKind.DoubleClick: return Real(realOk, () => e.DoubleClick());
                case ActionKind.RightClick: return Real(realOk, () => e.RightClick());
                case ActionKind.Focus: e.Focus(); return false;
                case ActionKind.Fill:
                    if (patternOk && e.Patterns.Value.TryGetPattern(out var vp) && !vp.IsReadOnly.ValueOrDefault)
                    {
                        vp.SetValue(text);
                        return false;
                    }
                    return Real(realOk, () =>
                    {
                        e.Focus();
                        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
                        Keyboard.Type(text);
                    });
                case ActionKind.Type: return Real(realOk, () => { e.Focus(); Keyboard.Type(text); });
                case ActionKind.Press: return Real(realOk, () => { e.Focus(); Keyboard.TypeSimultaneously(KeyChord.Parse(text)); });
                case ActionKind.Check: return SetToggle(e, ToggleState.On, realOk);
                case ActionKind.Uncheck: return SetToggle(e, ToggleState.Off, realOk);
                case ActionKind.Expand: e.Patterns.ExpandCollapse.Pattern.Expand(); return false;
                case ActionKind.Collapse: e.Patterns.ExpandCollapse.Pattern.Collapse(); return false;
                case ActionKind.Select: e.Patterns.SelectionItem.Pattern.Select(); return false;
                default: throw new ArgumentOutOfRangeException(nameof(action), action, "Unsupported action.");
            }
        }
    }

    public byte[] Screenshot(AutomationElement? e)
    {
        // A full-screen capture needs no UIA, so it must work even while a UIA call is stuck (failure screenshots).
        if (e is null) return Png(Capture.Screen());
        using var _ = Enter();
        return Png(Capture.Element(e));
    }

    private static byte[] Png(CaptureImage image)
    {
        using (image)
        using (var ms = new MemoryStream())
        {
            image.Bitmap.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    private Held Enter()
    {
        if (!_gate.TryEnter(GateTimeout))
            throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable,
                "UI engine is busy: a previous UI Automation call has not returned (target app may be hung)."));
        return new Held(_gate);
    }

    private readonly struct Held(Lock gate) : IDisposable
    {
        public void Dispose() => gate.Exit();
    }

    private static bool SetToggle(AutomationElement e, ToggleState want, bool realOk)
    {
        var t = e.Patterns.Toggle.Pattern;
        for (var i = 0; i < 3 && t.ToggleState.Value != want; i++) t.Toggle();
        if (t.ToggleState.Value != want && realOk) { e.Click(); return true; }
        return false;
    }

    private static bool Real(bool allowed, Action act)
    {
        if (!allowed) throw new InvalidOperationException("No UIA pattern supports this action and real input is disabled (InputMode.Pattern).");
        act();
        return true;
    }

    private IEnumerable<AutomationElement> TopWindows(int pid)
    {
        // Inside Windows Sandbox, UIA3 reports ProcessId = 0 for every element, so FlaUI's
        // Application.GetAllTopLevelWindows (a ProcessId condition) finds nothing. Ask Win32 for each window's owner instead.
        return _automation.GetDesktop().FindAllChildren()
            .Where(w => w.Properties.NativeWindowHandle.TryGetValue(out var hwnd)
                        && GetWindowThreadProcessId(hwnd, out var owner) != 0 && owner == pid)
            .ToList();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out int processId);

    private static ConditionBase Condition(ConditionFactory cf, SelectorStep s) => s.Kind switch
    {
        SelectorKind.AutomationId => cf.ByAutomationId(s.Value),
        SelectorKind.Name when s.Exact => cf.ByName(s.Value),
        SelectorKind.ControlType or SelectorKind.Role => cf.ByControlType(Enum.Parse<ControlType>(s.Value, ignoreCase: true)),
        SelectorKind.ClassName => cf.ByClassName(s.Value),
        _ => TrueCondition.Default,
    };

    private static bool PostFilter(AutomationElement e, SelectorStep s) => s.Kind switch
    {
        SelectorKind.Name when !s.Exact => NameMatches(e, s.Value, exact: false),
        SelectorKind.Role when s.Name.Length > 0 => NameMatches(e, s.Name, s.Exact),
        _ => true,
    };

    private static bool NameMatches(AutomationElement e, string name, bool exact)
    {
        if (name.Length == 0) return true;
        var actual = e.Properties.Name.ValueOrDefault ?? "";
        return exact ? actual == name : actual.Contains(name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool AutomationIdMatches(AutomationElement e, string automationId) =>
        automationId.Length == 0 || e.Properties.AutomationId.ValueOrDefault == automationId;

    public void Dispose() => _automation.Dispose();
}

/// <summary>Parses Playwright-style chords like "Control+Shift+S" or "Enter".</summary>
public static class KeyChord
{
    private static readonly Dictionary<string, VirtualKeyShort> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Control"] = VirtualKeyShort.CONTROL, ["Ctrl"] = VirtualKeyShort.CONTROL,
        ["Shift"] = VirtualKeyShort.SHIFT, ["Alt"] = VirtualKeyShort.ALT,
        ["Meta"] = VirtualKeyShort.LWIN, ["Win"] = VirtualKeyShort.LWIN,
        ["Enter"] = VirtualKeyShort.ENTER, ["Escape"] = VirtualKeyShort.ESCAPE, ["Esc"] = VirtualKeyShort.ESCAPE,
        ["Tab"] = VirtualKeyShort.TAB, ["Backspace"] = VirtualKeyShort.BACK, ["Delete"] = VirtualKeyShort.DELETE,
        ["Space"] = VirtualKeyShort.SPACE, ["ArrowUp"] = VirtualKeyShort.UP, ["ArrowDown"] = VirtualKeyShort.DOWN,
        ["ArrowLeft"] = VirtualKeyShort.LEFT, ["ArrowRight"] = VirtualKeyShort.RIGHT,
        ["Home"] = VirtualKeyShort.HOME, ["End"] = VirtualKeyShort.END,
        ["PageUp"] = VirtualKeyShort.PRIOR, ["PageDown"] = VirtualKeyShort.NEXT,
    };

    public static VirtualKeyShort[] Parse(string chord) => chord.Split('+').Select(ParseKey).ToArray();

    private static VirtualKeyShort ParseKey(string key)
    {
        if (Aliases.TryGetValue(key, out var k)) return k;
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
            return Enum.Parse<VirtualKeyShort>($"KEY_{char.ToUpperInvariant(key[0])}");
        if (Enum.TryParse<VirtualKeyShort>(key, ignoreCase: true, out var parsed)) return parsed;
        throw new ArgumentException($"Unknown key '{key}' in chord.");
    }
}
