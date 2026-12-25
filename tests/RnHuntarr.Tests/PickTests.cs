using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Media;

namespace RnHuntarr.Tests;

/// <summary>MEDIA-77</summary>
public sealed class PickTests
{
    private static readonly Guid I = Guid.NewGuid();
    private static HashSet<(Guid, int)> All(int n, params int[] but) => [.. Enumerable.Range(1, n).Where(i => !but.Contains(i)).Select(i => (I, i))];
    private static Picks.Room Room(Picks picks, int titles) => picks.Start("movie", true, Enumerable.Range(1, titles).Select(i => new PickCard("movie", I, i, $"Film {i}", 2000 + i, null, 90, 7, [])))!;

    [Fact]
    public void The_first_title_everybody_who_is_there_likes_wins()
    {
        var clock = new FakeTimeProvider();
        var room = Room(new Picks(clock), 5);
        var anna = room.Join(null, "anna", All(5))!;
        Assert.Null(room.Vote(anna.Member, I, 3, true)!.Match); // alone there is nothing to agree on
        var ben = room.Join(null, "ben", All(5))!;
        Assert.Equal(anna.Titles, ben.Titles); // in the same order
        Assert.Null(room.Vote(ben.Member, I, 1, true)!.Match);
        Assert.Null(room.Vote(anna.Member, I, 1, false)!.Match);
        Assert.Equal(3, room.Vote(ben.Member, I, 3, true)!.Match!.Id);
        Assert.Equal(3, room.Vote(anna.Member, I, 1, true)!.Match!.Id); // too late

        Assert.Null(room.Again(anna.Member, I, 3)!.Match);
        Assert.Null(room.Again(ben.Member, I, 3)!.Match);
        Assert.Equal(4, room.Join(ben.Member, "ben", All(5))!.Titles.Count);
        foreach (var i in new[] { 2, 4, 5 }) { room.Vote(anna.Member, I, i, i == 4); room.Vote(ben.Member, I, i, false); }
        var end = room.Now();
        Assert.All(end.Members, m => Assert.True(m.Done));
        Assert.Equal([1, 1], end.Best.Select(b => b.Yes)); // 1 for ben, 4 for anna

        var cato = room.Join(null, "cato", All(5))!;
        Assert.Empty(cato.State.Best);
        clock.Advance(TimeSpan.FromSeconds(61)); // ben and anna put their phones away
        Assert.Equal("cato", Assert.Single(room.For(cato.Member)!.Members).Name);
        Assert.Null(room.For(Guid.NewGuid()));
    }

    [Fact]
    public void Who_joins_takes_away_what_they_may_not_see_and_keeps_their_answers_on_a_reload()
    {
        var clock = new FakeTimeProvider();
        var picks = new Picks(clock);
        var room = Room(picks, 60);
        var anna = room.Join(null, "anna", All(60))!;
        Assert.Equal(Picks.Titles, anna.Titles.Count);
        var gone = anna.Titles[0].Id;
        room.Vote(anna.Member, I, anna.Titles[1].Id, true);
        var child = room.Join(null, "child", All(60, gone))!;
        Assert.DoesNotContain(child.Titles, c => c.Id == gone);
        Assert.Equal(Picks.Titles, child.Titles.Count); // others take their place
        Assert.NotEqual(anna.State.Cards, room.For(anna.Member)!.Cards); // so anna's page reads them again
        var back = room.Join(anna.Member, "anna", All(60))!;
        Assert.Equal((anna.Member, true, (bool?)null), (back.Member, back.Voted[0], back.Voted[1]));
        Assert.Equal(2, back.State.Members.Count);

        Assert.Single(picks.Open());
        room.Leave(anna.Member);
        room.Leave(child.Member);
        Assert.Empty(picks.Open());
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Null(picks.Find(room.Code));
    }
}
