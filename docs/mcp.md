# xltl for AI agents (MCP)

`xltl-mcp` is an [MCP](https://modelcontextprotocol.io/) server. It lets an AI agent such as Claude Code, GitHub Copilot or Cursor drive Windows desktop apps inside a throwaway Windows Sandbox, the way [Playwright MCP](https://playwright.dev/mcp/introduction) drives a browser. When the agent is done, the server turns what it did into an xltl test.

- **Snapshots, not pixels.** The agent reads each app as a UI Automation tree in which every element has a ref, and acts by ref. It doesn't need screenshots or screen coordinates.
- **Real test code.** Every action reports the C# it ran, using a locator that was checked to match only that element. `test_generate` returns the whole session as an xUnit test.
- **Nothing touches your machine.** Installers, scripts, settings changes and crashes all stay in the sandbox, and stopping it throws everything away.

![An AI agent launches a Notes app in Windows Sandbox, writes a note, turns on word wrap, saves it, checks the status, and gets an xUnit test](images/mcp-demo.gif)

## Requirements

- Windows 11 24H2 or later with Windows Sandbox enabled (`wsb` on PATH). Only one sandbox can run on a machine at a time.
- The .NET 10 SDK or later.
- Clicks, typing and screenshots that use real input need the sandbox window open on the host and the host session unlocked. Actions that go through UI Automation patterns, such as fill, check and select, work without that.

## Set up your agent

The package is on nuget.org as `Xltl.Mcp`. `dnx` (included with .NET 10) downloads and runs it, so you don't install anything first. While xltl is in preview, `dnx` needs `--prerelease`, or a pinned version such as `Xltl.Mcp@0.1.0-alpha.5`.

**Claude Code**

```
claude mcp add xltl -- dnx Xltl.Mcp --prerelease --yes
```

**VS Code / GitHub Copilot** (`.vscode/mcp.json`)

```json
{
  "servers": {
    "xltl": { "type": "stdio", "command": "dnx", "args": ["Xltl.Mcp", "--prerelease", "--yes"] }
  }
}
```

**Cursor, Claude Desktop and others** (`mcpServers` in their config file)

```json
{
  "mcpServers": {
    "xltl": { "command": "dnx", "args": ["Xltl.Mcp", "--prerelease", "--yes"] }
  }
}
```

To install the tool once instead: `dotnet tool install -g Xltl.Mcp --prerelease`, then use `xltl-mcp` as the command. To run it from a clone of this repository: `dotnet run --project src/Xltl.Mcp --`.

Put server options after the package name, for example `["Xltl.Mcp", "--prerelease", "--yes", "--", "--map", "C:\\src\\MyApp\\bin\\Debug"]`.

## How an agent uses it

> Open Character Map, put "xltl" in the copy box, and write me a test for it.

1. `app_launch` with `charmap.exe`. The first call boots the sandbox, which takes about 30 seconds. The result has the code that ran and a snapshot (shortened here):

   ````
   ### Ran
   ```csharp
   var app = await Sandbox.LaunchAsync("charmap.exe");
   ```

   ### Snapshot of charmap.exe (process 6516)
   ```yaml
   - window "Character Map" [ref=e1] [focused]:
     - pane "Character Grid" [ref=e2] [id="108"]
     - text "Characters to copy :" [ref=e3] [id="107"]
     - edit "Characters to copy :" [ref=e4] [id="104"]
     - button "Select" [ref=e5] [id="103"]
     - button "Copy" [ref=e6] [id="102"] [disabled]
     - checkbox "Advanced view" [ref=e7] [id="119"]
     - combobox "Font :" [ref=e11] [id="105"] [value="Arial"] [focused]:
       - button "Open" [ref=e12] [id="DropDown"]
   ```
   ````

2. `ui_fill` with ref `e4` and value `xltl` takes about 1.5 seconds. The result has the code and a fresh snapshot, in which the edit box now shows `[value="xltl\r"] [text="xltl"]` (rich edit boxes add a line break to their value):

   ```csharp
   await app.MainWindow.GetByAutomationId("104").FillAsync("xltl");
   ```

3. `ui_verify` with ref `e4`, check `text` and expected `xltl` records `await Expect(app.MainWindow.GetByAutomationId("104")).ToHaveTextAsync("xltl");`.

4. `test_generate` with test name `fills character map` returns a file you can paste into a test project. This is the test class in it:

   ```csharp
   public class RecordedTests(SandboxFixture fixture) : SandboxTest(fixture)
   {
       [Fact]
       public async Task Fills_character_map()
       {
           var app = await Sandbox.LaunchAsync("charmap.exe");
           await app.MainWindow.GetByAutomationId("104").FillAsync("xltl");
           await Expect(app.MainWindow.GetByAutomationId("104")).ToHaveTextAsync("xltl");
       }
   }
   ```

## Snapshots

A snapshot lists an app's top-level windows, or the whole desktop with `ui_snapshot desktop=true`, one element per line:

```yaml
- window "Untitled - Notepad" [ref=e1] [id="NotepadWindow"]:
  - edit "Text editor" [ref=e5] [id="Editor"] [value="hello"] [focused]
  - button "Save" [ref=e6] [disabled]
  - checkbox "Word wrap" [ref=e7] [checked]
  - list "Files" [ref=e8]:
    - ...
```

- The line starts with the control type and the element's name. Then come the ref, the AutomationId (`id`), the value or text, and states such as `checked`, `mixed`, `disabled`, `focused` and `offscreen`.
- Unnamed layout panes and groups are left out, and their children move up a level. A text label that only repeats its parent's name, like the label inside a WPF button, is left out too.
- Offscreen elements are left out. `- ...` marks children that weren't walked because of the depth or size limit. `--max-nodes` raises the limit.
- Refs only last until the next snapshot. Every action returns a new snapshot.

The same snapshots are in the library for your own tests: `await app.SnapshotAsync()` or `await locator.SnapshotAsync()` returns a `UiSnapshot`. Print it, or look up a node with `Find("e5")` and act on its `Locator`.

## Generated locators

To act on a ref, the server looks for the most readable locator that matches only that element, checking each candidate against the live UI:

1. `GetByAutomationId("…")`
2. `GetByRole(ControlType.X, "name")`
3. `GetByName("name")`
4. `GetByRole(ControlType.X)` for unnamed elements
5. The first of these with `.Nth(i)`, if none matches just one element

Locators are scoped to the element's window: `app.MainWindow`, `app.Window("Save As")` or `app.Window(automationId: "…")`, or `Sandbox.Desktop.GetBy…` for desktop snapshots. If nothing works, the server still acts on the element by its position in the tree, and records the step as a commented-out `TODO` so the test points at the element that needs an AutomationId.

## Tools

| Tool | What it does |
| --- | --- |
| `app_launch` | Start an app (booting the sandbox first if needed), wait for its window, and return a snapshot. |
| `ui_snapshot` | Snapshot the current app, an app by process id, or the whole desktop. |
| `ui_click` | Click by ref: left (default), right or double. |
| `ui_fill` | Replace the text of an edit or combo box. |
| `ui_type` | Type text key by key with the real keyboard. |
| `ui_press` | Press a key or chord: `Enter`, `Control+S`, `Alt+F4`. |
| `ui_check` | Check or uncheck a check box, toggle or radio button. |
| `ui_expand` | Expand or collapse a tree item, combo box or menu. |
| `ui_select` | Select a list item, tab or tree item. |
| `ui_wait_for` | Wait for text to appear or disappear, or wait a few seconds. |
| `ui_verify` | Assert visible, hidden, enabled, disabled, checked, unchecked, text or value, and record it as `Expect(...)`. |
| `ui_screenshot` | PNG of the screen or of one element, also saved to the output folder. |
| `ui_generate_locator` | The C# locator for a ref. |
| `test_generate` | The session as an xUnit test, with a fixture that starts the same sandbox. Pass `fixtureName` to use the one your test project already has. |
| `test_clear` | Forget the recorded steps, to start a new test. |
| `sandbox_start` | Boot a sandbox with the memory or mapped folders of your choice. Other tools boot one on demand. |
| `sandbox_run` | Run a command and return its exit code and output. Good for installers and scripts. |
| `sandbox_file_read`, `sandbox_file_write` | Read or write a text file inside the sandbox. |
| `sandbox_reset` | Close every launched app and keep the sandbox. |
| `sandbox_stop` | Shut the sandbox down. |
| `trace_start`, `trace_stop` | Record an [xltl trace](getting-started.md) of the following steps, with screenshots. |

## Options

| Option | Meaning |
| --- | --- |
| `--map <host>[=<guest>][:rw]` | Map a host folder into the sandbox, read-only unless `:rw`. It goes to the sandbox desktop under its own name unless you give a guest path. Repeatable. |
| `--memory <MB>` | Sandbox memory. |
| `--vgpu` | Turn on the virtual GPU. |
| `--output <dir>` | Folder for screenshots, traces and sandbox logs. Default `./.xltl-mcp`. |
| `--timeout <seconds>` | Default wait for actions and checks. Default 5. |
| `--start-timeout <seconds>` | How long a sandbox can take to boot. Default 180. |
| `--max-nodes <n>` | Most elements in one snapshot. Default 1500. |
| `--agent <dir>` | Folder with `Xltl.Agent.exe`. Default: next to the server. |
| `--agent-tray` | Show the agent's tray icon in the sandbox. |

To test your own build, map its output folder and launch it from there:

```
xltl-mcp --map C:\src\MyApp\bin\Debug\net10.0-windows
```

Then `app_launch` with `C:\Users\WDAGUtilityAccount\Desktop\net10.0-windows\MyApp.exe`.

## Good to know

- The server starts a sandbox only when a tool needs one, and stops it when the client disconnects.
- The first call that boots the sandbox takes 30 to 60 seconds. The server sends progress updates meanwhile, but if your client still times out, raise its tool timeout (Claude Code: `MCP_TOOL_TIMEOUT=120000`).
- Windows allows one sandbox per machine. If another one is running, for example from a test run, `app_launch` fails with a message that says so. The server never stops a sandbox it didn't start.
- The sandbox image has no Store apps, so Notepad and Calculator aren't there. Inbox Win32 tools like `charmap.exe`, `regedit.exe` and `cmd.exe` are.
- `sandbox_run` and `sandbox_file_write` let the agent run anything, but only inside the sandbox. Mapped folders are read-only unless you add `:rw`.
