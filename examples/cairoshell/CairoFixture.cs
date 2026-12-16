using Xltl;
using Xltl.Xunit;

namespace CairoShell.Tests;

/// <summary>
/// One sandbox for the whole run, with a Cairo build mapped in read-only at <see cref="Cairo.GuestDir"/>.
/// </summary>
public sealed class CairoFixture : SandboxFixture
{
    /// <summary>Opt in with XLTL_E2E=1, like the other sandbox tests.</summary>
    public override string? SkipReason => SkipUnlessOptedIn;

    protected override SandboxOptions CreateOptions() => Cairo.CreateOptions();
}
