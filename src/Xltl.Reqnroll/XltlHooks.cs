using System.Reflection;
using Reqnroll;
using Reqnroll.BoDi;
using Reqnroll.UnitTestProvider;

namespace Xltl.Reqnroll;

/// <summary>Explicit alternative to <see cref="XltlSandboxAttribute"/> for supplying the sandbox.</summary>
public static class XltlReqnroll
{
    internal static Func<Task<WindowsSandbox>>? LaunchOverride { get; private set; }

    /// <summary>
    /// Registers how to start the shared sandbox. Call from a
    /// <c>[BeforeTestRun]</c> hook with any <c>Order</c> below <see cref="XltlHooks.LateOrder"/>
    /// (the default order qualifies), or prefer
    /// <see cref="XltlSandboxAttribute"/> and skip this entirely.
    /// </summary>
    public static void Configure(Func<Task<WindowsSandbox>> launch) => LaunchOverride = launch;
}

/// <summary>
/// Reqnroll hooks that give scenarios the same lifecycle as <c>SandboxTest</c>:
/// one sandbox for the whole run, tracing grouped by Gherkin step, a screenshot and
/// trace zip on failure, and a reset after every scenario.
/// </summary>
/// <remarks>
/// Consumers reference this assembly from <c>reqnroll.json</c> (<c>bindingAssemblies</c>),
/// name their factory with <see cref="XltlSandboxAttribute"/>, and disable test
/// parallelization — there is one sandbox and one app at a time.
/// Tags: <c>@trace</c> forces tracing on for a scenario, <c>@no-trace</c> forces it off;
/// otherwise <see cref="SandboxOptions.Trace"/> decides.
/// </remarks>
[Binding]
public sealed class XltlHooks(IObjectContainer container, ScenarioContext scenario, FeatureContext feature)
{
    /// <summary>
    /// Order of xltl's <c>[BeforeTestRun]</c> and After hooks. Reqnroll runs hooks in ascending
    /// <c>Order</c> for both Before and After, and hooks with equal order run in no defined
    /// order, so this sits well above the default (10000): user hooks at the default order
    /// run first, with the app still alive and the trace still recording.
    /// </summary>
    public const int LateOrder = 1_000_000;

    /// <summary>Order of xltl's per-scenario Before hooks: well below the default, so the
    /// context is registered before user hooks run.</summary>
    public const int EarlyOrder = -1_000_000;

    private static WindowsSandbox? _sandbox;
    private static Exception? _launchError;
    private static string? _skipReason;
    private static readonly HashSet<string> UsedArtifactNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<IDisposable> _stepGroups = new();
    private XltlContext? _context;
    private TraceMode _traceMode;

    internal static WindowsSandbox Sandbox =>
        _sandbox ?? throw (_launchError is not null
            ? new InvalidOperationException($"xltl sandbox failed to launch: {_launchError.Message}", _launchError)
            : new InvalidOperationException(
                "xltl sandbox is not running. Name a factory with [assembly: XltlSandbox(typeof(...))] " +
                "and list \"Xltl.Reqnroll\" in reqnroll.json bindingAssemblies."));

    /// <summary>Starts the shared sandbox before the first scenario.</summary>
    [BeforeTestRun(Order = LateOrder)]
    public static async Task StartSandboxAsync()
    {
        if (_sandbox is not null || _skipReason is not null) return;
        try
        {
            if (XltlReqnroll.LaunchOverride is { } launch)
            {
                _sandbox = await launch();
                return;
            }
            var factory = CreateFactory();
            // An opted-out run (SkipReason set) boots nothing; every scenario skips in BeforeScenario.
            _skipReason = factory.SkipReason;
            if (_skipReason is null) _sandbox = await factory.StartAsync();
        }
        catch (Exception e)
        {
            // Keep the cause so every scenario reports it, not just "not running".
            _launchError = e;
            throw;
        }
    }

    /// <summary>Stops the shared sandbox after the last scenario.</summary>
    [AfterTestRun(Order = LateOrder)]
    public static async Task StopSandboxAsync()
    {
        // Reqnroll.xunit.v3 runs AfterTestRun from its generated assembly fixture's DisposeAsync,
        // which awaits this, so the sandbox is stopped before the test process exits.
        var sandbox = _sandbox;
        _sandbox = null;
        if (sandbox is not null) await sandbox.DisposeAsync();
    }

    /// <summary>Registers <see cref="XltlContext"/> and the sandbox for injection and starts the scenario trace.</summary>
    [BeforeScenario(Order = EarlyOrder)]
    public void BeforeScenario()
    {
        if (_skipReason is not null) container.Resolve<IUnitTestRuntimeProvider>().TestIgnore(_skipReason);
        _context = new XltlContext(Sandbox);
        container.RegisterInstanceAs(_context);
        container.RegisterInstanceAs(Sandbox);
        _traceMode = EffectiveTraceMode(scenario.ScenarioInfo.Tags, Sandbox.Options.Trace);
        if (_traceMode != TraceMode.Off)
            Sandbox.Tracing.Start($"{feature.FeatureInfo.Title}: {scenario.ScenarioInfo.Title}");
    }

    /// <summary>Opens a trace group for the step.</summary>
    [BeforeStep(Order = EarlyOrder)]
    public void BeforeStep()
    {
        if (_context is null) return;
        var step = scenario.StepContext.StepInfo;
        _stepGroups.Push(Sandbox.Tracing.Group($"{step.StepDefinitionType} {step.Text}"));
    }

    /// <summary>Closes the step's trace group.</summary>
    [AfterStep(Order = LateOrder)]
    public void AfterStep()
    {
        if (_stepGroups.TryPop(out var group)) group.Dispose();
    }

    /// <summary>Saves the trace and a failure screenshot, then resets the sandbox.</summary>
    [AfterScenario(Order = LateOrder)]
    public async Task AfterScenarioAsync()
    {
        if (_context is null) return; // Skipped before the sandbox context existed.
        try
        {
            // Undefined/pending steps and binding errors fail the scenario too, sometimes without a TestError.
            var failed = scenario.TestError is not null || scenario.ScenarioExecutionStatus != ScenarioExecutionStatus.OK;
            var name = UniqueArtifactName(ArtifactName(feature.FeatureInfo.Title, scenario.ScenarioInfo.Title, ExampleValues()));
            await SaveTraceAsync(name, failed);
            if (failed)
            {
                // Best effort: a broken agent must not hide the real failure or skip the reset.
                try
                {
                    var png = await Sandbox.ScreenshotAsync();
                    await File.WriteAllBytesAsync(Path.Combine(Sandbox.ArtifactsDirectory, $"{name}.png"), png);
                }
                catch (Exception e)
                {
                    Console.WriteLine($"xltl: failure screenshot not saved: {e.Message}");
                }
            }
        }
        finally
        {
            while (_stepGroups.TryPop(out var group)) group.Dispose();
            if (_context is not null) _context.App = null;
            await Sandbox.ResetAsync();
        }
    }

    private async Task SaveTraceAsync(string name, bool failed)
    {
        var tracing = Sandbox.Tracing;
        if (!tracing.IsRecording) return;
        if (!failed && _traceMode != TraceMode.On)
        {
            tracing.Discard();
            return;
        }
        try
        {
            var error = failed ? scenario.TestError?.Message ?? $"Scenario {scenario.ScenarioExecutionStatus}." : null;
            var path = await tracing.StopAsync(Path.Combine(Sandbox.ArtifactsDirectory, $"{name}.trace.zip"), error);
            Console.WriteLine($"xltl: trace saved to {path}");
        }
        catch (Exception e)
        {
            tracing.Discard();
            Console.WriteLine($"xltl: trace not saved: {e.Message}");
        }
    }

    internal static TraceMode EffectiveTraceMode(IEnumerable<string> tags, TraceMode configured)
    {
        var set = tags.Select(t => t.TrimStart('@')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (set.Contains("no-trace")) return TraceMode.Off;
        if (set.Contains("trace")) return TraceMode.On;
        return configured;
    }

    /// <summary>File-safe "Feature - Scenario" name. Scenario Outline rows share a title, so
    /// their example values are appended to keep artifacts apart.</summary>
    internal static string ArtifactName(string featureTitle, string scenarioTitle, IEnumerable<string>? exampleValues = null)
    {
        var values = exampleValues?.ToList() ?? [];
        var title = values.Count > 0 ? $"{featureTitle} - {scenarioTitle} [{string.Join(", ", values)}]" : $"{featureTitle} - {scenarioTitle}";
        return string.Concat(title.Split(Path.GetInvalidFileNameChars()));
    }

    /// <summary>Appends " (2)", " (3)"... when the same name was already used in this run
    /// (duplicate titles, identical outline rows), so no artifact overwrites another.</summary>
    internal static string UniqueArtifactName(string name)
    {
        lock (UsedArtifactNames)
        {
            var candidate = name;
            for (var i = 2; !UsedArtifactNames.Add(candidate); i++) candidate = $"{name} ({i})";
            return candidate;
        }
    }

    private IEnumerable<string> ExampleValues() =>
        scenario.ScenarioInfo.Arguments?.Values.Cast<object?>().Select(v => v?.ToString() ?? "") ?? [];

    private static IXltlSandboxFactory CreateFactory()
    {
        var attributes = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetCustomAttribute<XltlSandboxAttribute>())
            .OfType<XltlSandboxAttribute>()
            .ToList();
        return attributes switch
        {
            [var only] => (IXltlSandboxFactory)Activator.CreateInstance(only.FactoryType)!,
            [] => throw new InvalidOperationException(
                "No [assembly: XltlSandbox(typeof(...))] attribute found. Add one naming your IXltlSandboxFactory."),
            _ => throw new InvalidOperationException(
                "Multiple XltlSandbox attributes found; exactly one test assembly may own the sandbox."),
        };
    }
}
