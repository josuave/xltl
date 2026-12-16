# Notes sample

The smallest complete xltl setup: a tiny WPF app and the tests that drive it in Windows Sandbox.
Start here, then look at [cairoshell](../cairoshell) for a real app.

| Project | What |
| --- | --- |
| [NotesApp](NotesApp) | A note editor: a text box, a Save button that writes `%LOCALAPPDATA%\NotesApp\note.txt`, a word wrap check box. |
| [NotesApp.Tests](NotesApp.Tests) | xUnit tests. Building them publishes NotesApp self-contained (the sandbox has no .NET runtime) next to the tests. |

Run on a Windows Sandbox-capable machine (see [Getting started](../../docs/getting-started.md#1-machine)):

```
$env:XLTL_E2E=1
dotnet test --project examples/notes/NotesApp.Tests
```

Without `XLTL_E2E=1` the tests skip, so `dotnet test` on the whole repo never boots a sandbox.

What to look at:

- [NotesFixture.cs](NotesApp.Tests/NotesFixture.cs): one sandbox per test assembly. The app is mapped in read-only and copied to the sandbox's disk in `Setup`, because a self-contained app loads slowly from a mapped folder.
- [NotesTests.cs](NotesApp.Tests/NotesTests.cs): launching the app (which waits for its window), locators by role, name and AutomationId (`x:Name`), actions, retrying `Expect` assertions, and reading a file the app wrote inside the sandbox.
