# Contributing to xltl

Thanks for helping. Bug reports, fixes, docs and new locator or assertion ideas are all welcome.

## Before you start

- For a bug, open an issue with the xltl version, Windows build (`winver`), the test code, and the trace zip or failure screenshot from `artifacts/` if you have one.
- For a new feature or API change, open an issue first so we can agree on the shape. The public API is tracked (see below), so changes to it get a closer look.
- Security problems: see [SECURITY.md](SECURITY.md). Please don't open a public issue.
- Everyone taking part follows the [Code of Conduct](CODE_OF_CONDUCT.md).

## Build and test

You need the .NET 11 SDK. Everything except the sandbox tests builds and runs on Windows, Linux or macOS.

```
dotnet build xltl.slnx
dotnet test --solution xltl.slnx
```

Sandbox tests skip unless `XLTL_E2E=1`. CI runs on GitHub-hosted runners, which can't run Windows Sandbox, so if your change touches the agent, locators, actions or the sandbox lifecycle, run them on a Sandbox-capable machine (Windows 11 24H2+ Pro/Enterprise/Education, see [Getting started](docs/getting-started.md#1-machine)) and say so in the PR:

```
$env:XLTL_E2E=1
dotnet test --project tests/Xltl.E2E
dotnet test --project examples/notes/NotesApp.Tests
```

Only one sandbox can run per machine. Close any other sandbox first.

## Repo layout

| Path | What |
| --- | --- |
| `src/Protocol` | gRPC contract between host and agent (`xltl.proto`, internal) |
| `src/Xltl` | Host API: `WindowsSandbox`, `App`, `Locator`, assertions, tracing |
| `src/Xltl.Agent` | In-sandbox agent (self-contained win-x64 exe, carried inside the `Xltl` package) |
| `src/Xltl.Xunit` | xUnit v3 fixtures |
| `src/Xltl.TUnit` | TUnit fixtures |
| `src/Xltl.Reqnroll` | Reqnroll (Gherkin) hooks |
| `src/Xltl.Mcp` | `xltl-mcp`, the MCP server for AI agents (dotnet tool, carries the agent too). See [docs/mcp.md](docs/mcp.md) |
| `tests/Xltl.Tests` | Unit tests over a fake agent (run anywhere) |
| `tests/Xltl.Reqnroll.Tests` | Reqnroll lifecycle tests over a fake sandbox (run anywhere) |
| `tests/Xltl.TUnit.Tests` | TUnit lifecycle tests over a fake sandbox (run anywhere) |
| `tests/Xltl.Mcp.Tests` | MCP server tests over a fake UI (run anywhere), plus a stdio test against a real sandbox (`XLTL_E2E=1`) |
| `tests/Xltl.E2E` | Sandbox tests (`XLTL_E2E=1`, Windows only) |
| `examples/` | Samples, also run as sandbox tests |

No .NET 11 SDK yet? Add `-p:XltlTfm=net10.0` and drop the `sdk` block from `global.json` locally. `dotnet pack src/Xltl -o out` builds the main package with the agent inside.

The Cairo examples need a Cairo build: `./examples/cairoshell/build-cairo.ps1`, then `dotnet test --project examples/cairoshell` and `examples/cairoshell-gherkin`.

## Public API

The packaged libraries (`Xltl`, `Xltl.Xunit`, `Xltl.TUnit`, `Xltl.Reqnroll`) list their public API in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`. Adding or changing a public member fails the build (RS0016/RS0017) until the file is updated. To update it:

```
dotnet format analyzers src/Xltl/Xltl.csproj --diagnostics RS0016 --severity warn
```

Every public member needs an XML doc comment (the build fails without one). Keep the gRPC contract (`src/Protocol/xltl.proto`) and its generated types internal: the public API uses xltl's own types.

## Pull requests

- Keep each PR to one change, with tests. Unit tests use the fakes in `tests/Xltl.Tests` and run without a sandbox.
- Match the existing style. The build treats warnings as errors.
- By contributing, you agree that your contribution is licensed under the [Apache License 2.0](LICENSE).
