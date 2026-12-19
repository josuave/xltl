# Getting started

Write a test project that drives your Windows app inside Windows Sandbox.
For a complete working version of everything below, see [examples/notes](../examples/notes).

## 1. Machine

- Windows 11 24H2 or later, Pro, Enterprise or Education.
- Windows Sandbox enabled (`Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM`, then reboot) and updated from the Store, so `wsb` is on PATH. Check with `wsb --version`.
- .NET 10 or later. The packages target `net10.0` and `net11.0`; the examples below use `net11.0`.
- Only one sandbox can run per machine, so tests on one machine run one after another.
- Real input and screenshots need an unlocked session and a visible, not minimized, sandbox window. On a CI runner, use an interactive (auto-logon) session, not a service.

## 2. Package feed

The packages are on the GitHub Packages feed of `josuave`. GitHub Packages needs a token for NuGet even when the package is public, so you need a GitHub token with `read:packages`:

- Locally: a [classic personal access token](https://github.com/settings/tokens/new?scopes=read:packages) with `read:packages`.
- In GitHub Actions: `secrets.GITHUB_TOKEN` works once the package grants your repository access (package page > Package settings > Manage Actions access).

Add a `nuget.config` next to your solution:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="xltl" value="https://nuget.pkg.github.com/josuave/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
    <packageSource key="xltl"><package pattern="Xltl*" /></packageSource>
  </packageSourceMapping>
</configuration>
```

Then store the credentials once, outside the repo:

```
dotnet nuget update source xltl --username <github-user> --password <token> --store-password-in-clear-text
```

In Actions, do the same in a step before restore with `--password ${{ secrets.GITHUB_TOKEN }}` (and `permissions: packages: read`).

## 3. Test project

```
dotnet new console -n MyApp.UiTests
cd MyApp.UiTests
dotnet add package Xltl.Xunit --prerelease
dotnet add package xunit.v3
```

`MyApp.UiTests.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0-windows</TargetFramework>
    <OutputType>Exe</OutputType>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Xltl.Xunit" Version="0.1.*-*" />
    <PackageReference Include="xunit.v3" Version="4.0.4" />
  </ItemGroup>
  <ItemGroup>
    <Using Include="Xltl" />
    <Using Include="Xltl.Xunit" />
    <Using Include="Xltl.Assertions" Static="true" />
    <Using Include="Xunit" />
  </ItemGroup>
</Project>
```

On build, the `Xltl` package copies the agent to `bin/<config>/net11.0-windows/xltl-agent/`, which is where the sandbox looks for it. Set `<XltlCopyAgent>false</XltlCopyAgent>` and `SandboxOptions.AgentPath` to use your own build of the agent.

Delete `Program.cs` (xUnit v3 provides `Main`). Add `global.json` so `dotnet test` uses Microsoft.Testing.Platform:

```json
{ "test": { "runner": "Microsoft.Testing.Platform" } }
```

## 4. Map your app in

The sandbox starts clean every time and has no Store apps (no Notepad). Map your build in read-only with a fixture:

```csharp
using Xltl;
using Xltl.Xunit;

[assembly: AssemblyFixture(typeof(MyAppFixture))]

public sealed class MyAppFixture : SandboxFixture
{
    public const string GuestDir = @"C:\MyApp";

    protected override SandboxOptions CreateOptions()
    {
        var options = new SandboxOptions
        {
            DefaultTimeout = TimeSpan.FromSeconds(10),
            // Runs once after boot: installers, registry seeds, ...
            Setup = sandbox => sandbox.RunAsync("reg.exe", @"add HKCU\Software\MyApp /v FirstRun /t REG_DWORD /d 0 /f"),
        };
        options.MappedFolders.Add(new MappedFolder(@"C:\src\MyApp\bin\Release\publish", GuestDir));
        return options;
    }
}
```

## 5. Tests

```csharp
public class MainWindowTests(MyAppFixture fixture) : SandboxTest(fixture)
{
    [Fact]
    public async Task Saves_a_note()
    {
        var app = await Sandbox.LaunchAsync($@"{MyAppFixture.GuestDir}\MyApp.exe");
        var window = app.MainWindow;

        await window.GetByRole(ControlType.Edit, "Note").FillAsync("hello");
        await window.GetByRole(ControlType.Button, "Save").ClickAsync();

        await Expect(window.GetByRole(ControlType.Text, "Saved")).ToBeVisibleAsync();
    }
}
```

- `SandboxFixture` boots one sandbox for the whole test assembly.
- `SandboxTest` kills processes your test launched after each test and saves a screenshot to the artifacts folder when one fails.
- `LaunchAsync` returns once the app shows its first window (up to `SandboxOptions.LaunchTimeout`, 30 s). For a console program or a launcher that exits, pass `waitForWindow: false`.
- Locators wait until the element is unique, visible, enabled and stable before acting. `Expect(...)` retries until `DefaultTimeout`.

Run:

```
dotnet test
```

Artifacts (screenshots, logs) land in `artifacts/<sandbox id>/` under the current directory, or `SandboxOptions.ArtifactsPath`.

## Traces

Every action and assertion can be recorded with its timing, locator, result and before/after screenshots (the target element is outlined on the "before" shot). `SandboxTest` does this per `SandboxOptions.Trace`:

| `Trace` | Writes `artifacts/<sandbox id>/<test>.trace.zip` |
|---|---|
| `RetainOnFailure` (default) | only for failed tests |
| `On` | for every test |
| `Off` | never (no screenshots taken) |

To view one, extract the zip and open `index.html`, or drop the zip onto any copy of that page. Without the xUnit base class, drive it directly:

```csharp
Sandbox.Tracing.Start("checkout");
using (Sandbox.Tracing.Group("Log in")) { /* actions are nested under this step */ }
await Sandbox.Tracing.StopAsync("checkout.trace.zip");
```

`Tracing.Screenshots = false` keeps timings and results but skips screenshots. `FillAsync`/`TypeAsync` text is stored in the trace, so don't trace secrets you type.

## Debugging the app under test

Debug a test in Visual Studio and breakpoints in your app's code hit too, even though the app runs in the sandbox. While a debugger is attached to the test process, xltl maps Visual Studio's Remote Tools into the sandbox (read-only), starts `msvsmon.exe` there, and after each `LaunchAsync` has that Visual Studio attach to the new process over "Remote (no authentication)".

- `XLTL_DEBUG=1` turns it on without a debugger on the tests (it then uses the only running Visual Studio); `XLTL_DEBUG=0` turns it off.
- Remote Tools come from the Visual Studio debugging the tests, else the newest install. Set `SandboxOptions.Debugging.RemoteToolsPath` to the `Remote Debugger\x64` folder of a standalone Remote Tools install. Its version must match your IDE.
- Code that runs before the attach finishes (the first lines of `Main`) can run before breakpoints bind.
- msvsmon runs without authentication. Only the sandbox's own subnet, which includes your machine, can reach it, and the sandbox is thrown away afterwards.

Everything is pluggable through `SandboxOptions.Debugging`:

```csharp
protected override SandboxOptions CreateOptions()
{
    var options = new SandboxOptions();
    // When to set up remote debugging at all (default: debugger attached, or XLTL_DEBUG).
    options.Debugging.Enabled = () => DebugOptions.IsRequested() || Environment.GetEnvironmentVariable("CI_DEBUG") == "1";
    // Which launches to attach to (default: all).
    options.Debugging.ShouldAttach = target => target.FileName.EndsWith("MyApp.exe");
    // How to attach. Tried in order until one returns true.
    options.Debugging.Attachers.Insert(0, DebuggerAttacher.When(
        target => Environment.GetEnvironmentVariable("MY_IDE") is not null,
        DebuggerAttacher.Create(async (target, ct) => await MyIde.AttachAsync(target.RemoteDebuggerAddress, target.ProcessId, ct))));
    // Last resort: log the address and process id, then wait until you attach by hand.
    options.Debugging.Attachers.Add(DebuggerAttacher.WaitForManualAttach(TimeSpan.FromMinutes(2)));
    return options;
}
```

Implement `IDebuggerAttacher` for anything bigger. `Sandbox.AttachDebuggerAsync(processId)` attaches to a process your app started itself, and `Sandbox.IsDebuggerAttachedAsync(processId)` checks from inside the sandbox. What happened is logged to `xltl.log` in the artifacts folder and to the debugger's Output window.

## Opt-in sandbox suites

To keep sandbox tests from running on machines without Windows Sandbox, override `SkipReason => SkipUnlessOptedIn` in your `SandboxFixture`. No sandbox boots and every `SandboxTest` skips until `XLTL_E2E=1`.

## Gherkin scenarios (Reqnroll)

Prefer `.feature` files? `Xltl.Reqnroll` gives [Reqnroll](https://reqnroll.net) scenarios the same lifecycle as `SandboxTest`: one sandbox for the run, reset after each scenario, screenshot and trace on failure. Each Gherkin step becomes a group in the trace.

Use a separate test project (don't mix `[Fact]` tests with an assembly fixture and scenarios in one assembly: each would launch a sandbox). Reference `Xltl.Reqnroll` and `Reqnroll.xunit.v3` instead of `Xltl.Xunit`:

```xml
<PropertyGroup>
  <!-- Generated .feature.cs goes to obj/, not next to the .feature files. -->
  <ReqnrollUseIntermediateOutputPathForCodeBehind>true</ReqnrollUseIntermediateOutputPathForCodeBehind>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="Xltl.Reqnroll" Version="0.1.*-*" />
  <PackageReference Include="Reqnroll.xunit.v3" Version="3.3.4" />
  <PackageReference Include="xunit.v3" Version="4.0.4" />
  <None Update="reqnroll.json" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

`reqnroll.json` (this is what brings in xltl's hooks):

```json
{ "bindingAssemblies": [ { "assembly": "Xltl.Reqnroll" } ] }
```

Name a `SandboxSession` subclass (the same base as `SandboxFixture`, so a fixture class works too) instead of an assembly fixture, and take `XltlContext` (or `WindowsSandbox`) in your step classes:

```csharp
using Reqnroll;
using Xltl.Reqnroll;

[assembly: XltlSandbox(typeof(MyAppSandbox))]
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)] // one sandbox

public sealed class MyAppSandbox : SandboxSession
{
    public override string? SkipReason => SkipUnlessOptedIn;

    protected override SandboxOptions CreateOptions()
    {
        var options = new SandboxOptions();
        options.MappedFolders.Add(new MappedFolder(@"C:\src\MyApp\bin\Release\publish", @"C:\MyApp"));
        return options;
    }
}

[Binding]
public sealed class NoteSteps(XltlContext context)
{
    [Given("MyApp is running")]
    public Task Start() => context.LaunchAsync(@"C:\MyApp\MyApp.exe");

    [When("I save the note {string}")]
    public async Task Save(string text)
    {
        var window = context.App!.MainWindow;
        await window.GetByRole(ControlType.Edit, "Note").FillAsync(text);
        await window.GetByRole(ControlType.Button, "Save").ClickAsync();
    }

    [Then("I see {string}")]
    public Task See(string text) => Expect(context.App!.MainWindow.GetByRole(ControlType.Text, text)).ToBeVisibleAsync();
}
```

- Tag a scenario `@trace` to always keep its trace, `@no-trace` to never record one; otherwise `SandboxOptions.Trace` decides.
- Your own `[BeforeScenario]`/`[AfterScenario]` hooks at the default order run inside xltl's: the context is ready before yours, and the app is still running in yours.
- Prefer app-specific steps over a page object to a generic "click {string}" vocabulary. See [examples/cairoshell-gherkin](../examples/cairoshell-gherkin).

## TUnit

`Xltl.TUnit` has the same `SandboxFixture` and `SandboxTest` as `Xltl.Xunit`. Reference `Xltl.TUnit` and `TUnit`, share the fixture with `ClassDataSource`, and turn off parallelism (one sandbox per machine):

```csharp
using Xltl.TUnit;

[assembly: NotInParallel]

public sealed class MyAppFixture : SandboxFixture
{
    public override string? SkipReason => SkipUnlessOptedIn;
    protected override SandboxOptions CreateOptions() => new() { /* same as the xUnit fixture */ };
}

[ClassDataSource<MyAppFixture>(Shared = SharedType.PerTestSession)]
public class MainWindowTests(MyAppFixture fixture) : SandboxTest(fixture)
{
    [Test]
    public async Task Opens() => await Sandbox.LaunchAsync(@"C:\MyApp\MyApp.exe");
}
```

## Other test frameworks

The runner packages are thin. Everything they do is in the core `Xltl` package, so another framework needs only a few lines:

- `SandboxSession` owns the sandbox for the run: `StartAsync()` (honors `SkipReason`), `Sandbox`, `DisposeAsync()`. Call them from the framework's run-level setup and teardown.
- `session.BeginTest(name)` starts a test's trace and returns a `SandboxTestScope`. Call `scope.EndAsync(failureMessageOrNull)` when the test ends: it saves the trace and a failure screenshot, then resets the sandbox.

## Releasing xltl (maintainers)

Push a tag `vX.Y.Z` (for example `v0.1.0-alpha.1`). The [Packages workflow](../.github/workflows/packages.yml) packs `Xltl`, `Xltl.Xunit`, `Xltl.TUnit` and `Xltl.Reqnroll` at that version and pushes them to GitHub Packages with the workflow's `GITHUB_TOKEN`. A manual run pushes `0.0.0-ci.<run>` for trying a branch. Pull requests that touch packaging only pack.
