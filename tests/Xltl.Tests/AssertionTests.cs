using System.Text.RegularExpressions;
using Xunit;
using static Xltl.Assertions;
using static Xltl.Tests.FakeAgent;

namespace Xltl.Tests;

public class AssertionTests
{
    private static Locator Button(FakeAgent agent) => new App(agent, 42, TimeSpan.FromMilliseconds(400)).MainWindow.GetByName("Status");

    [Fact]
    public async Task ToHaveText_retries_until_match()
    {
        var agent = new FakeAgent().Returns([El("Loading")], [El("Loading")], [El("Done")]);
        await Expect(Button(agent)).ToHaveTextAsync("Done", new AssertOptions { Timeout = TimeSpan.FromSeconds(2) });
    }

    [Fact]
    public async Task ToHaveText_regex()
    {
        var agent = new FakeAgent().Returns([El("Saved a.txt")]);
        await Expect(Button(agent)).ToHaveTextAsync(new Regex("a\\.txt"));
    }

    [Fact]
    public async Task Failure_message_includes_actual()
    {
        var agent = new FakeAgent().Returns([El("Loading")]);
        var ex = await Assert.ThrowsAsync<XltlAssertionException>(() => Expect(Button(agent)).ToHaveTextAsync("Done"));
        Assert.Contains("actual \"Loading\"", ex.Message);
    }

    [Fact]
    public async Task Not_ToBeVisible_passes_when_gone()
    {
        var agent = new FakeAgent().Returns([El()], []);
        await Expect(Button(agent)).Not.ToBeVisibleAsync(new AssertOptions { Timeout = TimeSpan.FromSeconds(1) });
    }

    [Fact]
    public async Task ToHaveCount()
    {
        var agent = new FakeAgent().Returns([El("a"), El("b"), El("c")]);
        await Expect(Button(agent)).ToHaveCountAsync(3);
    }

    [Fact]
    public async Task Not_ToBeVisible_with_multiple_matches_is_a_strict_mode_violation()
    {
        var agent = new FakeAgent().Returns([El("a"), El("b")]);
        await Assert.ThrowsAsync<StrictModeViolationException>(() => Expect(Button(agent)).Not.ToBeVisibleAsync());
    }

    [Fact]
    public async Task ToHaveText_with_multiple_matches_is_a_strict_mode_violation()
    {
        var agent = new FakeAgent().Returns([El("a"), El("b")]);
        await Assert.ThrowsAsync<StrictModeViolationException>(() => Expect(Button(agent)).ToHaveTextAsync("a"));
    }

    [Fact]
    public async Task Hung_agent_call_times_out_instead_of_hanging()
    {
        var agent = new FakeAgent { Hang = true };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<XltlAssertionException>(() => Expect(Button(agent)).ToBeVisibleAsync());
        Assert.Contains("did not respond", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
    }
}
