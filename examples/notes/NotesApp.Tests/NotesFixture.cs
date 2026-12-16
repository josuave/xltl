[assembly: AssemblyFixture(typeof(NotesApp.Tests.NotesFixture))]
// One sandbox per machine: run tests one at a time.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace NotesApp.Tests;

/// <summary>One sandbox for the whole assembly, with the published NotesApp mapped in read-only.</summary>
public sealed class NotesFixture : SandboxFixture
{
    public const string GuestDir = @"C:\NotesApp";

    // Plain `dotnet test` never boots a sandbox. Set XLTL_E2E=1 to run these.
    public override string? SkipReason => SkipUnlessOptedIn;

    protected override SandboxOptions CreateOptions()
    {
        var options = new SandboxOptions();
        options.MappedFolders.Add(new MappedFolder(Path.Combine(AppContext.BaseDirectory, "NotesApp"), GuestDir));
        return options;
    }
}
