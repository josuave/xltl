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

    /// <summary>An xUnit v3 test class with the recorded steps, built on Xltl.Xunit's <c>SandboxTest</c>.</summary>
    public string Generate(string className, string testName)
    {
        var lines = Lines;
        var sb = new StringBuilder();
        sb.AppendLine("using Xltl;");
        sb.AppendLine("using Xltl.Xunit;");
        sb.AppendLine("using Xunit;");
        sb.AppendLine("using static Xltl.Assertions;");
        sb.AppendLine();
        sb.AppendLine("// Once per test assembly:");
        sb.AppendLine("// [assembly: AssemblyFixture(typeof(SandboxFixture))]");
        sb.AppendLine();
        sb.AppendLine($"public class {Identifier(className, "RecordedTests")}(SandboxFixture fixture) : SandboxTest(fixture)");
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
