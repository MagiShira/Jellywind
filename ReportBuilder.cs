namespace Jellywind;

public record TrackInfo(
    Guid Id,
    string Name,
    IReadOnlyList<string> Artists,
    Guid? AlbumId,
    string? Album,
    string? AlbumArtist,
    IReadOnlyList<string> Genres,
    double RuntimeSeconds);

public record Favorite(TrackInfo Track, DateTime? LastPlayed);

public record Totals(int Plays, int Minutes, int Tracks, int Albums, int Artists, int Days, int LongestStreak);

public record BusiestDay(DateOnly Date, int Minutes);

public record RankedTrack(Guid Id, string Name, string Artist, Guid? AlbumId, int Plays, int Minutes);

public record RankedAlbum(Guid Id, string Name, string Artist, int Plays, int Minutes);

public record RankedArtist(string Name, int Plays, int Minutes);

public record RankedGenre(string Name, int Plays, int Minutes);

public record RankedClient(string Name, int Plays, int Minutes);

public record SkippedTrack(Guid Id, string Name, string Artist, Guid? AlbumId, int Skips, int Plays);

public record FavoriteTrack(Guid Id, string Name, string Artist, Guid? AlbumId);

public record Discovery(int NewArtists, List<RankedArtist> TopNewArtists, List<RankedArtist> Comebacks, List<string> Loyal);

public record MonthHighlight(int Month, int Minutes, RankedTrack? TopTrack, string? TopArtist);

public record Report(
    int Year,
    string UserName,
    Totals Totals,
    BusiestDay? BusiestDay,
    int[] Months,
    int[] Hours,
    List<RankedTrack> TopTracks,
    List<RankedAlbum> TopAlbums,
    List<RankedArtist> TopArtists,
    List<RankedGenre> TopGenres,
    List<SkippedTrack> MostSkipped,
    List<FavoriteTrack> ForgottenFavorites,
    Totals? PreviousYear,
    Discovery Discovery,
    List<MonthHighlight> MonthlyHighlights,
    List<Guid> PlaylistTrackIds,
    List<RankedClient> TopClients);

/// <summary>Turns one user's Playback Reporting rows into a year-in-review report.</summary>
public static class ReportBuilder
{
    private const int TopCount = 10;
    private const int PlaylistCount = 50;
    private const double SkipSeconds = 30;
    private const double MaxUnknownSeconds = 20 * 60;

    public static Report Build(
        int year,
        string userName,
        TimeZoneInfo zone,
        IReadOnlyList<Play> plays,
        IReadOnlyList<Play> previousYearPlays,
        IEnumerable<string> olderItemIds,
        Func<string, TrackInfo?> lookup,
        IEnumerable<Favorite> favorites)
    {
        var cache = new Dictionary<string, TrackInfo?>();
        TrackInfo? Cached(string id)
        {
            if (!cache.TryGetValue(id, out var track))
            {
                track = lookup(id);
                cache[id] = track;
            }

            return track;
        }

        var listens = Resolve(plays, Cached, zone);
        var known = listens.Where(l => l.Track is not null).ToList();
        var previousYear = Resolve(previousYearPlays, Cached, zone);
        var older = olderItemIds.Select(Cached).OfType<TrackInfo>().ToList();

        var monthSeconds = new double[12];
        var hourSeconds = new double[24];
        foreach (var listen in listens)
        {
            monthSeconds[listen.Local.Month - 1] += listen.Seconds;
            hourSeconds[listen.Local.Hour] += listen.Seconds;
        }

        var byDay = listens
            .GroupBy(l => DateOnly.FromDateTime(l.Local))
            .Select(g => new BusiestDay(g.Key, Minutes(g.Sum(l => l.Seconds))))
            .ToList();

        var played = known.Select(l => l.Track!.Id).ToHashSet();

        return new Report(
            year,
            userName,
            TotalsOf(listens),
            byDay.MaxBy(d => d.Minutes),
            monthSeconds.Select(Minutes).ToArray(),
            hourSeconds.Select(Minutes).ToArray(),
            TopTracks(known, TopCount),
            TopAlbums(known),
            TopArtists(known),
            TopGenres(known),
            MostSkipped(known),
            favorites
                .Where(f => !played.Contains(f.Track.Id))
                .OrderByDescending(f => f.LastPlayed ?? DateTime.MinValue)
                .Take(6)
                .Select(f => new FavoriteTrack(f.Track.Id, f.Track.Name, ArtistName(f.Track), f.Track.AlbumId))
                .ToList(),
            previousYear.Count == 0 ? null : TotalsOf(previousYear),
            DiscoveryOf(known, previousYear, older),
            Enumerable.Range(1, 12).Select(month =>
            {
                var inMonth = known.Where(l => l.Local.Month == month).ToList();
                return new MonthHighlight(
                    month,
                    Minutes(listens.Where(l => l.Local.Month == month).Sum(l => l.Seconds)),
                    TopTracks(inMonth, 1).FirstOrDefault(),
                    TopArtists(inMonth, 1).FirstOrDefault()?.Name);
            }).ToList(),
            TopTracks(known, PlaylistCount).Select(t => t.Id).ToList(),
            Rank(
                listens.GroupBy(l => l.Client, StringComparer.OrdinalIgnoreCase),
                g => new RankedClient(g.First().Client, PlayCount(g), Minutes(g.Sum(l => l.Seconds))),
                c => c.Minutes,
                c => c.Plays,
                5));
    }

    private static Discovery DiscoveryOf(List<Listen> known, List<Listen> previousYear, List<TrackInfo> older)
    {
        // with no earlier history every artist would look new
        if (previousYear.Count == 0 && older.Count == 0)
        {
            return new Discovery(0, [], [], []);
        }

        var ranked = TopArtists(known, int.MaxValue).Where(a => a.Plays > 0).ToList();
        var heardLastYear = ArtistSet(previousYear.Where(l => l.Track is not null).Select(l => l.Track!));
        var heardBeforeLastYear = ArtistSet(older);
        var heardBefore = heardLastYear.Union(heardBeforeLastYear, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newArtists = ranked.Where(a => !heardBefore.Contains(a.Name)).ToList();
        var topLastYear = TopArtists(previousYear.Where(l => l.Track is not null).ToList(), TopCount).Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new Discovery(
            newArtists.Count,
            newArtists.Take(5).ToList(),
            ranked.Where(a => heardBeforeLastYear.Contains(a.Name) && !heardLastYear.Contains(a.Name)).Take(3).ToList(),
            ranked.Take(TopCount).Where(a => topLastYear.Contains(a.Name)).Select(a => a.Name).ToList());
    }

    private static HashSet<string> ArtistSet(IEnumerable<TrackInfo> tracks) =>
        tracks.SelectMany(t => t.Artists).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private sealed record Listen(TrackInfo? Track, DateTime Local, double Seconds, bool Skipped, string Client);

    private static List<Listen> Resolve(IReadOnlyList<Play> plays, Func<string, TrackInfo?> lookup, TimeZoneInfo zone)
    {
        return plays.Select(play =>
        {
            var track = lookup(play.ItemId);

            // Playback Reporting over-counts paused or stalled sessions; never credit more than the track's length
            double seconds = Math.Min(Math.Max(0, play.PlayDuration), track is { RuntimeSeconds: > 0 } ? track.RuntimeSeconds : MaxUnknownSeconds);

            var skipped = seconds < SkipSeconds && (track is null || seconds < track.RuntimeSeconds / 2);
            var client = string.IsNullOrWhiteSpace(play.ClientName) ? "Unknown app" : play.ClientName;
            return new Listen(track, TimeZoneInfo.ConvertTime(play.DateCreated, zone).DateTime, seconds, skipped, client);
        }).ToList();
    }

    private static Totals TotalsOf(List<Listen> listens)
    {
        var known = listens.Where(l => l.Track is not null && !l.Skipped).ToList();
        var days = listens.Select(l => DateOnly.FromDateTime(l.Local)).Distinct().Order().ToList();
        return new Totals(
            listens.Count(l => !l.Skipped),
            Minutes(listens.Sum(l => l.Seconds)),
            known.Select(l => l.Track!.Id).Distinct().Count(),
            known.Where(l => l.Track!.AlbumId is not null).Select(l => l.Track!.AlbumId).Distinct().Count(),
            known.SelectMany(l => l.Track!.Artists).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            days.Count,
            LongestStreak(days));
    }

    private static int LongestStreak(List<DateOnly> sortedDays)
    {
        int longest = 0, current = 0;
        DateOnly? previous = null;
        foreach (var day in sortedDays)
        {
            current = previous?.AddDays(1) == day ? current + 1 : 1;
            longest = Math.Max(longest, current);
            previous = day;
        }

        return longest;
    }

    private static List<RankedTrack> TopTracks(List<Listen> known, int count) =>
        Rank(known.GroupBy(l => l.Track!.Id), g =>
        {
            var track = g.First().Track!;
            return new RankedTrack(track.Id, track.Name, ArtistName(track), track.AlbumId, PlayCount(g), Minutes(g.Sum(l => l.Seconds)));
        }, t => t.Plays, t => t.Minutes, count);

    private static List<RankedAlbum> TopAlbums(List<Listen> known) =>
        Rank(known.Where(l => l.Track!.AlbumId is not null).GroupBy(l => l.Track!.AlbumId!.Value), g =>
        {
            var track = g.First().Track!;
            return new RankedAlbum(g.Key, track.Album ?? "Unknown album", track.AlbumArtist ?? ArtistName(track), PlayCount(g), Minutes(g.Sum(l => l.Seconds)));
        }, a => a.Minutes, a => a.Plays);

    private static List<RankedArtist> TopArtists(List<Listen> known, int count = TopCount) =>
        Rank(
            known.SelectMany(l => l.Track!.Artists.Select(a => (Artist: a, Listen: l))).GroupBy(x => x.Artist, StringComparer.OrdinalIgnoreCase),
            g => new RankedArtist(
                g.First().Artist,
                g.Count(x => !x.Listen.Skipped),
                Minutes(g.Sum(x => x.Listen.Seconds))),
            a => a.Minutes,
            a => a.Plays,
            count);

    private static List<RankedGenre> TopGenres(List<Listen> known) =>
        Rank(
            known.SelectMany(l => l.Track!.Genres.Select(genre => (Genre: genre, Listen: l))).GroupBy(x => x.Genre, StringComparer.OrdinalIgnoreCase),
            g => new RankedGenre(g.First().Genre, g.Count(x => !x.Listen.Skipped), Minutes(g.Sum(x => x.Listen.Seconds))),
            genre => genre.Minutes,
            genre => genre.Plays);

    private static List<SkippedTrack> MostSkipped(List<Listen> known) =>
        known.GroupBy(l => l.Track!.Id)
            .Select(g =>
            {
                var track = g.First().Track!;
                return new SkippedTrack(track.Id, track.Name, ArtistName(track), track.AlbumId, g.Count(l => l.Skipped), PlayCount(g));
            })
            .Where(t => t.Skips >= 2)
            .OrderByDescending(t => t.Skips)
            .ThenBy(t => t.Plays)
            .Take(5)
            .ToList();

    private static List<T> Rank<TKey, TSource, T>(IEnumerable<IGrouping<TKey, TSource>> groups, Func<IGrouping<TKey, TSource>, T> project, Func<T, int> primary, Func<T, int> secondary, int count = TopCount) =>
        groups.Select(project).Where(x => primary(x) > 0 || secondary(x) > 0).OrderByDescending(primary).ThenByDescending(secondary).Take(count).ToList();

    private static int PlayCount(IEnumerable<Listen> listens) => listens.Count(l => !l.Skipped);

    private static string ArtistName(TrackInfo track) =>
        track.Artists.Count > 0 ? string.Join(", ", track.Artists) : track.AlbumArtist ?? "Unknown artist";

    private static int Minutes(double seconds) => (int)Math.Round(seconds / 60);
}
