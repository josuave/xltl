using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using static Xltl.Mcp.LocatorGenerator;

namespace Xltl.Mcp;

/// <summary>A host folder to map into the sandbox.</summary>
/// <param name="HostPath">Folder on the host.</param>
/// <param name="SandboxPath">Path inside the sandbox. Default: the sandbox desktop\folder name.</param>
/// <param name="Writable">Let the sandbox write to it. Default false (read-only).</param>
internal sealed record FolderMapping(
    [property: Description("Folder on the host machine.")] string HostPath,
    [property: Description(@"Path inside the sandbox. Default: C:\Users\WDAGUtilityAccount\Desktop\<folder name>.")] string? SandboxPath = null,
    [property: Description("Let the sandbox write to the folder. Default false (read-only).")] bool Writable = false);

/// <summary>The MCP tools. Each runs alone (see <see cref="Session.ExclusiveAsync"/>) and turns xltl failures into tool errors.</summary>
[McpServerToolType]
internal sealed class Tools(Session session)
{
    // ---- Sandbox ----

    [McpServerTool(Name = "sandbox_start", Title = "Start the sandbox"), Description(
        "Boots a fresh Windows Sandbox with the xltl agent in it (20 to 60 seconds). Other tools start one on demand with the " +
        "server's options, so call this only to choose memory or mapped folders. Only one sandbox runs at a time.")]
    public Task<CallToolResult> SandboxStart(
        IProgress<ProgressNotificationValue> progress,
        [Description("Sandbox memory in MB.")] int? memoryMb = null,
        [Description("Host folders to map into the sandbox, in addition to the server's --map folders.")] FolderMapping[]? mappedFolders = null,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var sandbox = await session.StartAsync(o =>
            {
                if (memoryMb is { } m) o.MemoryMb = m;
                foreach (var f in mappedFolders ?? [])
                    o.MappedFolders.Add(ServerOptions.Map(f.HostPath, f.SandboxPath, f.Writable));
            }, Report(progress), cancellationToken);
            r.Section("Sandbox", DescribeSandbox(sandbox));
        }, cancellationToken);

    [McpServerTool(Name = "sandbox_stop", Title = "Stop the sandbox", Destructive = true), Description(
        "Shuts the sandbox down and discards everything in it. The recorded test steps are kept.")]
    public Task<CallToolResult> SandboxStop(CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            if (session.Sandbox is null)
            {
                r.Line("No sandbox is running.");
                return;
            }
            await session.StopAsync();
            r.Line("Sandbox stopped.");
        }, cancellationToken);

    [McpServerTool(Name = "sandbox_reset", Title = "Close launched apps", Destructive = true), Description(
        "Kills every process launched in the sandbox, keeping the sandbox and its files. Faster than stopping and starting again.")]
    public Task<CallToolResult> SandboxReset(CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var sandbox = RequireSandbox();
            await sandbox.ResetAsync(cancellationToken);
            session.ForgetApps();
            r.Line("Closed every launched app. Refs from earlier snapshots no longer work.");
        }, cancellationToken);

    [McpServerTool(Name = "sandbox_run", Title = "Run a command in the sandbox"), Description(
        "Runs a program in the sandbox, waits for it to exit and returns its exit code and output. For installers, scripts " +
        "and console tools; use app_launch for apps with windows. Example: command \"cmd.exe\", arguments \"/c dir C:\\\\\".")]
    public Task<CallToolResult> SandboxRun(
        IProgress<ProgressNotificationValue> progress,
        [Description("Program path inside the sandbox, or a name on its PATH, such as powershell.exe.")] string command,
        [Description("Command-line arguments.")] string arguments = "",
        [Description("Working directory inside the sandbox.")] string workingDirectory = "",
        [Description("Seconds before the process is killed. Default 120.")] int timeoutSeconds = 120,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var sandbox = await session.EnsureSandboxAsync(Report(progress), cancellationToken);
            var result = await sandbox.RunAsync(command, arguments, workingDirectory, TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)), cancellationToken);
            r.Code(session.Recorder.Add($"await Sandbox.RunAsync({Args(command, arguments, workingDirectory)});"));
            r.Section("Result", $"Exit code: {result.ExitCode}{(result.TimedOut ? " (killed after the timeout)" : "")}");
            if (result.StandardOutput.Length > 0) r.Section("Standard output", Fence(Clip(result.StandardOutput, 20_000)));
            if (result.StandardError.Length > 0) r.Section("Standard error", Fence(Clip(result.StandardError, 20_000)));
        }, cancellationToken);

    [McpServerTool(Name = "sandbox_file_read", Title = "Read a file in the sandbox", ReadOnly = true), Description("Reads a text file inside the sandbox.")]
    public Task<CallToolResult> FileRead(
        [Description(@"Path inside the sandbox, such as C:\Users\WDAGUtilityAccount\Desktop\out.txt.")] string path,
        [Description("Most characters to return. Default 50000.")] int maxChars = 50_000,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var text = await RequireSandbox().Files.ReadAllTextAsync(path, cancellationToken);
            r.Section(path, Fence(Clip(text, Math.Max(1, maxChars))));
        }, cancellationToken);

    [McpServerTool(Name = "sandbox_file_write", Title = "Write a file in the sandbox"), Description(
        "Writes a text file inside the sandbox, creating folders as needed. For test data and config files.")]
    public Task<CallToolResult> FileWrite(
        IProgress<ProgressNotificationValue> progress,
        [Description("Path inside the sandbox.")] string path,
        [Description("The file's text content.")] string content,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var sandbox = await session.EnsureSandboxAsync(Report(progress), cancellationToken);
            await sandbox.Files.WriteAllTextAsync(path, content, cancellationToken);
            r.Code(session.Recorder.Add($"await Sandbox.Files.WriteAllTextAsync({Lit(path)}, {Lit(content)});"));
        }, cancellationToken);

    // ---- Apps and snapshots ----

    [McpServerTool(Name = "app_launch", Title = "Launch an app"), Description(
        "Starts an app in the sandbox (booting the sandbox first if needed), waits for its window and returns a snapshot of it. " +
        "Examples: notepad.exe, charmap.exe, or an exe in a mapped folder.")]
    public Task<CallToolResult> AppLaunch(
        IProgress<ProgressNotificationValue> progress,
        [Description("Executable path inside the sandbox, or a name on its PATH.")] string path,
        [Description("Command-line arguments.")] string arguments = "",
        [Description("Working directory inside the sandbox.")] string workingDirectory = "",
        [Description("Wait for the app's first window. Set false for launchers and background processes. Default true.")] bool waitForWindow = true,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var sandbox = await session.EnsureSandboxAsync(Report(progress), cancellationToken);
            var app = await sandbox.LaunchAsync(path, arguments, workingDirectory, waitForWindow, cancellationToken);
            var tracked = session.Track(app, path);
            var args = Args(path, arguments, workingDirectory) + (waitForWindow ? "" : ", waitForWindow: false");
            r.Code(session.Recorder.Add($"var {tracked.Variable} = await Sandbox.LaunchAsync({args});"));
            r.Line($"Launched {path} as process {app.ProcessId}.");
            var scope = session.ScopeFor(app.ProcessId, desktop: false);
            r.Snapshot(scope, await session.SnapshotAsync(scope, cancellationToken));
        }, cancellationToken);

    [McpServerTool(Name = "ui_snapshot", Title = "Snapshot the UI", ReadOnly = true), Description(
        "Returns the UI Automation tree of an app's windows (default: the current app) or of the whole desktop, as YAML-like text. " +
        "Every element has a ref such as e5: pass it to ui_click, ui_fill and the other ui_ tools. Refs only last until the next snapshot. " +
        "Prefer this to screenshots for deciding what to do.")]
    public Task<CallToolResult> UiSnapshot(
        [Description("Process id of a launched app. Default: the app last snapshotted or launched.")] int? processId = null,
        [Description("Snapshot the whole desktop instead of one app: dialogs from other processes, the taskbar, a shell.")] bool desktop = false,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var scope = session.ScopeFor(processId, desktop);
            r.Snapshot(scope, await session.SnapshotAsync(scope, cancellationToken));
        }, cancellationToken);

    [McpServerTool(Name = "ui_screenshot", Title = "Take a screenshot", ReadOnly = true), Description(
        "Returns a PNG of the sandbox screen, or of one element. Needs the sandbox window open on the host and the host unlocked.")]
    public Task<CallToolResult> UiScreenshot(
        [Description("Ref of an element from the latest snapshot. Default: the whole screen.")] string? @ref = null,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var sandbox = RequireSandbox();
            var png = @ref is null ? await sandbox.ScreenshotAsync(cancellationToken) : await session.Resolve(@ref).Locator.ScreenshotAsync(cancellationToken);
            var file = Path.Combine(sandbox.ArtifactsDirectory, $"screenshot-{DateTime.Now:HHmmss-fff}.png");
            await File.WriteAllBytesAsync(file, png, cancellationToken);
            r.Line($"Saved to {file}").Image(png);
        }, cancellationToken);

    // ---- Actions ----

    [McpServerTool(Name = "ui_click", Title = "Click an element"), Description(
        "Clicks an element from the latest snapshot. Uses UI Automation (Invoke, Toggle, Select) when the element supports it, " +
        "otherwise a real mouse click. Waits for the element to be visible, enabled and still.")]
    public Task<CallToolResult> UiClick(
        [Description("Ref of the element, such as e5.")] string @ref,
        [Description("\"left\" (default), \"right\" or \"double\".")] string button = "left",
        CancellationToken cancellationToken = default) =>
        button.ToLowerInvariant() switch
        {
            "left" => Act(@ref, "ClickAsync()", (l, ct) => l.ClickAsync(cancellationToken: ct), cancellationToken),
            "right" => Act(@ref, "RightClickAsync()", (l, ct) => l.RightClickAsync(cancellationToken: ct), cancellationToken),
            "double" => Act(@ref, "DoubleClickAsync()", (l, ct) => l.DoubleClickAsync(cancellationToken: ct), cancellationToken),
            _ => Task.FromResult(Response.Error($"Unknown button '{button}'. Use left, right or double.")),
        };

    [McpServerTool(Name = "ui_fill", Title = "Fill a text field"), Description(
        "Replaces the text of an edit box or combo box with the given value (UI Automation Value pattern, or select-all and type).")]
    public Task<CallToolResult> UiFill(
        [Description("Ref of the element.")] string @ref,
        [Description("The new text.")] string value,
        CancellationToken cancellationToken = default) =>
        Act(@ref, $"FillAsync({Lit(value)})", (l, ct) => l.FillAsync(value, cancellationToken: ct), cancellationToken);

    [McpServerTool(Name = "ui_type", Title = "Type text"), Description(
        "Focuses the element and types text key by key with the real keyboard, for apps that react to each keystroke. " +
        "Use ui_fill to just set a value.")]
    public Task<CallToolResult> UiType(
        [Description("Ref of the element.")] string @ref,
        [Description("The text to type.")] string text,
        CancellationToken cancellationToken = default) =>
        Act(@ref, $"TypeAsync({Lit(text)})", (l, ct) => l.TypeAsync(text, cancellationToken: ct), cancellationToken);

    [McpServerTool(Name = "ui_press", Title = "Press a key"), Description(
        "Focuses the element and presses a key or chord, such as Enter, Escape, Tab, F5, Control+S or Alt+F4.")]
    public Task<CallToolResult> UiPress(
        [Description("Ref of the element to focus first.")] string @ref,
        [Description("Key or chord, Playwright style: Enter, ArrowDown, Control+Shift+S.")] string keys,
        CancellationToken cancellationToken = default) =>
        Act(@ref, $"PressAsync({Lit(keys)})", (l, ct) => l.PressAsync(keys, cancellationToken: ct), cancellationToken);

    [McpServerTool(Name = "ui_check", Title = "Check or uncheck"), Description("Sets a check box, toggle button or radio button on or off.")]
    public Task<CallToolResult> UiCheck(
        [Description("Ref of the element.")] string @ref,
        [Description("True to check (default), false to uncheck.")] bool @checked = true,
        CancellationToken cancellationToken = default) =>
        @checked
            ? Act(@ref, "CheckAsync()", (l, ct) => l.CheckAsync(cancellationToken: ct), cancellationToken)
            : Act(@ref, "UncheckAsync()", (l, ct) => l.UncheckAsync(cancellationToken: ct), cancellationToken);

    [McpServerTool(Name = "ui_expand", Title = "Expand or collapse"), Description("Expands or collapses a tree item, combo box, menu or expander.")]
    public Task<CallToolResult> UiExpand(
        [Description("Ref of the element.")] string @ref,
        [Description("True to expand (default), false to collapse.")] bool expanded = true,
        CancellationToken cancellationToken = default) =>
        expanded
            ? Act(@ref, "ExpandAsync()", (l, ct) => l.ExpandAsync(cancellationToken: ct), cancellationToken)
            : Act(@ref, "CollapseAsync()", (l, ct) => l.CollapseAsync(cancellationToken: ct), cancellationToken);

    [McpServerTool(Name = "ui_select", Title = "Select an item"), Description("Selects a list item, tab, tree item or radio button (SelectionItem pattern).")]
    public Task<CallToolResult> UiSelect(
        [Description("Ref of the element.")] string @ref,
        CancellationToken cancellationToken = default) =>
        Act(@ref, "SelectAsync()", (l, ct) => l.SelectAsync(cancellationToken: ct), cancellationToken);

    // ---- Waiting and checks ----

    [McpServerTool(Name = "ui_wait_for", Title = "Wait for text"), Description(
        "Waits until an element whose name contains the text appears (text) or is gone (textGone) in the current app, or the " +
        "desktop; or just waits some seconds. Then returns a fresh snapshot.")]
    public Task<CallToolResult> UiWaitFor(
        [Description("Wait until an element with this text in its name is visible.")] string? text = null,
        [Description("Wait until no element has this text in its name.")] string? textGone = null,
        [Description("With text or textGone: most seconds to wait (default 10). Alone: seconds to wait.")] double? seconds = null,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            if (text is null && textGone is null)
            {
                var wait = TimeSpan.FromSeconds(Math.Clamp(seconds ?? 1, 0, 60));
                await Task.Delay(wait, cancellationToken);
                r.Code(session.Recorder.Add($"await Task.Delay(TimeSpan.FromSeconds({wait.TotalSeconds:0.###}));"));
            }
            else
            {
                var scope = session.ScopeFor(null, desktop: false);
                var (root, rootCode) = scope.App is { } app ? (app.Window(), $"{scope.Code}.Window()") : (scope.Desktop!, scope.Code);
                var options = new AssertOptions { Timeout = TimeSpan.FromSeconds(Math.Clamp(seconds ?? 10, 0, 300)) };
                var timeout = seconds is null ? "" : $"new AssertOptions {{ Timeout = TimeSpan.FromSeconds({options.Timeout!.Value.TotalSeconds:0.###}) }}";
                if (text is not null)
                {
                    await Assertions.Expect(root.GetByName(text, exact: false).First).ToBeVisibleAsync(options);
                    r.Code(session.Recorder.Add($"await Expect({rootCode}.GetByName({Lit(text)}, exact: false).First).ToBeVisibleAsync({timeout});"));
                }
                if (textGone is not null)
                {
                    await Assertions.Expect(root.GetByName(textGone, exact: false)).ToHaveCountAsync(0, options);
                    r.Code(session.Recorder.Add($"await Expect({rootCode}.GetByName({Lit(textGone)}, exact: false)).ToHaveCountAsync(0{(timeout.Length > 0 ? ", " + timeout : "")});"));
                }
            }
            await AppendSnapshotAsync(r, cancellationToken);
        }, cancellationToken);

    [McpServerTool(Name = "ui_verify", Title = "Check an element", ReadOnly = true), Description(
        "Asserts something about an element, retrying until the default timeout, and records it as an Expect(...) line in the " +
        "generated test. check is one of: visible, hidden, enabled, disabled, checked, unchecked, text, value. text and value need expected.")]
    public Task<CallToolResult> UiVerify(
        [Description("Ref of the element.")] string @ref,
        [Description("visible, hidden, enabled, disabled, checked, unchecked, text or value.")] string check,
        [Description("Expected text or value (for check text or value).")] string? expected = null,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var node = session.Resolve(@ref);
            var located = await session.LocatorForAsync(node, cancellationToken);
            var expect = Assertions.Expect(located.Locator);
            (Func<Task> Run, string Call) pick = check.ToLowerInvariant() switch
            {
                "visible" => (() => expect.ToBeVisibleAsync(), "ToBeVisibleAsync()"),
                "hidden" => (() => expect.Not.ToBeVisibleAsync(), "Not.ToBeVisibleAsync()"),
                "enabled" => (() => expect.ToBeEnabledAsync(), "ToBeEnabledAsync()"),
                "disabled" => (() => expect.Not.ToBeEnabledAsync(), "Not.ToBeEnabledAsync()"),
                "checked" => (() => expect.ToBeCheckedAsync(), "ToBeCheckedAsync()"),
                "unchecked" => (() => expect.Not.ToBeCheckedAsync(), "Not.ToBeCheckedAsync()"),
                "text" => (() => expect.ToHaveTextAsync(Expected()), $"ToHaveTextAsync({Lit(Expected())})"),
                "value" => (() => expect.ToHaveValueAsync(Expected()), $"ToHaveValueAsync({Lit(Expected())})"),
                _ => throw new ToolException($"Unknown check '{check}'. Use visible, hidden, enabled, disabled, checked, unchecked, text or value."),
            };
            await pick.Run();
            var code = located.Stable
                ? session.Recorder.Add($"await Expect({located.Code}).{pick.Call};")
                : session.Recorder.AddCall(located, pick.Call, node.ToString()).Replace("await <locator>.", "await Expect(<locator>).", StringComparison.Ordinal);
            r.Code(code).Line("Passed.");

            string Expected() => expected ?? throw new ToolException($"check '{check}' needs expected.");
        }, cancellationToken);

    // ---- Code generation ----

    [McpServerTool(Name = "ui_generate_locator", Title = "Generate a locator", ReadOnly = true), Description(
        "Returns C# for a locator that finds the element in a test: by AutomationId, role and name, or name, checked to match only that element.")]
    public Task<CallToolResult> UiGenerateLocator(
        [Description("Ref of the element.")] string @ref,
        CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var node = session.Resolve(@ref);
            var located = await session.LocatorForAsync(node, cancellationToken);
            if (located.Stable) r.Code(located.Code, "Locator");
            else r.Line($"No AutomationId, role or name finds only {node}. It can be found by position ({located.Code}), which breaks when the layout changes. Give the element an AutomationId (WPF: x:Name or AutomationProperties.AutomationId).");
        }, cancellationToken);

    [McpServerTool(Name = "test_generate", Title = "Generate a test", ReadOnly = true), Description(
        "Returns an xUnit test (xltl + Xltl.Xunit) that repeats every launch, action, check and wait from this session, in order. " +
        "It includes a fixture that starts the same sandbox; if the test project already has a fixture, pass its name instead.")]
    public Task<CallToolResult> TestGenerate(
        [Description("Test class name. Default RecordedTests.")] string? className = null,
        [Description("Test method name, such as Saves_a_note. Default Recorded_session.")] string? testName = null,
        [Description("The test project's existing fixture class (a SandboxFixture registered with AssemblyFixture), such as MyAppFixture. Leave out if it has none.")] string? fixtureName = null,
        CancellationToken cancellationToken = default) =>
        Run(r =>
        {
            r.Code(session.Recorder.Generate(TestRecorder.Identifier(className, "RecordedTests"), TestRecorder.Identifier(testName, "Recorded_session"),
                fixtureName, session.StartedWith), "Test");
            r.Line("Needs the Xltl.Xunit and xunit.v3 packages, and Windows 11 24H2+ with Windows Sandbox to run.");
            return Task.CompletedTask;
        }, cancellationToken);

    [McpServerTool(Name = "test_clear", Title = "Start a new test", Destructive = true), Description(
        "Forgets the steps recorded so far, so test_generate starts from the next step.")]
    public Task<CallToolResult> TestClear(CancellationToken cancellationToken = default) =>
        Run(r =>
        {
            session.Recorder.Clear();
            r.Line("Recorded steps cleared.");
            return Task.CompletedTask;
        }, cancellationToken);

    // ---- Tracing ----

    [McpServerTool(Name = "trace_start", Title = "Start a trace"), Description(
        "Starts recording a trace: every following action and check, with before and after screenshots. Stop it with trace_stop.")]
    public Task<CallToolResult> TraceStart(
        [Description("Title shown in the trace viewer.")] string? title = null,
        CancellationToken cancellationToken = default) =>
        Run(r =>
        {
            var sandbox = RequireSandbox();
            if (sandbox.Tracing.IsRecording) throw new ToolException("A trace is already recording. Call trace_stop first.");
            sandbox.Tracing.Start(title ?? "xltl-mcp session");
            r.Line("Tracing started.");
            return Task.CompletedTask;
        }, cancellationToken);

    [McpServerTool(Name = "trace_stop", Title = "Stop the trace"), Description(
        "Stops the trace and saves it as a zip. Open the zip's index.html in a browser to step through it.")]
    public Task<CallToolResult> TraceStop(CancellationToken cancellationToken = default) =>
        Run(async r =>
        {
            var sandbox = RequireSandbox();
            if (!sandbox.Tracing.IsRecording) throw new ToolException("No trace is recording. Call trace_start first.");
            var zip = await sandbox.Tracing.StopAsync(Path.Combine(sandbox.ArtifactsDirectory, $"trace-{DateTime.Now:HHmmss}.zip"), cancellationToken: cancellationToken);
            session.TracePath = zip;
            r.Line($"Trace saved to {zip}");
        }, cancellationToken);

    // ---- Helpers ----

    private Task<CallToolResult> Act(string reference, string call, Func<Locator, CancellationToken, Task> action, CancellationToken ct) =>
        Run(async r =>
        {
            var node = session.Resolve(reference);
            var located = await session.LocatorForAsync(node, ct);
            await action(located.Locator, ct);
            r.Code(session.Recorder.AddCall(located, call, node.ToString()));
            await Task.Delay(session.Options.SettleDelay, ct);
            await AppendSnapshotAsync(r, ct);
        }, ct);

    private async Task AppendSnapshotAsync(Response r, CancellationToken ct)
    {
        if (session.LastScope is not { } scope || session.Sandbox is null) return;
        r.Snapshot(scope, await session.SnapshotAsync(scope, ct));
    }

    private Task<CallToolResult> Run(Func<Response, Task> body, CancellationToken ct) =>
        session.ExclusiveAsync(async () =>
        {
            var response = new Response();
            try
            {
                await body(response);
                return response.Build();
            }
            catch (ToolException e)
            {
                return Response.Error(e.Message);
            }
            catch (XltlAssertionException e)
            {
                return Response.Error($"Check failed: {e.Message}");
            }
            catch (XltlTimeoutException e)
            {
                return Response.Error($"{e.Message} Call ui_snapshot to see the UI as it is now.");
            }
            catch (StrictModeViolationException e)
            {
                return Response.Error(e.Message);
            }
            catch (XltlException e)
            {
                return Response.Error(e.Message);
            }
            catch (PlatformNotSupportedException e)
            {
                return Response.Error(e.Message);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Response.Error("The sandbox did not answer in time.");
            }
        }, ct);

    private WindowsSandbox RequireSandbox() =>
        session.Sandbox ?? throw new ToolException("No sandbox is running. Call app_launch or sandbox_start first.");

    private static IProgress<string> Report(IProgress<ProgressNotificationValue> progress)
    {
        var step = 0;
        return new Progress(message => progress.Report(new ProgressNotificationValue { Progress = ++step, Message = message }));
    }

    private sealed class Progress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private static string DescribeSandbox(WindowsSandbox sandbox)
    {
        var o = sandbox.Options;
        var lines = new List<string>
        {
            $"Id: {sandbox.Id}",
            $"Windows: {sandbox.AgentInfo.OsVersion}",
            $"Artifacts (screenshots, traces, log): {sandbox.ArtifactsDirectory}",
        };
        if (o.MemoryMb is { } mb) lines.Add($"Memory: {mb} MB");
        foreach (var f in o.MappedFolders)
            lines.Add($"Mapped: {f.HostPath} -> {f.SandboxPath} ({(f.ReadOnly ? "read-only" : "writable")})");
        return string.Join('\n', lines);
    }

    private static string Args(string file, string arguments, string workingDirectory)
    {
        var s = Lit(file);
        if (arguments.Length > 0 || workingDirectory.Length > 0) s += $", {Lit(arguments)}";
        if (workingDirectory.Length > 0) s += $", {Lit(workingDirectory)}";
        return s;
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max] + $"\n... ({s.Length - max} more characters)";

    private static string Fence(string s) => $"```\n{s.TrimEnd()}\n```";
}
