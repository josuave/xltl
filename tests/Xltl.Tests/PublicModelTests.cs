using Xltl.Protocol;
using Xunit;
using static Xltl.Tests.FakeAgent;

namespace Xltl.Tests;

public class PublicModelTests
{
    private static App App(FakeAgent agent) => new(agent, 42, TimeSpan.FromMilliseconds(400));

    [Fact]
    public async Task InfoAsync_returns_a_public_snapshot()
    {
        var wire = El("OK");
        wire.ToggleState = 1;
        var info = await App(new FakeAgent().Returns([wire])).MainWindow.GetByName("OK").InfoAsync();

        Assert.Equal("OK", info.Name);
        Assert.Equal(ToggleState.On, info.ToggleState);
        Assert.Equal(new ElementBounds(wire.Bounds.X, wire.Bounds.Y, wire.Bounds.Width, wire.Bounds.Height), info.Bounds);
    }

    [Theory]
    [InlineData(-1, ToggleState.Unsupported)]
    [InlineData(0, ToggleState.Off)]
    [InlineData(2, ToggleState.Indeterminate)]
    [InlineData(7, ToggleState.Unsupported)]
    public void Toggle_state_maps_from_the_wire(int wire, ToggleState expected) =>
        Assert.Equal(expected, ElementInfo.From(new Protocol.ElementInfo { ToggleState = wire }).ToggleState);

    [Fact]
    public async Task Strict_mode_violation_lists_the_matches()
    {
        var e = await Assert.ThrowsAsync<StrictModeViolationException>(() =>
            App(new FakeAgent().Returns([El("A"), El("B")])).MainWindow.GetByRole(ControlType.Button).IsVisibleAsync());

        Assert.Equal(["A", "B"], e.Matches.Select(m => m.Name));
        Assert.IsAssignableFrom<XltlException>(e);
    }

    [Fact]
    public void Run_result_maps_from_the_wire()
    {
        var r = RunResult.From(new RunReply { ExitCode = 3, Stdout = "out", Stderr = "err", TimedOut = true });
        Assert.Equal(new RunResult(3, "out", "err", true), r);
    }

    [Fact]
    public void Every_xltl_exception_shares_one_base()
    {
        foreach (var t in typeof(XltlException).Assembly.GetExportedTypes().Where(t => typeof(Exception).IsAssignableFrom(t)))
            Assert.True(typeof(XltlException).IsAssignableFrom(t), $"{t} does not derive from XltlException");
    }

    [Fact]
    public void No_grpc_or_protobuf_type_is_public()
    {
        var leaks = typeof(WindowsSandbox).Assembly.GetExportedTypes()
            .Where(t => t.Namespace?.StartsWith("Xltl.Protocol", StringComparison.Ordinal) == true);
        Assert.Empty(leaks);
    }
}
