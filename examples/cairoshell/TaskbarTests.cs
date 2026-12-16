namespace CairoShell.Tests;

public class TaskbarTests(CairoFixture fixture) : CairoTest(fixture)
{
    [Fact]
    public async Task Taskbar_is_docked_to_the_bottom_of_the_screen()
    {
        var cairo = await LaunchCairoAsync();

        var screen = (await Sandbox.Desktop.InfoAsync()).Bounds;
        var taskbar = (await cairo.Taskbar.InfoAsync()).Bounds;
        Assert.Equal(screen.Height, taskbar.Y + taskbar.Height);
        await Expect(cairo.Taskbar.GetByAutomationId("btnDesktopOverlay")).ToBeVisibleAsync();
        await Expect(cairo.Taskbar.GetByAutomationId("quickLaunchList")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Running_app_gets_a_taskbar_button_until_it_closes()
    {
        var cairo = await LaunchCairoAsync();

        var charmap = await Sandbox.LaunchAsync("charmap.exe");
        await Expect(cairo.TaskButton("Character Map")).ToBeVisibleAsync();

        await charmap.MainWindow.GetByRole(ControlType.Button, "Close").ClickAsync();
        await Expect(cairo.TaskButton("Character Map")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Taskbar_button_minimizes_and_restores_its_window()
    {
        var cairo = await LaunchCairoAsync();
        var charmap = await Sandbox.LaunchAsync("charmap.exe");
        var button = cairo.TaskButton("Character Map");
        await Expect(charmap.MainWindow).ToBeVisibleAsync();

        await button.ClickAsync();
        await Expect(charmap.MainWindow).Not.ToBeVisibleAsync();

        await button.ClickAsync();
        await Expect(charmap.MainWindow).ToBeVisibleAsync();
    }
}
