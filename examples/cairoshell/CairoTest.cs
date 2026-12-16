using Xltl.Xunit;

[assembly: AssemblyFixture(typeof(CairoShell.Tests.CairoFixture))]
// One sandbox and one Cairo at a time: tests must not run in parallel.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace CairoShell.Tests;

/// <summary>
/// Base class for Cairo tests. Each test starts its own Cairo; <see cref="SandboxTest"/> kills it afterwards.
/// </summary>
public abstract class CairoTest(CairoFixture fixture) : SandboxTest(fixture)
{
    /// <summary>Starts Cairo and waits for its menu bar and taskbar.</summary>
    /// <param name="firstRun">Show the Welcome tour, as on a brand new install.</param>
    protected Task<Cairo> LaunchCairoAsync(bool firstRun = false) => Cairo.StartAsync(Sandbox, firstRun);
}
