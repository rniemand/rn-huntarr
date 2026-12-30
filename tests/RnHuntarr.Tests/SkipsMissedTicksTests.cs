using Microsoft.Extensions.Time.Testing;

namespace RnHuntarr.Tests;

public sealed class SkipsMissedTicksTests
{
    [Fact]
    public void A_repeating_timer_fires_once_per_advance_and_keeps_its_schedule()
    {
        var clock = new FakeTimeProvider();
        var fired = 0;
        using var timer = new SkipsMissedTicks(clock).CreateTimer(_ => fired++, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        void Advance(double seconds, int expected) { clock.Advance(TimeSpan.FromSeconds(seconds)); Assert.Equal(expected, fired); }

        Advance(9, 0);
        Advance(1, 1);
        Advance(35, 2); // at 45: three ticks passed
        Advance(4, 2);
        Advance(1, 3); // at 50, not 10 s after the last one
        timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Advance(100, 3);
    }
}
