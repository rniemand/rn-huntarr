using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit.Abstractions;

[assembly: TestCollectionOrderer("RnHuntarr.Tests.LargestFirst", "RnHuntarr.Tests")]

namespace RnHuntarr.Tests;

internal static class TestSetup
{
    [ModuleInitializer]
    internal static void Init()
    {
        // Dozens of test classes start an app at once, and app startup blocks pool threads; the pool adds threads slowly.
        ThreadPool.SetMinThreads(Math.Max(256, Environment.ProcessorCount * 8), 256);
        // Nearly every test creates an account and signs in: at the production cost that was ~0.5 s of CPU per test.
        Auth.HashCost = 4;
    }
}

/// <summary>
/// Starts the classes with the most tests first. Classes run side by side but a class's own tests one after another, so a large class
/// that starts late is still going when everything else has finished.
/// </summary>
public sealed class LargestFirst : ITestCollectionOrderer
{
    private const string Prefix = "Test collection for "; // xUnit's name for a class's own collection

    public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> collections) =>
        collections.OrderByDescending(c => c.DisplayName.StartsWith(Prefix, StringComparison.Ordinal) ? Tests(c.DisplayName[Prefix.Length..]) : 0);

    /// <summary>Few tests, but long ones: they walk a fake clock through hours, or wait for a TV.</summary>
    private static readonly string[] Long = [typeof(NotifyRulesTests).FullName!, typeof(NotifyTests).FullName!, typeof(CastVideoTests).FullName!, typeof(CastTests).FullName!];

    private static int Tests(string type) => Long.Contains(type) ? int.MaxValue : typeof(LargestFirst).Assembly.GetType(type)?.GetMethods()
        .Sum(m => m.GetCustomAttribute<FactAttribute>() is null ? 0 : Math.Max(1, m.GetCustomAttributes<InlineDataAttribute>().Count())) ?? 0;
}
