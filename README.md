# xltl

[![CI](https://github.com/josuave/xltl/actions/workflows/ci.yml/badge.svg)](https://github.com/josuave/xltl/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue)](LICENSE)

Playwright-style UI testing for Windows apps, run inside a disposable **Windows Sandbox**.

Every run starts from a clean Windows image, so tests can install, configure and break things without touching your machine.
Locators auto-wait, assertions retry, and failures leave a screenshot and a step-by-step trace.

```csharp
[assembly: AssemblyFixture(typeof(SandboxFixture))]

public class CharMapTests(SandboxFixture fixture) : SandboxTest(fixture)
{
    [Fact]
    public async Task Types_into_character_map()
    {
        var app = await Sandbox.LaunchAsync("charmap.exe");
        var chars = app.MainWindow.GetByRole(ControlType.Edit, "Characters to copy", exact: false);
        await chars.FillAsync("xltl");
        await chars.PressAsync("End");
        await chars.TypeAsync(" rocks");
        Assert.Equal("xltl rocks", (await chars.ValueAsync()).TrimEnd());
    }
}
```

## Install

| Package | Use it for |
| --- | --- |
| `Xltl.Xunit` | xUnit v3 tests. Start here. |
| `Xltl.Reqnroll` | Gherkin `.feature` files with [Reqnroll](https://reqnroll.net). |
| `Xltl` | The core API on its own, for another test framework. Both packages above include it. |

The packages are on [GitHub Packages](https://github.com/josuave?tab=packages&repo_name=xltl) for now, which needs a GitHub token even for public packages.
[Getting started](docs/getting-started.md) covers the feed, a test project and a first test, and [examples/notes](examples/notes) is a complete small sample.

## How it works

- **Host library (`Xltl`)** starts and stops the sandbox with the `wsb` CLI, maps the agent and an artifacts folder in, and talks to the agent over gRPC.
- **Agent (`Xltl.Agent`)** runs inside the sandbox in the logged-on user's session and does UI Automation with FlaUI (UIA3), process runs with stdout, file I/O and screenshots.
- **Locators** are lazy and auto-wait: before each action the element must be unique, visible, enabled and stable. `Expect(...)` assertions retry until a timeout.
- **`Xltl.Xunit`** shares one sandbox per test assembly and resets it (kills launched processes) after each test, with a screenshot and trace on failure.
- **`Xltl.Reqnroll`** does the same for Gherkin scenarios ([Reqnroll](https://reqnroll.net)), with a trace group per step. See [Getting started](docs/getting-started.md#gherkin-scenarios-reqnroll).

Windows allows one sandbox per machine, so tests on a machine run one after another. Scale out with more runners.

## Tracing

Every action and assertion can be recorded with its timing, locator, result and before/after screenshots
(the target element is outlined on the "before" shot). `SandboxTest` does this automatically per `SandboxOptions.Trace`:

| `Trace` | Writes `artifacts/<sandbox id>/<test>.trace.zip` |
|---|---|
| `RetainOnFailure` (default) | only for failed tests |
| `On` | for every test |
| `Off` | never (no screenshots taken) |

To view one, extract the zip and open `index.html`, or drop the zip onto any copy of that page.
Without the xUnit base class, drive it directly:

```csharp
Sandbox.Tracing.Start("checkout");
using (Sandbox.Tracing.Group("Log in")) { /* actions are nested under this step */ }
await Sandbox.Tracing.StopAsync("checkout.trace.zip");
```

`Tracing.Screenshots = false` keeps timings and results but skips screenshots. `FillAsync`/`TypeAsync` text is stored in the trace, so don't trace secrets you type.

## Requirements

- Windows 11 24H2+ (Pro/Enterprise/Education) with Windows Sandbox enabled and updated from the Store (`wsb` on PATH).
- A test project targeting .NET 10 or later (the packages target `net10.0` and `net11.0`). Building this repo needs the .NET 11 SDK.
- For real input and screenshots: an unlocked session and a visible (not minimized) sandbox window.
- The sandbox image has no Notepad or other Store apps. Install the app under test in `SandboxOptions.Setup` or map it in.

## Layout

| Path | What |
| --- | --- |
| `src/Protocol` | gRPC contract between host and agent (`xltl.proto`, internal) |
| `src/Xltl` | Host API: `WindowsSandbox`, `App`, `Locator`, `Assertions` |
| `src/Xltl.Agent` | In-sandbox agent (self-contained win-x64 exe) |
| `src/Xltl.Xunit` | xUnit v3 fixtures |
| `src/Xltl.Reqnroll` | Reqnroll (Gherkin) hooks |
| `tests/Xltl.Tests` | Unit tests (run anywhere) |
| `tests/Xltl.Reqnroll.Tests` | Reqnroll lifecycle tests over a fake sandbox (run anywhere) |
| `tests/Xltl.E2E` | Sandbox tests (`XLTL_E2E=1`, Windows only) |
| `docs/` | [Getting started](docs/getting-started.md), package README |
| `examples/notes` | The smallest complete sample: a tiny WPF app and its tests. Start here. |
| `examples/cairoshell` | Tests for the [Cairo Desktop](https://github.com/cairoshell/cairoshell) shell: menu bar, taskbar, first run |
| `examples/cairoshell-gherkin` | Some of the same Cairo tests as Gherkin scenarios |

## Build

```
dotnet build xltl.slnx
dotnet test --solution xltl.slnx      # sandbox tests skip
# On a Sandbox-capable machine:
$env:XLTL_E2E=1; dotnet test --project tests/Xltl.E2E
# Package (the Xltl package carries the agent):
dotnet pack src/Xltl -o out
```

No .NET 11 SDK yet? Add `-p:XltlTfm=net10.0` (and drop the `sdk` block from `global.json`).

Releases: push a `vX.Y.Z` tag and the [Packages workflow](.github/workflows/packages.yml) publishes to GitHub Packages.

To make your own suite opt-in the same way, override `SkipReason => SkipUnlessOptedIn` in your `SandboxFixture`. No sandbox boots and every `SandboxTest` skips until `XLTL_E2E=1`.

## Sandbox E2E tests

CI runs only the build and unit tests on GitHub-hosted runners, which can't run Windows Sandbox. Run the sandbox tests on a Sandbox-capable machine before merging changes that affect them:

```
$env:XLTL_E2E=1
dotnet test --project tests/Xltl.E2E
dotnet test --project examples/notes/NotesApp.Tests
./examples/cairoshell/build-cairo.ps1
dotnet test --project examples/cairoshell
dotnet test --project examples/cairoshell-gherkin
```

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md).

## Status

Early preview (0.1 alphas). APIs may change.

## License

[Apache License 2.0](LICENSE), the same license as [Cairo Desktop](https://github.com/cairoshell/cairoshell).
