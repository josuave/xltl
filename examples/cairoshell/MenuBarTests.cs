using System.Globalization;

namespace CairoShell.Tests;

public class MenuBarTests(CairoFixture fixture) : CairoTest(fixture)
{
    [Fact]
    public async Task Menu_bar_is_docked_to_the_top_of_the_screen()
    {
        var cairo = await LaunchCairoAsync();

        var bounds = (await cairo.MenuBar.InfoAsync()).Bounds;
        Assert.Equal(0, bounds.Y);
        Assert.True(bounds.Height is > 0 and < 40, $"Unexpected menu bar height {bounds.Height}.");
        await Expect(cairo.ProgramsMenu).ToHaveTextAsync("Programs");
        await Expect(cairo.PlacesMenu).ToHaveTextAsync("Places");
    }

    [Fact]
    public async Task Places_menu_lists_the_user_folders()
    {
        var cairo = await LaunchCairoAsync();

        await cairo.PlacesMenu.ClickAsync();

        foreach (var place in new[] { "Documents", "Downloads", "Pictures", "This PC", "Recycle Bin" })
            await Expect(cairo.PlacesMenu.GetByRole(ControlType.MenuItem, place)).ToBeVisibleAsync();
    }

    [Fact]
    public async Task About_Cairo_shows_the_version_and_closes_with_OK()
    {
        var cairo = await LaunchCairoAsync();

        await cairo.CairoMenu.ClickAsync();
        await cairo.CairoMenu.GetByRole(ControlType.MenuItem, "About Cairo").ClickAsync();

        var about = cairo.App.Window("Cairo Desktop Environment");
        await Expect(about).ToBeVisibleAsync();
        Assert.StartsWith("Version ", await about.GetByAutomationId("MessageContent").ValueAsync());

        await about.GetByAutomationId("OkButton").ClickAsync();
        await Expect(about).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Programs_menu_opens_with_a_search_box()
    {
        var cairo = await LaunchCairoAsync();

        await cairo.ProgramsMenu.ClickAsync();

        await Expect(cairo.ProgramsMenu.GetByAutomationId("txtProgramsSearch")).ToBeVisibleAsync();
        await Expect(cairo.ProgramsMenu.GetByName("Search programs...")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Clock_opens_a_calendar_on_the_current_month()
    {
        var cairo = await LaunchCairoAsync();

        await cairo.Clock.ClickAsync();

        var calendar = cairo.Clock.GetByAutomationId("monthCalendar");
        await Expect(calendar).ToBeVisibleAsync();
        // The sandbox shares the host's clock and time zone.
        var month = DateTime.Now.ToString("MMMM yyyy", CultureInfo.GetCultureInfo("en-US"));
        await Expect(calendar.GetByAutomationId("PART_HeaderButton")).ToHaveTextAsync(month);
    }
}
