[assembly: AssemblyFixture(typeof(NotesApp.Tests.NotesFixture))]
// One sandbox per machine: run tests one at a time.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace NotesApp.Tests;

/// <summary>One sandbox for the whole assembly, with the published NotesApp copied in.</summary>
public sealed class NotesFixture : SandboxFixture
{
    /// <summary>Where the app runs inside the sandbox.</summary>
    public const string GuestDir = @"C:\NotesApp";

    /// <summary>Where the host build is mapped (read-only).</summary>
    private const string MappedDir = @"C:\NotesAppBuild";

    // Plain `dotnet test` never boots a sandbox. Set XLTL_E2E=1 to run these.
    public override string? SkipReason => SkipUnlessOptedIn;

    protected override SandboxOptions CreateOptions()
    {
        var options = new SandboxOptions
        {
            // A self-contained app is hundreds of files, and loading them through a mapped folder is slow
            // (10 s for the first window). Copy it to the sandbox's own disk once, so each launch is quick.
            Setup = sandbox => sandbox.RunAsync("robocopy.exe", $"{MappedDir} {GuestDir} /E /NFL /NDL /NJH /NJS"),
        };
        options.MappedFolders.Add(new MappedFolder(Path.Combine(AppContext.BaseDirectory, "NotesApp"), MappedDir));
        return options;
    }
}
