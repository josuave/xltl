using System.Text.RegularExpressions;
using Xunit;

namespace Xltl.Mcp.Tests;

public partial class ToolTests : IAsyncLifetime
{
    private Harness _h = null!;

    public async ValueTask InitializeAsync()
    {
        _h = await Harness.StartAsync();
        _h.Ui.Apps["notepad.exe"] = Notepad;
    }

    public async ValueTask DisposeAsync() => await _h.DisposeAsync();

    private static FakeElement Notepad() =>
        new FakeElement("Window", "Untitled - Notepad", "NotepadWindow").Add(
            new FakeElement("MenuBar", "Application").Add(new FakeElement("MenuItem", "File"), new FakeElement("MenuItem", "Edit")),
            new FakeElement("Pane").Add(new FakeElement("Edit", "Text editor", "Editor")),
            new FakeElement("Button", "Save"),
            new FakeElement("Group", "Left").Add(new FakeElement("Button", "OK")),
            new FakeElement("Group", "Right").Add(new FakeElement("Button", "OK")),
            new FakeElement("Thumbnail"),
            new FakeElement("Thumbnail"),
            new FakeElement("CheckBox", "Word wrap"),
            new FakeElement("Text", "Ready", "Status"));

    /// <summary>The ref on the first snapshot line that contains <paramref name="text"/>.</summary>
    private static string RefOf(string output, string text, int skip = 0)
    {
        var line = output.Split('\n').Where(l => l.Contains(text, StringComparison.Ordinal)).Skip(skip).First();
        return RefRegex().Match(line).Groups[1].Value;
    }

    [GeneratedRegex(@"\[ref=(e\d+)\]")]
    private static partial Regex RefRegex();

    private Task<string> LaunchAsync() => _h.CallAsync("app_launch", new { path = "notepad.exe" });

    [Fact]
    public async Task Lists_every_tool_with_a_description()
    {
        var tools = await _h.Client.ListToolsAsync();
        Assert.Equal(
            ["app_launch", "sandbox_file_read", "sandbox_file_write", "sandbox_reset", "sandbox_run", "sandbox_start", "sandbox_stop",
             "test_clear", "test_generate", "trace_start", "trace_stop", "ui_check", "ui_click", "ui_expand", "ui_fill",
             "ui_generate_locator", "ui_press", "ui_screenshot", "ui_select", "ui_snapshot", "ui_type", "ui_verify", "ui_wait_for"],
            tools.Select(t => t.Name).Order());
        Assert.All(tools, t => Assert.False(string.IsNullOrWhiteSpace(t.Description)));
    }

    [Fact]
    public async Task Launch_boots_the_sandbox_and_returns_code_and_a_snapshot()
    {
        var text = await LaunchAsync();

        Assert.Equal(["start", "connect"], _h.Backend.Calls);
        Assert.Contains("var app = await Sandbox.LaunchAsync(\"notepad.exe\");", text);
        Assert.Contains("### Snapshot of notepad.exe (process 1000)", text);
        Assert.Contains("- window \"Untitled - Notepad\" [ref=e1] [id=\"NotepadWindow\"]:", text);
        Assert.Contains("  - edit \"Text editor\" [ref=", text);
    }

    [Fact]
    public async Task Fill_acts_by_automation_id_and_returns_the_new_state()
    {
        var snap = await LaunchAsync();

        var text = await _h.CallAsync("ui_fill", new { @ref = RefOf(snap, "Text editor"), value = "hello \"world\"" });

        Assert.Contains("await app.MainWindow.GetByAutomationId(\"Editor\").FillAsync(\"hello \\\"world\\\"\");", text);
        Assert.Contains("[value=\"hello \\\"world\\\"\"]", text);
        Assert.Equal(Protocol.ActionKind.Fill, Assert.Single(_h.Ui.Actions).Action);
    }

    [Fact]
    public async Task Click_uses_role_and_name_and_nth_only_when_needed()
    {
        var snap = await LaunchAsync();

        var save = await _h.CallAsync("ui_click", new { @ref = RefOf(snap, "button \"Save\"") });
        Assert.Contains("await app.MainWindow.GetByRole(ControlType.Button, \"Save\").ClickAsync();", save);

        var ok = await _h.CallAsync("ui_click", new { @ref = RefOf(save, "button \"OK\"", skip: 1), button = "right" });
        Assert.Contains("await app.MainWindow.GetByRole(ControlType.Button, \"OK\").Nth(1).RightClickAsync();", ok);
        Assert.Equal(Protocol.ActionKind.RightClick, _h.Ui.Actions[^1].Action);
    }

    [Fact]
    public async Task An_element_without_a_unique_locator_is_acted_on_by_position_with_a_todo()
    {
        var snap = await LaunchAsync();
        var thumb = RefOf(snap, "thumbnail", skip: 1);

        var text = await _h.CallAsync("ui_click", new { @ref = thumb });
        Assert.Contains("// TODO: Thumbnail \"\"", text);
        Assert.Contains("App(1000).MainWindow.Nth(0).Child(6)", text);
        Assert.Contains("// await <locator>.ClickAsync();", text);

        var locator = await _h.CallAsync("ui_generate_locator", new { @ref = RefOf(text, "thumbnail", skip: 1) });
        Assert.Contains("Give the element an AutomationId", locator);
    }

    [Fact]
    public async Task Unknown_and_stale_refs_are_reported()
    {
        var snap = await LaunchAsync();

        var unknown = await _h.CallAsync("ui_click", new { @ref = "e999" }, expectError: true);
        Assert.Contains("not in the latest snapshot", unknown);

        // The first thumbnail goes away: its positional address now points at the second one, which must not be clicked.
        var thumb = RefOf(snap, "thumbnail");
        var window = _h.Ui.Desktop.Children[0];
        window.Children.Remove(window.Children.First(c => c.Info.ControlType == "Thumbnail"));
        window.Children.Insert(5, new FakeElement("Separator"));
        var stale = await _h.CallAsync("ui_click", new { @ref = thumb }, expectError: true);
        Assert.Contains("The UI changed since the snapshot", stale);
        Assert.Empty(_h.Ui.Actions);
    }

    [Fact]
    public async Task Verify_records_expectations_and_reports_failures()
    {
        var snap = await LaunchAsync();
        var status = RefOf(snap, "Ready");

        var pass = await _h.CallAsync("ui_verify", new { @ref = status, check = "text", expected = "Ready" });
        Assert.Contains("await Expect(app.MainWindow.GetByAutomationId(\"Status\")).ToHaveTextAsync(\"Ready\");", pass);

        var fail = await _h.CallAsync("ui_verify", new { @ref = status, check = "text", expected = "Saved" }, expectError: true);
        Assert.StartsWith("Check failed: Expected App(1000).MainWindow.GetByAutomationId(\"Status\") to have text \"Saved\"", fail);

        await _h.CallAsync("ui_verify", new { @ref = status, check = "colour" }, expectError: true);
        Assert.DoesNotContain(_h.Session.Recorder.Lines, l => l.Contains("Saved"));
    }

    [Fact]
    public async Task Check_and_wait_for_text()
    {
        var snap = await LaunchAsync();
        _h.Ui.OnAct = (_, _) => _h.Ui.Desktop.Children[0].Add(new FakeElement("Text", "Wrapping on"));

        var check = await _h.CallAsync("ui_check", new { @ref = RefOf(snap, "Word wrap") });
        Assert.Contains("GetByRole(ControlType.CheckBox, \"Word wrap\").CheckAsync();", check);
        Assert.Contains("[checked]", check);

        var wait = await _h.CallAsync("ui_wait_for", new { text = "wrapping" });
        Assert.Contains("await Expect(app.Window().GetByName(\"wrapping\", exact: false).First).ToBeVisibleAsync();", wait);

        var gone = await _h.CallAsync("ui_wait_for", new { textGone = "Loading", seconds = 2 });
        Assert.Contains("ToHaveCountAsync(0, new AssertOptions { Timeout = TimeSpan.FromSeconds(2) });", gone);

        await _h.CallAsync("ui_wait_for", new { text = "never shows", seconds = 0.2 }, expectError: true);
    }

    [Fact]
    public async Task Generates_an_xunit_test_from_the_session()
    {
        var snap = await LaunchAsync();
        await _h.CallAsync("ui_fill", new { @ref = RefOf(snap, "Text editor"), value = "hi" });
        await _h.CallAsync("ui_press", new { @ref = RefOf(snap, "Text editor"), keys = "Control+S" });
        await _h.CallAsync("ui_verify", new { @ref = RefOf(snap, "Ready"), check = "visible" });

        var test = await _h.CallAsync("test_generate", new { className = "notepad tests", testName = "saves a note" });

        Assert.Contains("\n[assembly: AssemblyFixture(typeof(SandboxFixture))]", test.ReplaceLineEndings("\n"));
        Assert.Contains("public class Notepad_tests(SandboxFixture fixture) : SandboxTest(fixture)", test);
        Assert.Contains("public async Task Saves_a_note()", test);
        var body = test[test.IndexOf("var app", StringComparison.Ordinal)..];
        Assert.Matches(new Regex(
            @"var app = await Sandbox\.LaunchAsync\(""notepad\.exe""\);\s+" +
            @"await app\.MainWindow\.GetByAutomationId\(""Editor""\)\.FillAsync\(""hi""\);\s+" +
            @"await app\.MainWindow\.GetByAutomationId\(""Editor""\)\.PressAsync\(""Control\+S""\);\s+" +
            @"await Expect\(app\.MainWindow\.GetByAutomationId\(""Status""\)\)\.ToBeVisibleAsync\(\);"), body);

        await _h.CallAsync("test_clear");
        Assert.Contains("Nothing recorded yet", await _h.CallAsync("test_generate"));
    }

    [Fact]
    public async Task Generated_test_brings_a_fixture_for_the_mapped_folders()
    {
        var host = Directory.CreateTempSubdirectory("xltl-map-").FullName;
        await _h.CallAsync("sandbox_start", new { memoryMb = 4096, mappedFolders = new[] { new { hostPath = host, sandboxPath = @"C:\MyApp", writable = true } } });
        await LaunchAsync();
        await _h.CallAsync("sandbox_stop");

        var test = await _h.CallAsync("test_generate");

        Assert.Contains("[assembly: AssemblyFixture(typeof(RecordedFixture))]", test);
        Assert.Contains("public sealed class RecordedFixture : SandboxFixture", test);
        Assert.Contains("options.MemoryMb = 4096;", test);
        Assert.Contains($"options.MappedFolders.Add(new MappedFolder({LocatorGenerator.Lit(host)}, @\"C:\\MyApp\", ReadOnly: false));", test);
        Assert.Contains("public class RecordedTests(RecordedFixture fixture) : SandboxTest(fixture)", test);
    }

    [Fact]
    public async Task Generated_test_uses_the_projects_own_fixture()
    {
        await LaunchAsync();

        var test = await _h.CallAsync("test_generate", new { fixtureName = "MyAppFixture" });

        Assert.Contains("public class RecordedTests(MyAppFixture fixture) : SandboxTest(fixture)", test);
        Assert.DoesNotContain("AssemblyFixture", test);
    }

    [Fact]
    public async Task Run_and_files()
    {
        var run = await _h.CallAsync("sandbox_run", new { command = "cmd.exe", arguments = "/c echo hi", timeoutSeconds = 5 });
        Assert.Contains("await Sandbox.RunAsync(\"cmd.exe\", \"/c echo hi\");", run);
        Assert.Contains("Exit code: 3", run);
        Assert.Contains("out", run);
        Assert.Equal(5000, Assert.Single(_h.Ui.Runs).TimeoutMs);

        var write = await _h.CallAsync("sandbox_file_write", new { path = @"C:\data\a.txt", content = "abc" });
        Assert.Contains("await Sandbox.Files.WriteAllTextAsync(@\"C:\\data\\a.txt\", \"abc\");", write);
        Assert.Contains("abc", await _h.CallAsync("sandbox_file_read", new { path = @"C:\data\a.txt" }));
        Assert.Contains("NotFound", await _h.CallAsync("sandbox_file_read", new { path = @"C:\nope.txt" }, expectError: true));
    }

    [Fact]
    public async Task Reset_forgets_apps_and_refs_and_stop_shuts_the_sandbox_down()
    {
        var snap = await LaunchAsync();
        Assert.Contains("closed every launched app", (await _h.CallAsync("sandbox_reset")).ToLowerInvariant());
        Assert.Equal(1, _h.Ui.Resets);
        Assert.Contains("no snapshot yet", await _h.CallAsync("ui_click", new { @ref = RefOf(snap, "Save") }, expectError: true));

        Assert.Contains("Sandbox stopped.", await _h.CallAsync("sandbox_stop"));
        Assert.Contains("stop", _h.Backend.Calls);
        Assert.Contains("No sandbox is running", await _h.CallAsync("ui_snapshot", expectError: true));
    }

    [Fact]
    public async Task Start_takes_options_and_refuses_a_second_sandbox()
    {
        var host = Directory.CreateTempSubdirectory("xltl-map-").FullName;
        var text = await _h.CallAsync("sandbox_start", new
        {
            memoryMb = 6144,
            mappedFolders = new[] { new { hostPath = host, writable = true } },
        });
        Assert.Contains("Memory: 6144 MB", text);
        Assert.Contains($@"-> C:\Users\WDAGUtilityAccount\Desktop\{Path.GetFileName(host)} (writable)", text);
        Assert.Contains("already running", await _h.CallAsync("sandbox_start", expectError: true));
    }

    [Fact]
    public async Task Desktop_snapshot_scopes_locators_to_top_level_windows()
    {
        _h.Ui.Desktop.Add(new FakeElement("Window", "Taskbar", "TaskbarWindow").Add(new FakeElement("Button", "Start")));
        await _h.CallAsync("sandbox_start");

        var snap = await _h.CallAsync("ui_snapshot", new { desktop = true });
        Assert.Contains("### Snapshot of the sandbox desktop", snap);

        var click = await _h.CallAsync("ui_click", new { @ref = RefOf(snap, "Start") });
        Assert.Contains("await Sandbox.Desktop.GetByAutomationId(\"TaskbarWindow\").GetByRole(ControlType.Button, \"Start\").ClickAsync();", click);
    }

    [Fact]
    public async Task Screenshots_are_returned_and_saved()
    {
        await LaunchAsync();
        var result = await _h.Client.CallToolAsync("ui_screenshot", new Dictionary<string, object?>());
        Assert.NotEqual(true, result.IsError);
        Assert.Single(result.Content.OfType<ModelContextProtocol.Protocol.ImageContentBlock>());
        Assert.Single(Directory.GetFiles(_h.Output, "screenshot-*.png", SearchOption.AllDirectories));
    }
}
