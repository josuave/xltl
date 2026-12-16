# AGENTS.md

Guidance for coding agents working in this repo. [CONTRIBUTING.md](CONTRIBUTING.md) applies too.

## Build and test

```
dotnet build xltl.slnx
dotnet test --solution xltl.slnx
```

- Needs the .NET 11 SDK. Without it, add `-p:XltlTfm=net10.0` and drop the `sdk` block from `global.json` locally (don't commit that).
- Warnings are errors. Every public member needs an XML doc comment.
- Public API is tracked in `PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt`. After changing it: `dotnet format analyzers <project>.csproj --diagnostics RS0016 --severity warn`.
- Sandbox tests skip unless `XLTL_E2E=1`, and need a real Windows 11 24H2+ machine with Windows Sandbox. CI (GitHub-hosted) can't run them. Only one sandbox can run per machine: check `wsb list` first and never stop a sandbox you didn't start.
- Tests use Microsoft.Testing.Platform: `dotnet test --project <path>`.

## Layout

- `src/Xltl`: host library (`WindowsSandbox`, `App`, `Locator`, assertions, tracing).
- `src/Xltl.Agent`: in-sandbox agent (FlaUI/UIA3, gRPC server).
- `src/Xltl.Xunit`, `src/Xltl.Reqnroll`: test framework integrations.
- gRPC contract and generated types stay internal. The public API uses xltl's own types.

## Commits and pull requests

- AI attribution is one commit trailer and nothing else:

  ```
  Co-authored-by: Claude <noreply@anthropic.com>
  ```

  (Other tools: their own name and noreply address.) No session or conversation links, no "generated with" lines, nothing in PR titles or descriptions, no tool names in branch names.
- Commit author: the maintainer's GitHub noreply address, not a personal email.
- Short imperative commit subjects. One change per PR, with tests.
- `main` is protected: work on a branch and open a PR.
