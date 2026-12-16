using System.Runtime.Versioning;
using Reqnroll;
using Xltl.Reqnroll;

[assembly: XltlSandbox(typeof(CairoShell.Gherkin.Tests.CairoSandboxFactory))]
// One sandbox and one Cairo at a time: scenarios must not run in parallel.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace CairoShell.Gherkin.Tests;

/// <summary>
/// The Gherkin counterpart of <c>CairoFixture</c> in examples/cairoshell: same options
/// (shared <see cref="Cairo.CreateOptions"/>), supplied through <see cref="IXltlSandboxFactory"/>
/// instead of an assembly fixture.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CairoSandboxFactory : IXltlSandboxFactory
{
    public Task<WindowsSandbox> StartAsync(CancellationToken cancellationToken = default) =>
        WindowsSandbox.StartAsync(Cairo.CreateOptions(), cancellationToken);

    /// <summary>Opt in with XLTL_E2E=1, like the other sandbox tests.</summary>
    public string? SkipReason => SandboxOptIn.SkipReason;
}

[Binding]
public sealed class CairoSteps(XltlContext context)
{
    private Cairo _cairo = null!;
    private Locator _about = null!;

    [Given("Cairo is running")]
    public async Task GivenCairoIsRunning() =>
        _cairo = await Cairo.StartAsync(context.Sandbox, launch: exe => context.LaunchAsync(exe));

    [When("I open the Places menu")]
    public Task WhenIOpenThePlacesMenu() => _cairo.PlacesMenu.ClickAsync();

    [Then("I should see {string}")]
    public Task ThenIShouldSee(string name) =>
        Expect(_cairo.PlacesMenu.GetByRole(ControlType.MenuItem, name)).ToBeVisibleAsync();

    [When("I open About Cairo")]
    public async Task WhenIOpenAboutCairo()
    {
        await _cairo.CairoMenu.ClickAsync();
        await _cairo.CairoMenu.GetByRole(ControlType.MenuItem, "About Cairo").ClickAsync();
        _about = _cairo.App.Window("Cairo Desktop Environment");
        await Expect(_about).ToBeVisibleAsync();
    }

    [Then("the About dialog shows a version")]
    public async Task ThenTheAboutDialogShowsAVersion() =>
        Assert.StartsWith("Version ", await _about.GetByAutomationId("MessageContent").ValueAsync());

    [When("I close the About dialog")]
    public Task WhenICloseTheAboutDialog() => _about.GetByAutomationId("OkButton").ClickAsync();

    [Then("the About dialog is gone")]
    public Task ThenTheAboutDialogIsGone() => Expect(_about).ToHaveCountAsync(0);
}
