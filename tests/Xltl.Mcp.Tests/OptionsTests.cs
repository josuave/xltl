using Xunit;

namespace Xltl.Mcp.Tests;

public class OptionsTests
{
    [Fact]
    public void Parses_the_command_line()
    {
        var (o, error) = ServerOptions.Parse(["--memory", "4096", "--timeout", "10", "--max-nodes", "300", "--vgpu", "--agent-tray"]);
        Assert.Null(error);
        Assert.NotNull(o);
        Assert.Equal(4096, o!.MemoryMb);
        Assert.Equal(TimeSpan.FromSeconds(10), o.DefaultTimeout);
        Assert.Equal(300, o.Snapshot.MaxNodes);
        Assert.True(o.VGpu && o.AgentTray);

        var sandbox = o.ToSandboxOptions("out");
        Assert.Equal((true, 4096, TraceMode.Off, "out"), (sandbox.Networking, sandbox.MemoryMb!.Value, sandbox.Trace, sandbox.ArtifactsPath));
    }

    [Theory]
    [InlineData("--bogus", "Unknown option '--bogus'.")]
    [InlineData("--no-networking", "Unknown option '--no-networking'.")]
    [InlineData("--memory", "--memory needs a value.")]
    [InlineData("--memory x", "--memory needs a positive number.")]
    public void Rejects_bad_arguments(string args, string message)
    {
        var (o, error) = ServerOptions.Parse(args.Split(' '));
        Assert.Null(o);
        Assert.Equal(message, error);
    }

    [Fact]
    public void Maps_folders_read_only_to_the_sandbox_desktop_by_default()
    {
        var dir = Path.Combine(Path.GetTempPath(), "build-out");

        var plain = ServerOptions.ParseMap(dir);
        Assert.Equal((Path.GetFullPath(dir), @"C:\Users\WDAGUtilityAccount\Desktop\build-out", true), (plain.HostPath, plain.SandboxPath, plain.ReadOnly));

        var custom = ServerOptions.ParseMap(dir + @"=C:\app:rw");
        Assert.Equal((@"C:\app", false), (custom.SandboxPath, custom.ReadOnly));
    }

    [Theory]
    [InlineData("saves a note", "Saves_a_note")]
    [InlineData("  Saves  -- the note! ", "Saves_the_note")]
    [InlineData("1st run", "_1st_run")]
    [InlineData("!!!", "Fallback")]
    [InlineData(null, "Fallback")]
    public void Makes_identifiers(string? text, string expected) =>
        Assert.Equal(expected, TestRecorder.Identifier(text, "Fallback"));

    [Theory]
    [InlineData("OK", "\"OK\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData(@"C:\a ""b""", @"@""C:\a """"b""""""")]
    [InlineData("line\nbreak\\", "\"line\\nbreak\\\\\"")]
    public void Writes_string_literals(string value, string expected) =>
        Assert.Equal(expected, LocatorGenerator.Lit(value));
}
