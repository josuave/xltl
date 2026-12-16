using Xltl.Protocol;
using Xunit;
using static Xltl.Tests.FakeAgent;

namespace Xltl.Tests;

public class LocatorTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(400);

    private static App App(FakeAgent agent) => new(agent, 42, Short);

    [Fact]
    public void ToString_describes_the_chain()
    {
        var loc = App(new FakeAgent()).Window("Save as").GetByRole(ControlType.Button, "Save").Nth(1);
        Assert.Equal("App(42).Window(\"Save as\").GetByRole(Button, \"Save\").Nth(1)", loc.ToString());
    }

    [Fact]
    public void Window_can_be_found_by_automation_id()
    {
        var loc = App(new FakeAgent()).Window(automationId: "MenuBarWindow");
        Assert.Equal("App(42).Window(automationId: \"MenuBarWindow\")", loc.ToString());
        var step = Assert.Single(loc.Selector.Steps);
        Assert.Equal((SelectorKind.TopWindow, "MenuBarWindow"), (step.Kind, step.Value));
    }

    [Fact]
    public async Task Click_waits_until_enabled_and_stable()
    {
        var agent = new FakeAgent().Returns([], [El(enabled: false)], [El(x: 5)], [El(x: 10)], [El(x: 10)]);
        await App(agent).MainWindow.GetByName("OK").ClickAsync(new ActionOptions { Timeout = TimeSpan.FromSeconds(2) });

        var act = Assert.Single(agent.Actions);
        Assert.Equal(ActionKind.Click, act.Action);
        Assert.Equal(SelectorKind.Name, act.Selector.Steps[^1].Kind);
        Assert.True(agent.Selectors.Count >= 5);
    }

    [Fact]
    public async Task Click_retries_when_the_element_is_rebuilt_before_the_agent_acts()
    {
        var agent = new FakeAgent { ActDetaches = 2 }.Returns([El()]);
        await App(agent).MainWindow.GetByName("OK").ClickAsync(new ActionOptions { Timeout = TimeSpan.FromSeconds(2) });
        Assert.Equal(3, agent.Actions.Count);
    }

    [Fact]
    public async Task Click_gives_up_on_a_detached_element_at_the_timeout()
    {
        var agent = new FakeAgent { ActDetaches = int.MaxValue }.Returns([El()]);
        // Depending on where the deadline lands, the last attempt fails in the agent or while waiting to resolve.
        await Assert.ThrowsAnyAsync<Exception>(() => App(agent).MainWindow.GetByName("OK").ClickAsync());
        Assert.True(agent.Actions.Count > 1);
    }

    [Fact]
    public async Task Action_on_multiple_matches_is_a_strict_mode_violation()
    {
        var agent = new FakeAgent().Returns([El("A"), El("B")]);
        var ex = await Assert.ThrowsAsync<StrictModeViolationException>(() => App(agent).MainWindow.GetByRole(ControlType.Button).ClickAsync());
        Assert.Contains("name=\"A\"", ex.Message);
        Assert.Empty(agent.Actions);
    }

    [Fact]
    public async Task Timeout_reports_last_reason()
    {
        var agent = new FakeAgent().Returns([El(enabled: false)]);
        var ex = await Assert.ThrowsAsync<XltlTimeoutException>(() => App(agent).MainWindow.GetByName("OK").ClickAsync());
        Assert.Contains("element is disabled", ex.Message);
    }

    [Fact]
    public async Task Force_skips_actionability_checks()
    {
        var agent = new FakeAgent().Returns([El(enabled: false, offscreen: true)]);
        await App(agent).MainWindow.GetByName("OK").ClickAsync(new ActionOptions { Force = true });
        Assert.Single(agent.Actions);
    }

    [Fact]
    public async Task Fill_sends_text()
    {
        var agent = new FakeAgent().Returns([El()]);
        await App(agent).MainWindow.GetByAutomationId("1001").FillAsync("hello");
        Assert.Equal("hello", Assert.Single(agent.Actions).Text);
    }

    [Fact]
    public async Task IsVisible_throws_on_multiple_matches()
    {
        var agent = new FakeAgent().Returns([El("A"), El("B")]);
        await Assert.ThrowsAsync<StrictModeViolationException>(() => App(agent).MainWindow.GetByRole(ControlType.Button).IsVisibleAsync());
    }

    [Fact]
    public async Task Hung_agent_call_times_out_at_the_locator_timeout()
    {
        var agent = new FakeAgent { Hang = true };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<XltlTimeoutException>(() => App(agent).MainWindow.GetByName("OK").ClickAsync());
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        Assert.Empty(agent.Actions);
    }
}
