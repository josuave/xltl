# Xltl.Mcp

An [MCP](https://modelcontextprotocol.io/) server that lets AI agents (Claude Code, GitHub Copilot, Cursor and others) drive Windows desktop apps inside a throwaway **Windows Sandbox**, the way Playwright MCP drives a browser. Then it turns what the agent did into an [xltl](https://www.nuget.org/packages/Xltl.Xunit) UI test.

- The agent reads the app as a UI Automation snapshot with refs (`- button "Save" [ref=e6]`) and acts on refs: click, fill, type, press, check, expand, select.
- Every action reports the C# it ran, with a locator checked to match only that element: `await app.MainWindow.GetByAutomationId("Editor").FillAsync("hi");`
- `test_generate` returns the whole session as an xUnit test.
- Everything runs in the sandbox: installers, scripts and crashes never touch your machine.

## Use it

Needs Windows 11 24H2+ with Windows Sandbox enabled, and the .NET 10 SDK or later.

```json
{
  "servers": {
    "xltl": { "type": "stdio", "command": "dnx", "args": ["Xltl.Mcp", "--prerelease", "--yes"] }
  }
}
```

Or install it once with `dotnet tool install -g Xltl.Mcp --prerelease` and run `xltl-mcp`. Claude Code: `claude mcp add xltl -- dnx Xltl.Mcp --prerelease --yes`.

Options, tools and examples: https://github.com/josuave/xltl/blob/main/docs/mcp.md

<!-- mcp-name: io.github.josuave/xltl -->
