namespace CairoShell.Tests;

public class FirstRunTests(CairoFixture fixture) : CairoTest(fixture)
{
    [Fact]
    public async Task First_run_shows_the_welcome_tour()
    {
        var cairo = await LaunchCairoAsync(firstRun: true);

        var welcome = cairo.App.Window("Welcome to Cairo");
        await Expect(welcome).ToBeVisibleAsync();
        await Expect(welcome.GetByRole(ControlType.Button, "Start Tour")).ToBeEnabledAsync();
        await Expect(welcome.GetByAutomationId("cboLangSelect")).ToBeVisibleAsync();
    }
}
