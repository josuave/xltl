using System.IO.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Xltl.Mcp.Tests;

/// <summary>The real server (tools, DI, JSON binding) wired to an MCP client over in-memory pipes, with a fake sandbox.</summary>
internal sealed class Harness : IAsyncDisposable
{
    private readonly IHost _host;
    private readonly string _agentDir = Directory.CreateTempSubdirectory("xltl-mcp-agent-").FullName;

    public FakeUi Ui { get; } = new();
    public FakeBackend Backend { get; } = new();
    public Session Session { get; }
    public McpClient Client { get; private set; } = null!;
    public string Output { get; } = Directory.CreateTempSubdirectory("xltl-mcp-out-").FullName;

    private Harness()
    {
        File.WriteAllText(Path.Combine(_agentDir, "Xltl.Agent.exe"), "");
        var options = new ServerOptions { AgentPath = _agentDir, OutputDirectory = Output, SettleDelay = TimeSpan.Zero, DefaultTimeout = TimeSpan.FromSeconds(1) };
        Session = new Session(options, (o, ct) => WindowsSandbox.StartAsync(o, Backend, (_, _) => Ui, ct));

        var toServer = new Pipe();
        var toClient = new Pipe();
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Services.AddSingleton(Session);
        builder.Services.AddMcpServer(o => o.ServerInfo = new Implementation { Name = "xltl", Version = "test" })
            .WithStreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream())
            .WithTools<Tools>();
        _host = builder.Build();
        ClientTransport = new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream());
    }

    private StreamClientTransport ClientTransport { get; }

    public static async Task<Harness> StartAsync()
    {
        var h = new Harness();
        await h._host.StartAsync();
        h.Client = await McpClient.CreateAsync(h.ClientTransport);
        return h;
    }

    /// <summary>Calls a tool and returns its text, failing the test if it reports an error (unless <paramref name="expectError"/>).</summary>
    public async Task<string> CallAsync(string tool, object? args = null, bool expectError = false)
    {
        var dict = args?.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args)) ?? [];
        var result = await Client.CallToolAsync(tool, dict!);
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        if (result.IsError == true && !expectError) throw new Xunit.Sdk.XunitException($"{tool} failed: {text}");
        if (result.IsError != true && expectError) throw new Xunit.Sdk.XunitException($"{tool} should have failed: {text}");
        return text;
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _host.StopAsync();
        _host.Dispose();
        await Session.DisposeAsync();
    }
}
