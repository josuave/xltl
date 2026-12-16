using System.Text.RegularExpressions;

namespace Xltl;

/// <summary>Retrying assertions. <c>using static Xltl.Assertions;</c> then <c>await Expect(locator).ToBeVisibleAsync();</c></summary>
public static class Assertions
{
    /// <summary>Starts a retrying assertion on <paramref name="locator"/>.</summary>
    public static LocatorAssertions Expect(Locator locator) => new(locator, negate: false);
}

/// <summary>
/// Assertions that retry until they hold or the timeout passes (default <see cref="Locator.DefaultTimeout"/>).
/// Each throws <see cref="XltlAssertionException"/> on timeout.
/// </summary>
public sealed class LocatorAssertions
{
    private readonly Locator _locator;
    private readonly bool _negate;

    internal LocatorAssertions(Locator locator, bool negate)
    {
        _locator = locator;
        _negate = negate;
    }

    /// <summary>Negates the next assertion: <c>Expect(x).Not.ToBeVisibleAsync()</c>.</summary>
    public LocatorAssertions Not => new(_locator, !_negate);

    /// <summary>Exactly one element matches and it is on screen.</summary>
    public Task ToBeVisibleAsync(AssertOptions? options = null) =>
        CheckAsync("be visible", async ct =>
        {
            var el = await QueryOne(ct);
            return (el is { IsOffscreen: false }, el is null ? "no element matches" : el.IsOffscreen ? "element is offscreen" : "element is visible");
        }, options);

    /// <summary>Exactly one element matches and it is enabled.</summary>
    public Task ToBeEnabledAsync(AssertOptions? options = null) =>
        CheckAsync("be enabled", async ct =>
        {
            var els = await QueryOne(ct);
            return (els?.IsEnabled == true, els is null ? "no element" : null);
        }, options);

    /// <summary>Exactly one element matches and its toggle state is on.</summary>
    public Task ToBeCheckedAsync(AssertOptions? options = null) =>
        CheckAsync("be checked", async ct => ((await QueryOne(ct))?.ToggleState == (int)ToggleState.On, null), options);

    /// <summary>The element's text (or Name) equals <paramref name="expected"/>.</summary>
    public Task ToHaveTextAsync(string expected, AssertOptions? options = null) =>
        ToHaveTextAsync(new Regex($"^{Regex.Escape(expected)}$"), options, $"have text \"{expected}\"");

    /// <summary>The element's text (or Name) matches <paramref name="expected"/>.</summary>
    public Task ToHaveTextAsync(Regex expected, AssertOptions? options = null) =>
        ToHaveTextAsync(expected, options, $"have text matching /{expected}/");

    private Task ToHaveTextAsync(Regex expected, AssertOptions? options, string what) =>
        CheckAsync(what, async ct =>
        {
            var el = await QueryOne(ct);
            var text = el is null ? null : (el.Text.Length > 0 ? el.Text : el.Name);
            return (text is not null && expected.IsMatch(text), $"actual \"{text}\"");
        }, options);

    /// <summary>The element's Value pattern value equals <paramref name="expected"/>.</summary>
    public Task ToHaveValueAsync(string expected, AssertOptions? options = null) =>
        CheckAsync($"have value \"{expected}\"", async ct =>
        {
            var el = await QueryOne(ct);
            return (el?.Value == expected, $"actual \"{el?.Value}\"");
        }, options);

    /// <summary>Exactly <paramref name="expected"/> elements match.</summary>
    public Task ToHaveCountAsync(int expected, AssertOptions? options = null) =>
        CheckAsync($"have count {expected}", async ct =>
        {
            var n = await _locator.CountAsync(ct);
            return (n == expected, $"actual {n}");
        }, options);

    private Task<Protocol.ElementInfo?> QueryOne(CancellationToken ct) => _locator.QuerySingleAsync(ct);

    private Task CheckAsync(string what, Func<CancellationToken, Task<(bool Ok, string? Detail)>> probe, AssertOptions? o)
    {
        var timeout = o?.Timeout ?? _locator.DefaultTimeout;
        if (_locator.Tracing is { IsRecording: true } tracing)
            return tracing.RecordAsync("expect", $"Expect {(_negate ? "not " : "")}to {what}", _locator, before: false,
                _ => Run(), CancellationToken.None);
        return Run();

        Task Run() => Poll.UntilAsync<bool>(async ct =>
        {
            var (ok, detail) = await probe(ct);
            return (ok != _negate, true, detail);
        }, timeout, detail => new XltlAssertionException(
            $"Expected {_locator} {(_negate ? "not " : "")}to {what} within {timeout.TotalMilliseconds} ms" +
            (detail is null ? "." : $"; {detail}.")));
    }
}

/// <summary>Options for <c>Expect(...)</c> assertions.</summary>
public sealed record AssertOptions
{
    /// <summary>How long to retry. Defaults to <see cref="Locator.DefaultTimeout"/>.</summary>
    public TimeSpan? Timeout { get; init; }
}

