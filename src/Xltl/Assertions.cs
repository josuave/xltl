using System.Text.RegularExpressions;

namespace Xltl;

/// <summary>Retrying assertions. <c>using static Xltl.Assertions;</c> then <c>await Expect(locator).ToBeVisibleAsync();</c></summary>
public static class Assertions
{
    public static LocatorAssertions Expect(Locator locator) => new(locator, negate: false);
}

public sealed class LocatorAssertions
{
    private readonly Locator _locator;
    private readonly bool _negate;

    internal LocatorAssertions(Locator locator, bool negate)
    {
        _locator = locator;
        _negate = negate;
    }

    public LocatorAssertions Not => new(_locator, !_negate);

    public Task ToBeVisibleAsync(AssertOptions? o = null) =>
        CheckAsync("be visible", async ct =>
        {
            var el = await QueryOne(ct);
            return (el is { IsOffscreen: false }, el is null ? "no element matches" : el.IsOffscreen ? "element is offscreen" : "element is visible");
        }, o);

    public Task ToBeEnabledAsync(AssertOptions? o = null) =>
        CheckAsync("be enabled", async ct =>
        {
            var els = await QueryOne(ct);
            return (els?.IsEnabled == true, els is null ? "no element" : null);
        }, o);

    public Task ToBeCheckedAsync(AssertOptions? o = null) =>
        CheckAsync("be checked", async ct => ((await QueryOne(ct))?.ToggleState == 1, null), o);

    public Task ToHaveTextAsync(string expected, AssertOptions? o = null) =>
        ToHaveTextAsync(new Regex($"^{Regex.Escape(expected)}$"), o, $"have text \"{expected}\"");

    public Task ToHaveTextAsync(Regex expected, AssertOptions? o = null) =>
        ToHaveTextAsync(expected, o, $"have text matching /{expected}/");

    private Task ToHaveTextAsync(Regex expected, AssertOptions? o, string what) =>
        CheckAsync(what, async ct =>
        {
            var el = await QueryOne(ct);
            var text = el is null ? null : (el.Text.Length > 0 ? el.Text : el.Name);
            return (text is not null && expected.IsMatch(text), $"actual \"{text}\"");
        }, o);

    public Task ToHaveValueAsync(string expected, AssertOptions? o = null) =>
        CheckAsync($"have value \"{expected}\"", async ct =>
        {
            var el = await QueryOne(ct);
            return (el?.Value == expected, $"actual \"{el?.Value}\"");
        }, o);

    public Task ToHaveCountAsync(int expected, AssertOptions? o = null) =>
        CheckAsync($"have count {expected}", async ct =>
        {
            var n = await _locator.CountAsync(ct);
            return (n == expected, $"actual {n}");
        }, o);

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

public sealed record AssertOptions
{
    public TimeSpan? Timeout { get; init; }
}

public sealed class XltlAssertionException(string message) : Exception(message);
