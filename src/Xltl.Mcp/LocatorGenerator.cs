namespace Xltl.Mcp;

/// <summary>A locator for a snapshot element and the C# that builds it in a test.</summary>
/// <param name="Locator">The locator to act with.</param>
/// <param name="Code">
/// The same locator as test code, such as <c>app.MainWindow.GetByRole(ControlType.Button, "OK")</c>.
/// When <paramref name="Stable"/> is false, a description of the positional locator instead.
/// </param>
/// <param name="Stable">False when no locator by AutomationId, role or name matched only this element, and the element is addressed by its position.</param>
internal sealed record GeneratedLocator(Locator Locator, string Code, bool Stable);

/// <summary>Where a snapshot came from: an app launched in this session, or the whole desktop.</summary>
internal sealed record SnapshotScope(App? App, string Code, string Description, Locator? Desktop)
{
    public bool IsDesktop => App is null;
}

/// <summary>
/// Finds the most readable locator that matches exactly one element, the snapshot element, the way Playwright's
/// codegen does: AutomationId first, then role and name, then name, then role, adding <c>Nth</c> only when it must.
/// Every candidate is checked against the live UI, so the result is what a test would actually find.
/// </summary>
internal static class LocatorGenerator
{
    private static readonly LocatorOptions Quick = new() { Timeout = TimeSpan.FromSeconds(1) };
    private const int MaxNth = 30;

    public static async Task<GeneratedLocator> GenerateAsync(UiNode node, SnapshotScope scope, CancellationToken ct)
    {
        var window = WindowOf(node, scope);
        if (window is null)
            return Fallback(node, scope);

        var windowLocator = await WindowLocatorAsync(window, scope, ct);
        if (window == node) return windowLocator;
        if (!windowLocator.Stable) return Fallback(node, scope);

        GeneratedLocator? withNth = null;
        foreach (var (make, code) in Candidates(node.Element))
        {
            var candidate = make(windowLocator.Locator);
            var count = await candidate.CountAsync(ct);
            if (count == 1)
            {
                if (await SameAsync(candidate, node.Element, ct))
                    return new(candidate, $"{windowLocator.Code}.{code}", Stable: true);
                continue;
            }
            if (count > 1 && withNth is null)
            {
                for (var i = 0; i < Math.Min(count, MaxNth); i++)
                {
                    if (!await SameAsync(candidate.Nth(i), node.Element, ct)) continue;
                    withNth = new(candidate.Nth(i), $"{windowLocator.Code}.{code}.Nth({i})", Stable: true);
                    break;
                }
            }
        }
        return withNth ?? Fallback(node, scope);
    }

    /// <summary>The top-level window that scopes the element: a snapshot root for an app, a child of the desktop root otherwise.</summary>
    private static UiNode? WindowOf(UiNode node, SnapshotScope scope)
    {
        var path = new List<UiNode>();
        for (var n = node; n is not null; n = n.Parent) path.Insert(0, n);
        return scope.IsDesktop ? (path.Count > 1 ? path[1] : null) : path[0];
    }

    private static async Task<GeneratedLocator> WindowLocatorAsync(UiNode window, SnapshotScope scope, CancellationToken ct)
    {
        var e = window.Element;
        var candidates = new List<(Locator Locator, string Code)>();
        if (scope.App is { } app)
        {
            candidates.Add((app.MainWindow, $"{scope.Code}.MainWindow"));
            if (e.AutomationId.Length > 0) candidates.Add((app.Window(automationId: e.AutomationId), $"{scope.Code}.Window(automationId: {Lit(e.AutomationId)})"));
            if (e.Name.Length > 0) candidates.Add((app.Window(e.Name), $"{scope.Code}.Window({Lit(e.Name)})"));
        }
        else
        {
            var desktop = scope.Desktop!;
            if (e.AutomationId.Length > 0) candidates.Add((desktop.GetByAutomationId(e.AutomationId), $"{scope.Code}.GetByAutomationId({Lit(e.AutomationId)})"));
            if (e.Name.Length > 0 && Role(e) is { } role)
                candidates.Add((desktop.GetByRole(role, e.Name), $"{scope.Code}.GetByRole(ControlType.{role}, {Lit(e.Name)})"));
            if (e.Name.Length > 0) candidates.Add((desktop.GetByName(e.Name), $"{scope.Code}.GetByName({Lit(e.Name)})"));
        }
        foreach (var (locator, code) in candidates)
        {
            if (await locator.CountAsync(ct) == 1 && await SameAsync(locator, e, ct))
                return new(locator, code, Stable: true);
        }
        return Fallback(window, scope);
    }

    private static IEnumerable<(Func<Locator, Locator> Make, string Code)> Candidates(ElementInfo e)
    {
        var role = Role(e);
        if (e.AutomationId.Length > 0)
            yield return (l => l.GetByAutomationId(e.AutomationId), $"GetByAutomationId({Lit(e.AutomationId)})");
        if (role is { } r && e.Name.Length > 0)
            yield return (l => l.GetByRole(r, e.Name), $"GetByRole(ControlType.{r}, {Lit(e.Name)})");
        if (e.Name.Length > 0)
            yield return (l => l.GetByName(e.Name), $"GetByName({Lit(e.Name)})");
        if (role is { } r2 && e.Name.Length == 0)
            yield return (l => l.GetByRole(r2), $"GetByRole(ControlType.{r2})");
    }

    private static ControlType? Role(ElementInfo e) =>
        Enum.TryParse<ControlType>(e.ControlType, ignoreCase: true, out var role) ? role : null;

    /// <summary>True if the locator's single match is the snapshot element: same identity and still in the same place.</summary>
    private static async Task<bool> SameAsync(Locator locator, ElementInfo expected, CancellationToken ct)
    {
        try
        {
            var actual = await locator.InfoAsync(Quick, ct);
            return actual.ControlType == expected.ControlType && actual.Name == expected.Name
                && actual.AutomationId == expected.AutomationId && actual.Bounds == expected.Bounds;
        }
        catch (XltlException)
        {
            return false;
        }
    }

    /// <summary>The snapshot's positional locator. It works now, but a test should not rely on it.</summary>
    private static GeneratedLocator Fallback(UiNode node, SnapshotScope scope) =>
        new(node.Locator, node.Locator.ToString(), Stable: false);

    /// <summary>A C# string literal: verbatim when it has backslashes, escaped otherwise.</summary>
    public static string Lit(string s)
    {
        if (s.Contains('\\') && !s.Any(c => c is '\n' or '\r' or '\t' or '\0'))
            return "@\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new System.Text.StringBuilder("\"");
        foreach (var c in s)
        {
            sb.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\0' => "\\0",
                _ when char.IsControl(c) => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }
        return sb.Append('"').ToString();
    }
}
