using Microsoft.AspNetCore.Server.Kestrel.Core;
using Xltl.Agent;

// Runs inside Windows Sandbox, in the logged-on user's session, so UI Automation sees the desktop.
var port = ArgValue(args, "--port") is { } p ? int.Parse(p) : 50555;
var artifacts = ArgValue(args, "--artifacts") ?? Path.Combine(Path.GetTempPath(), "xltl-artifacts");
Directory.CreateDirectory(artifacts);

// The host writes a random token per sandbox; every call must present it.
var tokenFile = ArgValue(args, "--token-file");
if (tokenFile is null || !File.Exists(tokenFile))
{
    Console.Error.WriteLine("xltl-agent: --token-file <path> is required and must exist.");
    return 2;
}
var token = File.ReadAllText(tokenFile).Trim();
if (token.Length < 16)
{
    Console.Error.WriteLine("xltl-agent: token is too short.");
    return 2;
}

// Opt-in (SandboxOptions.AgentTray). With the tray, the console starts hidden so it stays out of
// screenshots, focus and desktop-wide UIA searches; the tray can show it again (or pass --console show).
var tray = args.Contains("--tray");
if (tray && (ArgValue(args, "--console") ?? "hide") == "hide") ConsoleWindow.SetVisible(false);

var status = new AgentStatus(port, artifacts);
var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(port, o => o.Protocols = HttpProtocols.Http2));
builder.Logging.AddSimpleConsole();
builder.Services.AddSingleton(new AgentToken(token));
builder.Services.AddSingleton(status);
if (tray) builder.Services.AddHostedService<TrayIcon>();
builder.Services.AddGrpc(o =>
{
    o.MaxReceiveMessageSize = 64 * 1024 * 1024;
    // Calls are already token-gated; send exception messages so host-side failures are diagnosable.
    o.EnableDetailedErrors = true;
    o.Interceptors.Add<TokenInterceptor>();
});
builder.Services.AddSingleton<ProcessTracker>();
builder.Services.AddSingleton<UiEngine>();

var app = builder.Build();
app.MapGrpcService<AgentService>();
app.Lifetime.ApplicationStarted.Register(() => status.State = AgentState.Listening);
app.Lifetime.ApplicationStopping.Register(() => status.State = AgentState.Stopping);
try
{
    app.Run();
    return 0;
}
catch (Exception e)
{
    // Don't fail silently behind a hidden console.
    status.State = AgentState.Error;
    status.Error = e.Message;
    ConsoleWindow.SetVisible(true);
    Console.Error.WriteLine($"xltl-agent: {e}");
    return 1;
}

static string? ArgValue(string[] args, string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
