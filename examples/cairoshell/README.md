# CairoShell example

xltl tests for [Cairo Desktop](https://github.com/cairoshell/cairoshell), a WPF desktop shell with a menu bar, taskbar and programs menu.
Each test starts Cairo in a Windows Sandbox, drives it through UI Automation, and the sandbox is thrown away at the end.

```csharp
[Fact]
public async Task Running_app_gets_a_taskbar_button_until_it_closes()
{
    var cairo = await LaunchCairoAsync();

    var charmap = await Sandbox.LaunchAsync("charmap.exe");
    await Expect(cairo.TaskButton("Character Map")).ToBeVisibleAsync();

    await charmap.MainWindow.GetByRole(ControlType.Button, "Close").ClickAsync();
    await Expect(cairo.TaskButton("Character Map")).ToHaveCountAsync(0);
}
```

## Run

Needs the [xltl requirements](../../README.md#requirements) (Windows 11 24H2+ with Windows Sandbox, .NET 11 SDK) and git.

```powershell
./build-cairo.ps1          # clone Cairo into .cairo/ and publish it (or: -Ref v0.4.434)
dotnet test --project CairoShell.Tests.csproj
```

To test a Cairo build you already have, point `CAIRO_DIR` at the folder with `CairoDesktop.exe` instead of running the script.
Failure screenshots land in `bin/Debug/net11.0-windows/artifacts/<sandbox id>/`.

## What's here

| File | What |
| --- | --- |
| `CairoFixture.cs` | Boots one sandbox for the run, maps the Cairo build in at `C:\Cairo`, turns off WinSparkle's update prompt |
| `CairoTest.cs` | Base class with `LaunchCairoAsync()`, and `Cairo`, the locators for the menu bar and taskbar |
| `MenuBarTests.cs` | Menu bar docking, Places, About Cairo, Programs search, clock calendar |
| `TaskbarTests.cs` | Taskbar docking, task buttons appearing and disappearing, minimize and restore |
| `FirstRunTests.cs` | The Welcome tour on a fresh install |

## Notes for Cairo developers

- Locators use AutomationIds. WPF sets an element's AutomationId from its `x:Name`, so `MenuBarWindow`, `PlacesMenu`, `ClockMenuItem` and `TasksList` work today. Renaming one breaks these tests, and setting `AutomationProperties.AutomationId` explicitly would make them sturdier. Elements without an `x:Name`, such as task buttons, are found by role and name.
- Cairo runs next to Explorer here, not as the shell. It still hides Explorer's taskbar and docks its own.
- `LaunchCairoAsync(firstRun: true)` writes `IsFirstRun` to `settings.json` before launch, so one test can see the Welcome tour while the rest skip it.
- Tests run one at a time (`ParallelMode.None`): there is one sandbox and Cairo is single instance.
