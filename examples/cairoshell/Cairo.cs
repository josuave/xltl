using System.Reflection;
using Xltl;

namespace CairoShell;

/// <summary>Locators for Cairo's UI. WPF exposes each x:Name as the element's AutomationId.
/// Shared by examples/cairoshell (xUnit) and examples/cairoshell-gherkin (Reqnroll).</summary>
public sealed class Cairo(App app)
{
    /// <summary>Where the Cairo build is mapped (read-only) inside the sandbox.</summary>
    public const string GuestDir = @"C:\Cairo";

    private const string SettingsPath = @"C:\Users\WDAGUtilityAccount\AppData\Local\Cairo Desktop\settings.json";

    public App App => app;

    public Locator MenuBar => app.Window(automationId: "MenuBarWindow");
    public Locator CairoMenu => MenuBar.GetByAutomationId("CairoMenu");
    public Locator ProgramsMenu => MenuBar.GetByAutomationId("ProgramsMenu");
    public Locator PlacesMenu => MenuBar.GetByAutomationId("PlacesMenu");
    public Locator Clock => MenuBar.GetByAutomationId("ClockMenuItem");

    public Locator Taskbar => app.Window(automationId: "TaskbarWindow");
    public Locator TaskList => Taskbar.GetByAutomationId("TasksList");

    /// <summary>The taskbar button for a window, found by its title.</summary>
    public Locator TaskButton(string windowTitle) => TaskList.GetByRole(ControlType.Text, windowTitle);

    /// <summary>Sandbox options for Cairo: the build from <see cref="HostDir"/> mapped at <see cref="GuestDir"/>.</summary>
    public static SandboxOptions CreateOptions()
    {
        var options = new SandboxOptions
        {
            // Cairo takes a few seconds to build its menu bar and taskbar on a cold sandbox.
            DefaultTimeout = TimeSpan.FromSeconds(15),
            LaunchTimeout = TimeSpan.FromSeconds(60),
            // WinSparkle asks about automatic updates on the second launch. Answer it up front.
            Setup = sandbox => sandbox.RunAsync("reg.exe",
                @"add ""HKCU\Software\Cairo Development Team\Cairo Desktop Environment\WinSparkle"" /v CheckForUpdates /t REG_SZ /d 0 /f"),
        };
        options.MappedFolders.Add(new MappedFolder(HostDir(), GuestDir));
        return options;
    }

    /// <summary>Starts Cairo and waits for its menu bar and taskbar.</summary>
    /// <param name="firstRun">Show the Welcome tour, as on a brand new install.</param>
    /// <param name="launch">Launches the exe instead of <c>sandbox.LaunchAsync</c>, e.g. a wrapper that remembers the app.</param>
    public static async Task<Cairo> StartAsync(WindowsSandbox sandbox, bool firstRun = false, Func<string, Task<App>>? launch = null)
    {
        await sandbox.Files.WriteAllTextAsync(SettingsPath, $$"""{ "IsFirstRun": {{(firstRun ? "true" : "false")}} }""");
        var exe = $@"{GuestDir}\CairoDesktop.exe";
        var cairo = new Cairo(launch is not null ? await launch(exe) : await sandbox.LaunchAsync(exe));
        // A cold start takes several seconds, and UI Automation calls can stall while WPF builds its first windows.
        var startup = new AssertOptions { Timeout = TimeSpan.FromSeconds(60) };
        await Assertions.Expect(cairo.MenuBar).ToBeVisibleAsync(startup);
        await Assertions.Expect(cairo.Taskbar).ToBeVisibleAsync(startup);
        return cairo;
    }

    /// <summary>A published Cairo build: CAIRO_DIR, or the output of examples/cairoshell/build-cairo.ps1
    /// (each project compiles this file and sets <c>CairoDefaultDir</c> assembly metadata).</summary>
    private static string HostDir()
    {
        var dir = Environment.GetEnvironmentVariable("CAIRO_DIR")
                  ?? typeof(Cairo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                      .Single(a => a.Key == "CairoDefaultDir").Value!;
        if (!File.Exists(Path.Combine(dir, "CairoDesktop.exe")))
            throw new InvalidOperationException(
                $"No Cairo build at '{dir}'. Run examples/cairoshell/build-cairo.ps1, or set CAIRO_DIR to a folder with CairoDesktop.exe.");
        return dir;
    }
}
