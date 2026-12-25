using System.Text;

namespace Xltl.Mcp;

/// <summary>Collects the C# for each step taken in the session, and turns it into an xUnit test.</summary>
internal sealed class TestRecorder
{
    private readonly List<string> _lines = [];
    private readonly Lock _lock = new();

    /// <summary>Steps recorded so far, one statement (or comment) per line.</summary>
    public IReadOnlyList<string> Lines
    {
        get { lock (_lock) return [.. _lines]; }
    }

    /// <summary>Records one statement and returns it.</summary>
    public string Add(string statement)
    {
        lock (_lock) _lines.Add(statement);
        return statement;
    }

    /// <summary>Records a call on a generated locator, commented out with a TODO when the locator is only positional.</summary>
    public string AddCall(GeneratedLocator locator, string call, string what)
    {
        if (locator.Stable) return Add($"await {locator.Code}.{call};");
        return Add($"// TODO: {what} has no unique AutomationId, role or name; xltl found it by position ({locator.Code}).\n// await <locator>.{call};");
    }

    public void Clear()
    {
        lock (_lock) _lines.Clear();
    }

    /// <summary>
    /// An xUnit v3 test class with the recorded steps, built on Xltl.Xunit's <c>SandboxTest</c>.
    /// With <paramref name="fixtureName"/> the class uses that existing fixture. Otherwise the code also registers one
    /// that starts the same sandbox as this session, so the file runs as it is.
    /// </summary>
    public string Generate(string className, string testName, string? fixtureName, SandboxOptions? sandbox)
    {
        var lines = Lines;
        var sb = new StringBuilder();
        sb.AppendLine("using Xltl;");
        sb.AppendLine("using Xltl.Xunit;");
        sb.AppendLine("using Xunit;");
        sb.AppendLine("using static Xltl.Assertions;");
        sb.AppendLine();
        sb.AppendLine("#pragma warning disable xUnit1051 // xltl calls have their own timeouts");
        sb.AppendLine();
        var fixture = string.IsNullOrWhiteSpace(fixtureName) ? AppendFixture(sb, sandbox) : fixtureName.Trim();
        sb.AppendLine($"public class {Identifier(className, "RecordedTests")}({fixture} fixture) : SandboxTest(fixture)");
        sb.AppendLine("{");
        sb.AppendLine("    [Fact]");
        sb.AppendLine($"    public async Task {Identifier(testName, "Recorded_session")}()");
        sb.AppendLine("    {");
        if (lines.Count == 0) sb.AppendLine("        // Nothing recorded yet: launch an app and act on it first.");
        foreach (var line in lines)
            foreach (var part in line.Split('\n'))
                sb.Append("        ").AppendLine(part);
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Registers a fixture for the session's sandbox and returns its name. The stock one will do if nothing was configured.</summary>
    private static string AppendFixture(StringBuilder sb, SandboxOptions? sandbox)
    {
        var custom = sandbox is not null && (sandbox.MappedFolders.Count > 0 || sandbox.MemoryMb is not null || sandbox.VGpu);
        var name = custom ? "RecordedFixture" : "SandboxFixture";
        sb.AppendLine("// One fixture per test project. If yours already has one, remove this one and use that name in the test class.");
        sb.AppendLine($"[assembly: AssemblyFixture(typeof({name}))]");
        sb.AppendLine();
        if (!custom) return name;

        sb.AppendLine($"public sealed class {name} : SandboxFixture");
        sb.AppendLine("{");
        sb.AppendLine("    protected override SandboxOptions CreateOptions()");
        sb.AppendLine("    {");
        sb.AppendLine("        var options = new SandboxOptions();");
        if (sandbox!.MemoryMb is { } memory) sb.AppendLine($"        options.MemoryMb = {memory};");
        if (sandbox.VGpu) sb.AppendLine("        options.VGpu = true;");
        foreach (var f in sandbox.MappedFolders)
            sb.AppendLine($"        options.MappedFolders.Add(new MappedFolder({LocatorGenerator.Lit(f.HostPath)}, {LocatorGenerator.Lit(f.SandboxPath)}{(f.ReadOnly ? "" : ", ReadOnly: false")}));");
        sb.AppendLine("        return options;");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        return name;
    }

    /// <summary>A valid C# identifier from free text: <c>"saves a note"</c> becomes <c>Saves_a_note</c>.</summary>
    internal static string Identifier(string? text, string fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        var sb = new StringBuilder();
        var underscore = false;
        foreach (var c in text.Trim())
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                sb.Append(sb.Length == 0 ? char.ToUpperInvariant(c) : c);
                underscore = false;
            }
            else if (sb.Length > 0 && !underscore)
            {
                sb.Append('_');
                underscore = true;
            }
        }
        var id = sb.ToString().TrimEnd('_');
        if (id.Length == 0) return fallback;
        return char.IsDigit(id[0]) ? "_" + id : id;
    }
}
