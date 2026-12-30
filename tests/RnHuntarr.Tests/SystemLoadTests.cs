namespace RnHuntarr.Tests;

/// <summary>SYS-01: the /proc parsers behind the load widget.</summary>
public sealed class SystemLoadTests
{
    [Fact] // a conversion to MKV runs in mkvmerge, which wasn't counted
    public async Task Counts_mkvmerge_as_an_encoder()
    {
        var dir = Directory.CreateTempSubdirectory("rnh-load-");
        var windows = OperatingSystem.IsWindows();
        var exe = Path.Combine(dir.FullName, windows ? "mkvmerge.exe" : "mkvmerge"); // something that just waits, by that name
        File.Copy(windows ? Path.Combine(Environment.SystemDirectory, "PING.EXE") : "/bin/sleep", exe);
        using var load = new SystemLoad(TimeProvider.System);
        load.Read();
        await load.StartAsync(CancellationToken.None);
        using var job = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, windows ? "-n 30 127.0.0.1" : "30") { RedirectStandardOutput = true, UseShellExecute = false })!;
        try
        {
            for (var i = 0; i < 100 && !load.Read().Samples.Any(s => s.EncoderProcesses > 0); i++) await Task.Delay(100);
            Assert.Contains(load.Read().Samples, s => s is { EncoderProcesses: > 0, EncoderMemory: > 0 });
        }
        finally
        {
            job.Kill();
            await job.WaitForExitAsync();
            await load.StopAsync(CancellationToken.None);
            for (var i = 0; ; i++) // Windows holds on to a program for a moment after it ended
                try { dir.Delete(recursive: true); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 50) { await Task.Delay(100); }
        }
    }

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
