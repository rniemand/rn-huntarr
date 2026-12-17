using System.Runtime.CompilerServices;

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
