# CairoShell Gherkin example

The Places-menu and About-dialog tests from `../cairoshell`, written as
Gherkin scenarios on `Xltl.Reqnroll` instead of plain xUnit facts.

Setup is the same Cairo build as the xUnit example
(`../cairoshell/build-cairo.ps1`, or `CAIRO_DIR`), on a Windows Sandbox
capable machine:

```powershell
dotnet test --project examples/cairoshell-gherkin
```

What differs from the xUnit example:

- `Features/MenuBar.feature` holds the scenarios; `CairoSteps.cs` binds
  them to the same `Cairo` page object (`../cairoshell/Cairo.cs`, compiled
  into both projects) and assertions.
- The sandbox is supplied by `CairoSandboxFactory`
  (`[assembly: XltlSandbox(...)]`) instead of an assembly fixture; both use
  `Cairo.CreateOptions()`.
- `reqnroll.json` lists `Xltl.Reqnroll` as a binding assembly, which is
  what brings in the lifecycle hooks: reset after each scenario,
  screenshot + trace zip on failure, trace groups per Gherkin step.
  Tag a scenario `@trace` to force a trace, `@no-trace` to suppress one.

The remaining xUnit tests (taskbar, first run) stay as plain facts on
purpose: the two examples are a side-by-side comparison, not a migration.
