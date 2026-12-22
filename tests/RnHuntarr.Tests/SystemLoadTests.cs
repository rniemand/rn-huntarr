namespace RnHuntarr.Tests;

/// <summary>SYS-01: the /proc parsers behind the load widget.</summary>
public sealed class SystemLoadTests
{
    [Fact]
    public void ParseStat_counts_idle_and_iowait_as_idle_for_the_machine_and_each_core()
    {
        const string stat = "cpu  100 10 50 800 40 0 0 0 0 0\ncpu0 50 5 25 400 20 0 0 0 0 0\ncpu1 30 5 25 420 20 0 0 0 0 0\nintr 1 2\n";
        Assert.Equal([(160L, 1000L), (80L, 500L), (60L, 500L)], SystemLoad.ParseStat(stat));
    }

    [Fact]
    public void ParseMeminfo_uses_available_memory()
    {
        const string meminfo = "MemTotal:       16000 kB\nMemFree:         2000 kB\nMemAvailable:    6000 kB\n";
        Assert.Equal((10000L * 1024, 16000L * 1024), SystemLoad.ParseMeminfo(meminfo));
    }
}
