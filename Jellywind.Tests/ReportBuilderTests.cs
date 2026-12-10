using Xunit;

namespace Jellywind.Tests;

public class ReportBuilderTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static readonly TrackInfo Song = Track("Song", ["Artist A"], 200, ["Rock"]);
    private static readonly TrackInfo Duet = Track("Duet", ["Artist A", "Artist B"], 180, ["Pop", "Rock"]);
    private static readonly TrackInfo Filler = Track("Filler", ["Artist C"], 240, ["Pop"]);

    [Fact]
    public void BreaksPlayTiesByListeningTimeAndCreditsEveryArtist()
    {
        var report = Build(
            [
                At(Song, "2025-03-01T10:00:00Z", 200),
                At(Song, "2025-03-01T11:00:00Z", 200),
                At(Duet, "2025-03-02T10:00:00Z", 180),
                At(Filler, "2025-03-03T10:00:00Z", 240),
            ]);

        Assert.Equal(["Song", "Filler", "Duet"], report.TopTracks.Select(t => t.Name));
        Assert.Equal(2, report.TopTracks[0].Plays);
        Assert.Equal(["Artist A", "Artist C", "Artist B"], report.TopArtists.Select(a => a.Name));
        Assert.Equal(["Rock", "Pop"], report.TopGenres.Select(g => g.Name));
        Assert.Equal(4, report.Totals.Plays);
        Assert.Equal(3, report.Totals.Artists);
        Assert.Equal(14, report.Totals.Minutes);
    }

    [Fact]
    public void RanksSongsByPlaysEvenWhenALongerSongHasMoreMinutes()
    {
        var report = Build(
            [
                At(Duet, "2025-04-01T10:00:00Z", 60),
                At(Duet, "2025-04-01T11:00:00Z", 60),
                At(Filler, "2025-04-02T10:00:00Z", 240),
            ]);

        Assert.Equal(["Duet", "Filler"], report.TopTracks.Select(t => t.Name));
        Assert.Equal(["Artist C", "Artist A", "Artist B"], report.TopArtists.Select(a => a.Name));
    }

    [Fact]
    public void ShortPlaysAreSkipsAndDurationsAreCappedAtTrackLength()
    {
        var report = Build(
            [
                At(Filler, "2025-05-01T10:00:00Z", 5),
                At(Filler, "2025-05-01T10:01:00Z", 0),
                At(Filler, "2025-05-01T10:02:00Z", 240),
                At(Song, "2025-05-01T10:10:00Z", 3600),
            ]);

        var skipped = Assert.Single(report.MostSkipped);
        Assert.Equal(("Filler", 2, 1), (skipped.Name, skipped.Skips, skipped.Plays));
        Assert.Equal(2, report.Totals.Plays);
        Assert.Equal(7, report.Totals.Minutes);
    }

    [Fact]
    public void BucketsUseTheListenersTimeZone()
    {
        // 23:30 UTC on Dec 31 is already Jan 1, 00:30 in Berlin
        var report = Build([At(Song, "2024-12-31T23:30:00Z", 120), At(Song, "2025-01-02T12:00:00Z", 120)]);

        Assert.Equal(4, report.Months[0]);
        Assert.Equal(2, report.Hours[0]);
        Assert.Equal(2, report.Hours[13]);
        Assert.Equal(2, report.Totals.Days);
        Assert.Equal(2, report.Totals.LongestStreak); // Jan 1 + Jan 2 locally; only 1 in UTC
    }

    [Fact]
    public void CountsStreaksAndBusiestDay()
    {
        var report = Build(
            [
                At(Song, "2025-07-01T12:00:00Z", 200),
                At(Song, "2025-07-02T12:00:00Z", 200),
                At(Song, "2025-07-03T12:00:00Z", 200),
                At(Song, "2025-07-03T13:00:00Z", 200),
                At(Song, "2025-07-10T12:00:00Z", 200),
            ]);

        Assert.Equal(3, report.Totals.LongestStreak);
        Assert.Equal(new DateOnly(2025, 7, 3), report.BusiestDay!.Date);
    }

    [Fact]
    public void UnknownItemsCountTowardTotalsButNotRankings()
    {
        var report = Build([At(Song, "2025-02-01T12:00:00Z", 200), new Play(1, "deleted", "?", DateTimeOffset.Parse("2025-02-02T12:00:00Z"), 300, "", "", "")]);

        Assert.Equal(2, report.Totals.Plays);
        Assert.Equal(8, report.Totals.Minutes);

        var stalled = Build([new Play(1, "deleted", "?", DateTimeOffset.Parse("2025-02-02T12:00:00Z"), 86400, "", "", "")]);
        Assert.Equal(20, stalled.Totals.Minutes);
        Assert.Single(report.TopTracks);
    }

    [Fact]
    public void ForgottenFavoritesAreFavoritesNotPlayedThisYear()
    {
        var favorites = new[]
        {
            new Favorite(Song, new DateTime(2025, 3, 1)),
            new Favorite(Filler, new DateTime(2023, 1, 1)),
            new Favorite(Duet, new DateTime(2024, 6, 1)),
        };

        var report = Build([At(Song, "2025-03-01T12:00:00Z", 200)], favorites: favorites);

        Assert.Equal(["Duet", "Filler"], report.ForgottenFavorites.Select(f => f.Name));
    }

    [Fact]
    public void ComparesWithPreviousYearOnlyWhenThereIsData()
    {
        Assert.Null(Build([At(Song, "2025-02-01T12:00:00Z", 200)]).PreviousYear);

        var report = Build([At(Song, "2025-02-01T12:00:00Z", 200)], previous: [At(Duet, "2024-02-01T12:00:00Z", 180)]);

        Assert.Equal(1, report.PreviousYear!.Plays);
        Assert.Equal(2, report.PreviousYear.Artists);
    }

    [Fact]
    public void FindsNewArtistsComebacksAndLoyalArtists()
    {
        var report = Build(
            [At(Song, "2025-02-01T12:00:00Z", 200), At(Duet, "2025-02-02T12:00:00Z", 180), At(Filler, "2025-02-03T12:00:00Z", 240)],
            previous: [At(Song, "2024-02-01T12:00:00Z", 200)],
            older: [Filler]);

        Assert.Equal(1, report.Discovery.NewArtists);
        Assert.Equal("Artist B", Assert.Single(report.Discovery.TopNewArtists).Name);
        Assert.Equal("Artist C", Assert.Single(report.Discovery.Comebacks).Name);
        Assert.Equal(["Artist A"], report.Discovery.Loyal);
    }

    [Fact]
    public void NoDiscoveryWithoutEarlierHistory()
    {
        var report = Build([At(Song, "2025-02-01T12:00:00Z", 200)]);

        Assert.Equal(0, report.Discovery.NewArtists);
        Assert.Empty(report.Discovery.TopNewArtists);
    }

    [Fact]
    public void SkippedOnlyArtistsAreNotNew()
    {
        var report = Build([At(Song, "2025-02-01T12:00:00Z", 200), At(Filler, "2025-02-02T12:00:00Z", 5)], older: [Song]);

        Assert.Equal(0, report.Discovery.NewArtists);
    }

    [Fact]
    public void HighlightsEachMonthAndListsPlaylistTracksInRankOrder()
    {
        var report = Build(
            [
                At(Song, "2025-01-10T12:00:00Z", 200),
                At(Filler, "2025-03-10T12:00:00Z", 240),
                At(Filler, "2025-03-11T12:00:00Z", 240),
                At(Song, "2025-03-12T12:00:00Z", 200),
            ]);

        Assert.Equal(12, report.MonthlyHighlights.Count);
        Assert.Equal("Song", report.MonthlyHighlights[0].TopTrack!.Name);
        Assert.Null(report.MonthlyHighlights[1].TopTrack);
        Assert.Equal(("Filler", "Artist C", 11), (report.MonthlyHighlights[2].TopTrack!.Name, report.MonthlyHighlights[2].TopArtist, report.MonthlyHighlights[2].Minutes));
        Assert.Equal([Filler.Id, Song.Id], report.PlaylistTrackIds);
    }

    [Fact]
    public void RanksClientsByListeningTime()
    {
        var report = Build(
            [
                At(Song, "2025-04-01T12:00:00Z", 200, "Finamp"),
                At(Filler, "2025-04-02T12:00:00Z", 240, "finamp"),
                At(Duet, "2025-04-03T12:00:00Z", 180, "Jellyfin Web"),
                At(Song, "2025-04-04T12:00:00Z", 100, ""),
            ]);

        Assert.Equal([("Finamp", 2, 7), ("Jellyfin Web", 1, 3), ("Unknown app", 1, 2)], report.TopClients.Select(c => (c.Name, c.Plays, c.Minutes)));
    }

    private static Report Build(Play[] plays, Play[]? previous = null, TrackInfo[]? older = null, Favorite[]? favorites = null)
    {
        var tracks = new[] { Song, Duet, Filler }.ToDictionary(t => t.Id.ToString("N"));
        var olderIds = (older ?? []).Select(t => t.Id.ToString("N"));
        return ReportBuilder.Build(2025, "alice", Berlin, plays, previous ?? [], olderIds, id => tracks.GetValueOrDefault(id), favorites ?? []);
    }

    private static TrackInfo Track(string name, string[] artists, double seconds, string[] genres) =>
        new(Guid.NewGuid(), name, artists, Guid.NewGuid(), name + " album", artists[0], genres, seconds);

    private static Play At(TrackInfo track, string utc, long seconds, string client = "client") =>
        new(0, track.Id.ToString("N"), track.Name, DateTimeOffset.Parse(utc), seconds, "device", client, "DirectPlay");
}
