namespace NotesApp.Tests;

public class NotesTests(NotesFixture fixture) : SandboxTest(fixture)
{
    private const string NotePath = @"C:\Users\WDAGUtilityAccount\AppData\Local\NotesApp\note.txt";

    private async Task<Locator> LaunchAsync()
    {
        var app = await Sandbox.LaunchAsync($@"{NotesFixture.GuestDir}\NotesApp.exe");
        // LaunchAsync returns once the process starts, before its window exists. Give the first window
        // longer than the default action timeout, then every locator below uses the default.
        await Expect(app.MainWindow).ToBeVisibleAsync(new AssertOptions { Timeout = TimeSpan.FromSeconds(30) });
        return app.MainWindow;
    }

    [Fact]
    public async Task Save_is_disabled_until_there_is_text()
    {
        var window = await LaunchAsync();
        var save = window.GetByRole(ControlType.Button, "Save");

        await Expect(save).Not.ToBeEnabledAsync();
        await window.GetByRole(ControlType.Edit, "Note").FillAsync("hello");
        await Expect(save).ToBeEnabledAsync();
    }

    [Fact]
    public async Task Saves_the_note_to_disk()
    {
        var window = await LaunchAsync();

        await window.GetByRole(ControlType.Edit, "Note").FillAsync("hello from xltl");
        await window.GetByAutomationId("SaveButton").ClickAsync();

        await Expect(window.GetByAutomationId("StatusText")).ToHaveTextAsync("Saved");
        Assert.Equal("hello from xltl", await Sandbox.Files.ReadAllTextAsync(NotePath));
    }

    [Fact]
    public async Task Typing_after_a_save_clears_the_status()
    {
        var window = await LaunchAsync();
        var note = window.GetByRole(ControlType.Edit, "Note");
        var status = window.GetByAutomationId("StatusText");

        await note.FillAsync("first");
        await window.GetByAutomationId("SaveButton").ClickAsync();
        await Expect(status).ToHaveTextAsync("Saved");

        // Real keystrokes, like a user.
        await note.PressAsync("End");
        await note.TypeAsync(" and more");
        await Expect(status).Not.ToHaveTextAsync("Saved");
        Assert.Equal("first and more", await note.ValueAsync());
    }

    [Fact]
    public async Task Word_wrap_toggles()
    {
        var window = await LaunchAsync();
        var wrap = window.GetByRole(ControlType.CheckBox, "Word wrap");

        await wrap.CheckAsync();
        await Expect(wrap).ToBeCheckedAsync();
        await wrap.UncheckAsync();
        await Expect(wrap).Not.ToBeCheckedAsync();
    }
}
