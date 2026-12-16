using System.IO.Compression;
using System.Text.Json;
using Xunit;
using static Xltl.Assertions;
using static Xltl.Tests.FakeAgent;

namespace Xltl.Tests;

public sealed class TracingTests : IDisposable
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G'];
    private readonly string _dir = Directory.CreateTempSubdirectory("xltl-trace-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static (Tracing Tracing, Locator Ok) Setup(FakeAgent agent)
    {
        var tracing = new Tracing(agent);
        var ok = new App(agent, 42, TimeSpan.FromMilliseconds(300), tracing).MainWindow.GetByName("OK");
        return (tracing, ok);
    }

    private async Task<(JsonElement Trace, ZipArchive Zip)> StopAndReadAsync(Tracing tracing, string? error = null)
    {
        var path = await tracing.StopAsync(Path.Combine(_dir, "sub", "t.trace.zip"), error);
        var zip = ZipFile.OpenRead(path);
        using var s = zip.GetEntry("trace.json")!.Open();
        return (JsonDocument.Parse(s).RootElement.Clone(), zip);
    }

    [Fact]
    public async Task Action_records_locator_bounds_and_before_after_screenshots()
    {
        var agent = new FakeAgent { Png = Png }.Returns([El(x: 5)]);
        var (tracing, ok) = Setup(agent);
        tracing.Start("my test");

        await ok.ClickAsync();
        await ok.FillAsync("hi");

        var (trace, zip) = await StopAndReadAsync(tracing);
        using var zipScope = zip;
        Assert.Equal("my test", trace.GetProperty("title").GetString());
        Assert.Equal("passed", trace.GetProperty("status").GetString());
        var events = trace.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(2, events.Count);
        var click = events[0];
        Assert.Equal("action", click.GetProperty("kind").GetString());
        Assert.Equal("Click", click.GetProperty("title").GetString());
        Assert.Equal(ok.ToString(), click.GetProperty("locator").GetString());
        Assert.Equal(5, click.GetProperty("bounds").GetProperty("x").GetDouble());
        Assert.False(click.TryGetProperty("error", out _));
        Assert.Equal("Fill \"hi\"", events[1].GetProperty("title").GetString());

        foreach (var w in new[] { "before", "after" })
        {
            var name = click.GetProperty(w).GetString()!;
            using var png = zip.GetEntry(name)!.Open();
            using var ms = new MemoryStream();
            png.CopyTo(ms);
            Assert.Equal(Png, ms.ToArray());
        }
        Assert.NotNull(zip.GetEntry("index.html"));
        Assert.NotNull(zip.GetEntry("trace.js"));
    }

    [Fact]
    public async Task Failed_action_records_error_and_rethrows()
    {
        var agent = new FakeAgent { Png = Png }.Returns([]);
        var (tracing, ok) = Setup(agent);
        tracing.Start();

        await Assert.ThrowsAsync<XltlTimeoutException>(() => ok.ClickAsync());

        var (trace, zip) = await StopAndReadAsync(tracing, "boom");
        using var zipScope = zip;
        Assert.Equal("failed", trace.GetProperty("status").GetString());
        Assert.Equal("boom", trace.GetProperty("error").GetString());
        var ev = trace.GetProperty("events")[0];
        Assert.Contains("no element matches", ev.GetProperty("error").GetString());
        Assert.False(ev.TryGetProperty("before", out _)); // never resolved
        Assert.True(ev.TryGetProperty("after", out _));   // failure state
    }

    [Fact]
    public async Task Assertions_are_recorded_pass_and_fail()
    {
        var agent = new FakeAgent { Png = Png }.Returns([El("Done")]);
        var (tracing, ok) = Setup(agent);
        tracing.Start();

        await Expect(ok).ToHaveTextAsync("Done");
        await Assert.ThrowsAsync<XltlAssertionException>(() => Expect(ok).Not.ToBeVisibleAsync());

        var (trace, zip) = await StopAndReadAsync(tracing);
        using var zipScope = zip;
        var events = trace.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal("expect", events[0].GetProperty("kind").GetString());
        Assert.Equal("Expect to have text \"Done\"", events[0].GetProperty("title").GetString());
        Assert.False(events[0].TryGetProperty("error", out _));
        Assert.Equal("Expect not to be visible", events[1].GetProperty("title").GetString());
        Assert.Contains("XltlAssertionException", events[1].GetProperty("error").GetString());
    }

    [Fact]
    public async Task Not_recording_takes_no_screenshots()
    {
        var agent = new FakeAgent { Png = Png }.Returns([El()]);
        var (tracing, ok) = Setup(agent);

        await ok.ClickAsync();
        await Expect(ok).ToBeVisibleAsync();

        Assert.False(tracing.IsRecording);
        Assert.Equal(0, agent.Screenshots);
    }

    [Fact]
    public async Task Screenshots_can_be_turned_off()
    {
        var agent = new FakeAgent { Png = Png }.Returns([El()]);
        var (tracing, ok) = Setup(agent);
        tracing.Screenshots = false;
        tracing.Start();

        await ok.ClickAsync();

        var (trace, zip) = await StopAndReadAsync(tracing);
        using var zipScope = zip;
        Assert.Equal(0, agent.Screenshots);
        Assert.False(trace.GetProperty("events")[0].TryGetProperty("before", out _));
    }

    [Fact]
    public async Task Screenshot_failure_is_a_warning_not_a_test_failure()
    {
        var agent = new FakeAgent { ScreenshotError = new InvalidOperationException("no desktop") }.Returns([El()]);
        var (tracing, ok) = Setup(agent);
        tracing.Start();

        await ok.ClickAsync();

        var (trace, zip) = await StopAndReadAsync(tracing);
        using var zipScope = zip;
        var ev = trace.GetProperty("events")[0];
        Assert.False(ev.TryGetProperty("error", out _));
        Assert.Contains("no desktop", ev.GetProperty("warnings")[0].GetString());
    }

    [Fact]
    public async Task Groups_nest_events()
    {
        var agent = new FakeAgent().Returns([El()]);
        var (tracing, ok) = Setup(agent);
        tracing.Start();

        using (tracing.Group("outer"))
        {
            using (tracing.Group("inner")) await ok.ClickAsync();
            await ok.ClickAsync();
        }
        await ok.ClickAsync();

        var (trace, zip) = await StopAndReadAsync(tracing);
        using var zipScope = zip;
        var e = trace.GetProperty("events").EnumerateArray()
            .Select(x => (Id: x.GetProperty("id").GetInt32(), Parent: x.TryGetProperty("parent", out var p) ? p.GetInt32() : 0))
            .ToList();
        Assert.Equal([(1, 0), (2, 1), (3, 2), (4, 1), (5, 0)], e);
    }

    [Fact]
    public async Task Stop_without_start_throws_and_discard_writes_nothing()
    {
        var tracing = new Tracing(new FakeAgent());
        await Assert.ThrowsAsync<InvalidOperationException>(() => tracing.StopAsync(Path.Combine(_dir, "x.zip")));
        tracing.Start();
        tracing.Discard();
        Assert.False(tracing.IsRecording);
        Assert.Empty(Directory.EnumerateFiles(_dir));
    }

    [Fact]
    public void Viewer_is_embedded()
    {
        var html = System.Text.Encoding.UTF8.GetString(Tracing.ViewerHtml());
        Assert.Contains("trace.js", html);
        Assert.Contains("deflate-raw", html);
    }
}
