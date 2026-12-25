<div align="center">

<img src="docs/icon.png" alt="xltl" width="128">

# xltl

**Testing in a throwaway Windows Sandbox.**

[![CI](https://github.com/josuave/xltl/actions/workflows/ci.yml/badge.svg)](https://github.com/josuave/xltl/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue)](LICENSE)
![.NET](https://img.shields.io/badge/.NET-10%20%7C%2011-512BD4)
[![NuGet](https://img.shields.io/nuget/vpre/Xltl?label=nuget)](https://www.nuget.org/packages/Xltl)
![Status](https://img.shields.io/badge/status-preview-orange)

[Quick start](#quick-start) •
[Features](#features) •
[Getting started guide](docs/getting-started.md) •
[Examples](#examples) •
[AI agents (MCP)](docs/mcp.md) •
[Contributing](CONTRIBUTING.md)

</div>

xltl drives Windows apps from your .NET tests, inside a fresh [Windows Sandbox](https://learn.microsoft.com/windows/security/application-security/application-isolation/windows-sandbox/) on every run.
Tests can install, configure and break things without touching your machine, and when a test fails you get a screenshot and a step-by-step trace.
If you know [Playwright](https://playwright.dev/dotnet/), you already know the API.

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

## Features

- 🧼 **A clean machine every run.** Each run boots a fresh Windows image and throws it away afterwards. Test installers, shells, settings and anything else that changes the system.
- 🎯 **Playwright-style locators.** `GetByRole`, `GetByName`, `GetByAutomationId`, chained and lazy. Actions wait until the element is unique, visible, enabled and stable.
- 🔁 **Retrying assertions.** `Expect(locator).ToBeVisibleAsync()`, `ToHaveTextAsync(...)` and friends retry until they pass or time out. No `Thread.Sleep`.
- 🎞️ **Traces.** Every action and assertion recorded with timings and before/after screenshots, in a single HTML viewer.
- 🐞 **Debug the app, not just the test.** Debug a test in Visual Studio and breakpoints in the sandboxed app hit too. Attach logic is pluggable for other IDEs.
- 🛠️ **More than UI.** Run processes and read their output (`RunAsync`), read and write guest files (`Sandbox.Files`), map host folders in.
- 🤖 **For AI agents too.** [`xltl-mcp`](docs/mcp.md) is an MCP server: Claude Code, Copilot or Cursor drive your app in the sandbox from UI snapshots, then hand you the session as an xltl test.
- 🧪 **Fits your test stack.** xUnit v3 or TUnit fixtures, Gherkin scenarios with [Reqnroll](https://reqnroll.net), or the core API with any framework.

<p align="center">
  <img src="docs/images/trace-viewer.png" alt="Trace viewer showing a failed test: steps on the left, the before screenshot with the clicked element outlined, and call details" width="800">
  <br>
  <sub>The trace viewer: every step, its screenshots, and the locator that ran.</sub>
</p>

<p align="center">
  <a href="docs/mcp.md"><img src="docs/images/mcp-demo.gif" alt="An AI agent launches a Notes app in Windows Sandbox, writes a note, turns on word wrap, saves it, checks the status, and gets an xUnit test" width="800"></a>
  <br>
  <sub>An AI agent testing the <a href="examples/notes">notes sample</a> through xltl-mcp. Real run, with the waits cut.</sub>
</p>

## Quick start

**1. Machine.** Windows 11 24H2 or later (Pro, Enterprise or Education), with Windows Sandbox turned on:

```powershell
Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM   # then reboot
wsb --version                                                                       # check it's on PATH
```

**2. Package.** Pick one:

| Package | Use it for |
| --- | --- |
| `Xltl.Xunit` | xUnit v3 tests. **Start here.** |
| `Xltl.TUnit` | TUnit tests. |
| `Xltl.Reqnroll` | Gherkin `.feature` files with Reqnroll. |
| `Xltl` | The core API. `SandboxSession` and `SandboxTestScope` give any other test framework the same lifecycle. |
| `Xltl.Mcp` | Not a test package: the [MCP server](docs/mcp.md) for AI agents (`dnx Xltl.Mcp --prerelease`). |

```
dotnet add package Xltl.Xunit --prerelease
```

The [getting started guide](docs/getting-started.md) walks through a test project and your first test.

**3. Run.** `dotnet test`. A sandbox window opens, your tests drive the app, and the sandbox goes away when the run ends.

## How it works

```
 your tests ──► Xltl (host) ──wsb──► Windows Sandbox
                     │                    │
                     └──── gRPC ────► xltl agent ──► UI Automation, processes, files
```

The host library starts the sandbox with the `wsb` CLI and maps in a small agent. The agent runs inside the sandbox in the signed-in user's session, and does UI Automation ([FlaUI](https://github.com/FlaUI/FlaUI), UIA3), process runs, file I/O and screenshots for the host.
Calls are authenticated with a per-sandbox token.

Windows allows one sandbox per machine, so tests on one machine run one after another. To run more at once, use more machines.

## Examples

| Example | What it shows |
| --- | --- |
| [`examples/notes`](examples/notes) | The smallest complete sample: a tiny WPF app and its tests. **Start here.** |
| [`examples/cairoshell`](examples/cairoshell) | Testing a whole desktop shell, [Cairo Desktop](https://github.com/cairoshell/cairoshell): menu bar, taskbar, first run. |
| [`examples/cairoshell-gherkin`](examples/cairoshell-gherkin) | Some of the same Cairo tests as Gherkin scenarios. |

## Requirements

- Windows 11 24H2+ Pro, Enterprise or Education, with Windows Sandbox enabled and updated from the Store.
- A test project targeting .NET 10 or later.
- For real input and screenshots, an unlocked session and a visible (not minimized) sandbox window. That rules out CI runners that run as a service.
- The sandbox image has no Store apps (not even Notepad). Install the app under test in `SandboxOptions.Setup`, or map it in.

## Contributing

Issues and pull requests are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) covers building, the sandbox tests and the repo layout.
For security problems, see [SECURITY.md](SECURITY.md).

## Status

Early preview. The API may change before 1.0.

## License

[Apache License 2.0](LICENSE).
