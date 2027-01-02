using Xltl;
using Xltl.Xunit;
using Xunit;
using static Xltl.Assertions;

[assembly: AssemblyFixture(typeof(Xltl.E2E.E2EFixture))]

namespace Xltl.E2E;

/// <summary>Set XLTL_AGENT_TRAY=1 to run the suite with the experimental agent tray icon.</summary>
public sealed class E2EFixture : SandboxFixture
{
    public static bool Tray => Environment.GetEnvironmentVariable("XLTL_AGENT_TRAY") == "1";
    public override string? SkipReason => SkipUnlessOptedIn;
    protected override SandboxOptions CreateOptions() => new() { AgentTray = Tray };
}

/// <summary>
/// Needs Windows 11 24H2+ with Windows Sandbox. Opt in with XLTL_E2E=1.
/// The sandbox image has no Notepad or other Store apps, so these drive inbox Win32 tools such as Character Map.
/// </summary>
public class SandboxE2ETests(E2EFixture fixture) : SandboxTest(fixture)
{
    [Fact]
    public async Task Agent_runs_commands_with_output()
    {
        var r = await Sandbox.RunAsync("cmd.exe", "/c echo hello");
        Assert.Equal(0, r.ExitCode);
        Assert.Equal("hello", r.StandardOutput.Trim());
    }

    [Fact]
    public async Task Files_round_trip_through_the_agent()
    {
        const string path = @"C:\Users\WDAGUtilityAccount\xltl.txt";
        await Sandbox.Files.WriteAllTextAsync(path, "hello from xltl");
        var r = await Sandbox.RunAsync("cmd.exe", $"/c type {path}");
        Assert.Equal("hello from xltl", r.StandardOutput.Trim());
        Assert.Equal("hello from xltl", await Sandbox.Files.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Agent_console_is_hidden_only_with_tray()
    {
        // bootstrap.cmd's `start "xltl-agent"` titles the agent's console window (conhost or Windows Terminal); with --tray the agent hides it at startup.
        const string script = """
            Add-Type -Namespace W -Name U -MemberDefinition '
              [DllImport("user32.dll")] public static extern System.IntPtr FindWindow(string c, string t);
              [DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr h);'
            $h = [W.U]::FindWindow([NullString]::Value, 'xltl-agent')
            "found=$($h -ne 0) visible=$([W.U]::IsWindowVisible($h))"
            """;
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        var r = await Sandbox.RunAsync("powershell.exe", $"-NoProfile -EncodedCommand {encoded}");
        Assert.Equal(0, r.ExitCode);
        Assert.Equal($"found=True visible={!E2EFixture.Tray}", r.StandardOutput.Trim());
    }

    [Fact]
    public async Task Character_map_fills_and_types_text()
    {
        var app = await Sandbox.LaunchAsync("charmap.exe");
        var win = app.MainWindow;
        await Expect(win).ToBeVisibleAsync();

        var chars = win.GetByRole(ControlType.Edit, "Characters to copy", exact: false);
        await chars.FillAsync("xltl");      // UIA ValuePattern
        await chars.PressAsync("End");      // real keyboard input on the interactive desktop
        await chars.TypeAsync(" rocks");
        // RichEdit reports its value with a trailing carriage return.
        Assert.Equal("xltl rocks", (await chars.ValueAsync()).TrimEnd());
        await Expect(win.GetByRole(ControlType.Button, "Copy")).ToBeEnabledAsync();
    }

    [Fact]
    public async Task Snapshot_shows_the_tree_with_refs_that_can_be_acted_on()
    {
        var app = await Sandbox.LaunchAsync("charmap.exe");
        var snap = await app.SnapshotAsync();
        var text = snap.ToString();

        Assert.StartsWith("- window \"Character Map\" [ref=e1]", text);
        var chars = snap.Nodes.Single(n => n.Element.ControlType == "Edit" && n.Element.Name.StartsWith("Characters to copy", StringComparison.Ordinal));
        Assert.NotNull(chars.Ref);
        Assert.Same(chars, snap.Find(chars.Ref));
        Assert.Contains($"[ref={chars.Ref}]", text);

        await chars.Locator.FillAsync("snap");
        Assert.Equal("snap", (await chars.Locator.ValueAsync()).TrimEnd());

        var window = await app.MainWindow.SnapshotAsync(new SnapshotOptions { MaxDepth = 1 });
        Assert.All(window.Roots[0].Children, c => Assert.Empty(c.Children));
    }

    [Fact]
    public async Task Real_mouse_click_reaches_the_button_and_shows_in_screenshots()
    {
        var app = await Sandbox.LaunchAsync("charmap.exe");
        var win = app.MainWindow;
        var chars = win.GetByRole(ControlType.Edit, "Characters to copy", exact: false);
        var before = await Sandbox.ScreenshotAsync();
        try
        {
            // Real input only: no UIA Invoke fallback.
            await win.GetByRole(ControlType.Button, "Select").ClickAsync(new ActionOptions { Input = InputMode.Real });
            await Expect(win.GetByRole(ControlType.Button, "Copy")).ToBeEnabledAsync();
            Assert.NotEmpty((await chars.ValueAsync()).TrimEnd());
            Assert.NotEqual(before, await Sandbox.ScreenshotAsync());
        }
        finally
        {
            await File.WriteAllBytesAsync(Path.Combine(Sandbox.ArtifactsDirectory, "real-mouse.png"), await Sandbox.ScreenshotAsync());
        }
    }
}
