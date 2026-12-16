using System.Xml.Linq;
using Xunit;

namespace Xltl.Tests;

public class WsbTests
{
    [Fact]
    public void Config_maps_options_and_payload_folders()
    {
        var o = new SandboxOptions { MemoryMb = 4096, VGpu = false, AgentPort = 6000 };
        o.MappedFolders.Add(new MappedFolder("app", @"C:\app"));
        var xml = XElement.Parse(WsbConfig.Build(o, "agent", "out"));

        Assert.Equal("Enable", xml.Element("Networking")!.Value);
        Assert.Equal("Disable", xml.Element("VGpu")!.Value);
        Assert.Equal("4096", xml.Element("MemoryInMB")!.Value);

        var folders = xml.Element("MappedFolders")!.Elements("MappedFolder").ToList();
        Assert.Equal(3, folders.Count);
        Assert.Equal(@"C:\xltl\agent", folders[0].Element("SandboxFolder")!.Value);
        Assert.Equal("true", folders[0].Element("ReadOnly")!.Value);
        Assert.Equal("false", folders[1].Element("ReadOnly")!.Value);
        Assert.Equal(@"C:\app", folders[2].Element("SandboxFolder")!.Value);

        Assert.EndsWith("bootstrap.cmd 6000", xml.Element("LogonCommand")!.Element("Command")!.Value);
    }

    [Fact]
    public void Agent_tray_flag_is_passed_only_when_enabled()
    {
        static string Cmd(bool tray) => XElement.Parse(WsbConfig.Build(new SandboxOptions { AgentTray = tray }, "a", "b"))
            .Element("LogonCommand")!.Element("Command")!.Value;
        Assert.EndsWith("bootstrap.cmd 50555", Cmd(false));
        Assert.EndsWith("bootstrap.cmd 50555 --tray", Cmd(true));
        Assert.Contains("%2", WsbConfig.BootstrapScript());
    }

    [Fact]
    public void Memory_omitted_when_unset() =>
        Assert.Null(XElement.Parse(WsbConfig.Build(new SandboxOptions(), "a", "b")).Element("MemoryInMB"));

    [Fact]
    public void Bootstrap_uses_crlf_and_starts_agent()
    {
        var script = WsbConfig.BootstrapScript();
        Assert.Contains("\r\n", script);
        Assert.Contains(@"C:\xltl\agent\Xltl.Agent.exe", script);
        Assert.Contains("netsh advfirewall", script);
        Assert.Contains("remoteip=localsubnet", script);
        Assert.Contains(@"--token-file ""C:\xltl\agent\agent.token""", script);
    }

    [Theory]
    [InlineData("172.25.144.7", "172.25.144.7")]
    [InlineData("{\"ipAddress\":\"10.0.0.5\"}", "10.0.0.5")]
    [InlineData("no ip yet", null)]
    public void ParseIp(string output, string? expected) => Assert.Equal(expected, WsbCli.ParseIp(output));

    [Fact]
    public void ParseIds_reads_plain_and_raw_list_output()
    {
        const string id = "5d915fe5-fb92-493a-a365-03c20b2da766";
        Assert.Equal([id], WsbCli.ParseIds(id + "\r\n"));
        Assert.Equal([id], WsbCli.ParseIds($$"""{ "WindowsSandboxEnvironments": [ { "Id": "{{id}}" } ] }"""));
        Assert.Empty(WsbCli.ParseIds(""));
    }

    [Fact]
    public void Busy_message_names_the_running_sandbox()
    {
        var message = WsbCli.BusyMessage(["abc"]);
        Assert.Contains("already running (id abc)", message);
        Assert.Contains("one sandbox per host", message);
    }

    [Fact]
    public void Not_found_message_explains_old_windows_and_disabled_feature()
    {
        Assert.Contains("this is build 22631", WsbCli.NotFoundMessage("wsb.exe", new Version(10, 0, 22631)));
        Assert.Contains("Containers-DisposableClientVM", WsbCli.NotFoundMessage("wsb.exe", new Version(10, 0, 26100)));
    }

    [Fact]
    public async Task Missing_wsb_fails_with_setup_steps()
    {
        var e = await Assert.ThrowsAsync<SandboxException>(() =>
            new WsbCli(@"C:\no\such\wsb.exe").StartAsync("id", "<Configuration />", TestContext.Current.CancellationToken));
        Assert.Contains("Containers-DisposableClientVM", e.Message);
    }
}
