using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using Xltl.Mcp;

if (args.Any(a => a is "-h" or "--help" or "/?"))
{
    Console.WriteLine(ServerOptions.Usage);
    return 0;
}

var (options, error) = ServerOptions.Parse(args);
if (options is null)
{
    Console.Error.WriteLine($"xltl-mcp: {error}");
    Console.Error.WriteLine(ServerOptions.Usage);
    return 2;
}
if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("xltl-mcp: needs Windows 11 24H2 or later with Windows Sandbox.");
    return 1;
}

// stdout carries the MCP protocol (the transport writes to the raw stream): send any stray Console output to stderr.
Console.SetOut(Console.Error);

var session = Session.Create(options);
var builder = Host.CreateEmptyApplicationBuilder(settings: null);
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Information);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(session);
builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new Implementation
        {
            Name = "xltl",
            Title = "xltl: Windows apps in Windows Sandbox",
            Version = typeof(Session).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0",
        };
        o.ServerInstructions = Instructions.Text;
    })
    .WithStdioServerTransport()
    .WithTools<Tools>();

try
{
    // Returns when the client closes stdin or the process is asked to stop.
    await builder.Build().RunAsync();
}
finally
{
    // Stop the sandbox so none is left running after the client goes away.
    await session.DisposeAsync();
}
return 0;

internal static class Instructions
{
    public const string Text = """
        xltl drives Windows desktop apps (WPF, WinForms, WinUI, Win32) inside a throwaway Windows Sandbox, so you can install,
        click and break things without touching the user's machine.

        Workflow:
        1. app_launch starts an app (and boots the sandbox on first use, which takes 20 to 60 seconds) and returns a snapshot.
        2. Read the snapshot: each element has a ref such as e5. Act with ui_click, ui_fill, ui_type, ui_press, ui_check,
           ui_expand or ui_select, passing the ref. Every action returns a new snapshot; refs from older snapshots stop working.
        3. Check results with ui_verify and wait for slow UI with ui_wait_for.
        4. test_generate turns everything you did into an xUnit test using xltl's Playwright-style API.

        Prefer snapshots over screenshots. Use ui_snapshot with desktop=true for dialogs owned by other processes.
        sandbox_run runs installers and scripts; sandbox_file_read and sandbox_file_write reach files inside the sandbox.
        Paths inside the sandbox are Windows paths; the user's desktop there is C:\Users\WDAGUtilityAccount\Desktop.
        """;
}
