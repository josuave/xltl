namespace Xltl;

/// <summary>
/// The <c>XLTL_E2E=1</c> convention: suites that boot a real sandbox skip unless it is set,
/// so a plain <c>dotnet test</c> never starts one.
/// </summary>
public static class SandboxOptIn
{
    /// <summary>The environment variable name, <c>XLTL_E2E</c>.</summary>
    public const string Variable = "XLTL_E2E";

    /// <summary>True when <c>XLTL_E2E=1</c>.</summary>
    public static bool Enabled => Environment.GetEnvironmentVariable(Variable) == "1";

    /// <summary>Null when opted in, otherwise a skip message.</summary>
    public static string? SkipReason => Enabled ? null : $"Set {Variable}=1 to run sandbox tests.";
}
