using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Xltl.Mcp.Tests;

// Runs for the server's own target framework only: its output folder has every assembly the server needs, and only
// one sandbox can run per machine, so the frameworks must not run it in parallel.
#if XLTL_PRIMARY_TFM

/// <summary>
/// Starts the real xltl-mcp server as a child process over stdio, like an MCP client does, and drives Character Map
/// in a real sandbox. Needs Windows 11 24H2+ with Windows Sandbox and no other sandbox running. Opt in with XLTL_E2E=1.
/// </summary>
public partial class StdioE2ETests
{
    [Fact]
    public async Task Agent_drives_character_map_and_gets_a_test()
    {
        if (SandboxOptIn.SkipReason is { } skip) Assert.Skip(skip);

        var output = Directory.CreateTempSubdirectory("xltl-mcp-e2e-").FullName;
        var server = Path.Combine(AppContext.BaseDirectory, "Xltl.Mcp.dll");
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "xltl",
            Command = "dotnet",
            Arguments = [server, "--output", output],
        }));
        try
        {
            var launch = await CallAsync(client, "app_launch", new() { ["path"] = "charmap.exe" });
            Assert.Contains("var app = await Sandbox.LaunchAsync(\"charmap.exe\");", launch);
            var editRef = Ref().Match(launch.Split('\n').First(l => l.Contains("- edit \"Characters to copy", StringComparison.Ordinal))).Groups[1].Value;

            var fill = await CallAsync(client, "ui_fill", new() { ["ref"] = editRef, ["value"] = "xltl" });
            Assert.Matches(@"await app\.MainWindow\..+\.FillAsync\(""xltl""\);", fill);
            Assert.Contains("[value=\"xltl", fill);

            var test = await CallAsync(client, "test_generate", new() { ["testName"] = "fills character map" });
            Assert.Contains("public async Task Fills_character_map()", test);
            Assert.Contains("FillAsync(\"xltl\");", test);
        }
        finally
        {
            await CallAsync(client, "sandbox_stop", []);
        }
    }

    private static async Task<string> CallAsync(McpClient client, string tool, Dictionary<string, object?> args)
    {
        var result = await client.CallToolAsync(tool, args);
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        Assert.True(result.IsError != true, $"{tool} failed: {text}");
        return text;
    }

    [GeneratedRegex(@"\[ref=(e\d+)\]")]
    private static partial Regex Ref();
}
#endif
