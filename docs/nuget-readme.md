# xltl

Playwright-style UI testing for Windows apps, run inside a disposable **Windows Sandbox**.

| Package | What |
| --- | --- |
| `Xltl.Xunit` | xUnit v3 fixtures. Reference this one for plain tests. |
| `Xltl.TUnit` | TUnit fixtures, same shape as `Xltl.Xunit`. |
| `Xltl.Reqnroll` | Reqnroll hooks for Gherkin scenarios (same lifecycle, trace group per step). Reference this one instead for `.feature` files. |
| `Xltl` | Host API (`WindowsSandbox`, `Locator`, `Expect`). Carries the in-sandbox agent and copies it to `bin/.../xltl-agent/` on build. |
| `Xltl.Mcp` | MCP server for AI agents: drive apps in the sandbox from UI snapshots, then generate a test. Run with `dnx Xltl.Mcp --prerelease`. |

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
        await Expect(chars).ToHaveValueAsync("xltl");
    }
}
```

Needs Windows 11 24H2+ with Windows Sandbox (`wsb` on PATH), a `-windows` target framework, an unlocked session and a visible sandbox window.

Getting started: https://github.com/josuave/xltl/blob/main/docs/getting-started.md
