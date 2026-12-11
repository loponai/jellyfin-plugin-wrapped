using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Wrapped.Data;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Wrapped.Stats;

/// <summary>
/// Turns play history into a year in review.
/// Sources, best first: the Playback Reporting database (if installed), Wrapped's own recorder,
/// and for anything not covered by those, Jellyfin's own "played" flags with their last played date.
/// </summary>
public sealed class WrappedStatsService
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(3);

    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IUserDataManager _userData;
    private readonly PlayHistoryStore _store;
    private readonly PlaybackReportingReader _reporting;
    private readonly ILogger<WrappedStatsService> _logger;
    private readonly ConcurrentDictionary<string, (DateTime At, object Value)> _cache = new();

    /// <summary>Initializes a new instance of the <see cref="WrappedStatsService"/> class.</summary>
    /// <param name="library">Library manager.</param>
    /// <param name="users">User manager.</param>
    /// <param name="userData">User data manager.</param>
    /// <param name="store">Wrapped history store.</param>
    /// <param name="reporting">Playback Reporting reader.</param>
    /// <param name="logger">Logger.</param>
    public WrappedStatsService(
        ILibraryManager library,
        IUserManager users,
        IUserDataManager userData,
        PlayHistoryStore store,
        PlaybackReportingReader reporting,
        ILogger<WrappedStatsService> logger)
    {
        _library = library;
        _users = users;
        _userData = userData;
        _store = store;
        _reporting = reporting;
        _logger = logger;
    }

    private static Configuration.PluginConfiguration Config => Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();

    /// <summary>Gets a user by id.</summary>
    /// <param name="id">User id.</param>
    /// <returns>The user or null.</returns>
    public User? GetUser(Guid id) => _users.GetUserById(id);

    /// <summary>Gets the users that count toward server totals: everyone who is not disabled.</summary>
    /// <returns>Users.</returns>
    /// <remarks>Hidden users still count; Jellyfin hides new users from the sign in screen by default.</remarks>
    public IReadOnlyList<User> GetCountedUsers()
        => AllUsers()
            .Where(u => !u.HasPermission(PermissionKind.IsDisabled))
            .ToList();

    /// <summary>Builds the year in review for one user, or for the whole server when <paramref name="userId"/> is null.</summary>
    /// <param name="year">Calendar year (server local time).</param>
    /// <param name="userId">User id, or null for server wide.</param>
    /// <param name="includeUserBreakdown">Whether to list per user totals (admins only).</param>
    /// <returns>The stats.</returns>
    public WrappedStats GetStats(int year, Guid? userId, bool includeUserBreakdown)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"stats|{year}|{userId?.ToString("N") ?? "server"}|{includeUserBreakdown}");
        if (_cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < CacheFor)
        {
            return (WrappedStats)hit.Value;
        }

        IReadOnlyList<User> users = userId is Guid id
            ? (_users.GetUserById(id) is User u ? new[] { u } : Array.Empty<User>())
            : GetCountedUsers();

        var sources = new SortedSet<string>(StringComparer.Ordinal);
        var events = LoadEvents(year, users, sources);
        var stats = Build(year, events, users, includeUserBreakdown);
        stats.Scope = userId is null ? "server" : "user";
        stats.UserId = userId?.ToString("N");
        stats.UserName = userId is null ? null : users.FirstOrDefault()?.Username;
        stats.Sources = sources.ToList();
        stats.Estimated = sources.Contains("userdata");

        _cache[key] = (DateTime.UtcNow, stats);
        return stats;
    }

    /// <summary>Lists the years that have any history for this user (or the server), newest first.</summary>
    /// <param name="userId">User id or null for server wide.</param>
    /// <returns>Years.</returns>
    public List<int> GetYears(Guid? userId)
    {
        var key = "years|" + (userId?.ToString("N") ?? "server");
        if (_cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < CacheFor)
        {
            return (List<int>)hit.Value;
        }

        var years = new SortedSet<int>();
        var ids = userId is Guid id ? new HashSet<Guid> { id } : GetCountedUsers().Select(u => u.Id).ToHashSet();

        foreach (var e in _store.ReadAll())
        {
            if (ids.Contains(e.UserId))
            {
                years.Add(e.DateUtc.ToLocalTime().Year);
            }
        }

        if (Config.UsePlaybackReporting && _reporting.DatabasePath is not null)
        {
            foreach (var e in _reporting.Read(new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Local), DateTime.Now.AddDays(1)))
            {
                if (ids.Contains(e.UserId))
                {
                    years.Add(e.DateUtc.ToLocalTime().Year);
                }
            }
        }

        foreach (var uid in ids)
        {
            var user = _users.GetUserById(uid);
            if (user is null)
            {
                continue;
            }

            foreach (var (_, data) in PlayedItems(user))
            {
                if (data.LastPlayedDate is DateTime d)
                {
                    years.Add(AsUtc(d).ToLocalTime().Year);
                }
            }
        }

        years.Add(DateTime.Now.Year);
        var list = years.Reverse().ToList();
        _cache[key] = (DateTime.UtcNow, list);
        return list;
    }

    private IEnumerable<User> AllUsers()
    {
#if NET10_0_OR_GREATER
        return _users.GetUsers();
#else
        // 10.11.0 has a Users property; later 10.11 releases replaced it with GetUsers().
        // Look up whichever this server has so one build works on every 10.11 release.
        var type = _users.GetType();
        var method = type.GetMethod("GetUsers", Type.EmptyTypes);
        if (method is not null)
        {
            return (IEnumerable<User>)method.Invoke(_users, null)!;
        }

        var prop = type.GetProperty("Users");
        return prop is not null ? (IEnumerable<User>)prop.GetValue(_users)! : Array.Empty<User>();
#endif
    }

    private static DateTime AsUtc(DateTime d) => d.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : d.ToUniversalTime();

    private static string Day(DateTime local) => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static int Minutes(double seconds) => (int)Math.Round(seconds / 60.0);

    private IEnumerable<(BaseItem Item, UserItemData Data)> PlayedItems(User user)
    {
        IReadOnlyList<BaseItem> items;
        try
        {
            items = _library.GetItemList(new InternalItemsQuery(user)
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Episode },
                IsPlayed = true,
                Recursive = true,
                IsVirtualItem = false
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Wrapped could not list played items for {User}", user.Username);
            yield break;
        }

        foreach (var item in items)
        {
            var data = _userData.GetUserData(user, item);
            if (data is not null)
            {
                yield return (item, data);
            }
        }
    }

    private List<PlayEvent> LoadEvents(int year, IReadOnlyList<User> users, ISet<string> sources)
    {
        var ids = users.Select(u => u.Id).ToHashSet();
        var from = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Local);
        var to = from.AddYears(1);

        List<PlayEvent> events = new();
        if (Config.UsePlaybackReporting && _reporting.DatabasePath is not null)
        {
            events = _reporting.Read(from, to).Where(e => ids.Contains(e.UserId)).ToList();
            if (events.Count > 0)
            {
                sources.Add("playbackReporting");
            }
        }

        if (events.Count == 0)
        {
            events = _store.ReadYear(year).Where(e => ids.Contains(e.UserId)).ToList();
            if (events.Count > 0)
            {
                sources.Add("recorder");
            }
        }

        // Fill in from Jellyfin's own played flags: one viewing per title, dated by its last played date,
        // for titles the richer sources above did not see.
        var covered = events.Select(e => (e.UserId, e.ItemId)).ToHashSet();
        foreach (var user in users)
        {
            foreach (var (item, data) in PlayedItems(user))
            {
                if (data.LastPlayedDate is not DateTime d)
                {
                    continue;
                }

                var utc = AsUtc(d);
                if (utc.ToLocalTime().Year != year || covered.Contains((user.Id, item.Id)))
                {
                    continue;
                }

                var runtime = TimeSpan.FromTicks(item.RunTimeTicks ?? 0).TotalSeconds;
                if (runtime < 60)
                {
                    continue;
                }

                var ep = item as Episode;
                events.Add(new PlayEvent
                {
                    UserId = user.Id,
                    ItemId = item.Id,
                    DateUtc = utc,
                    Seconds = runtime,
                    Name = item.Name,
                    Kind = item is Movie ? "Movie" : "Episode",
                    SeriesId = ep?.SeriesId,
                    SeriesName = ep?.SeriesName,
                    Source = "userdata"
                });
                sources.Add("userdata");
            }
        }

        return events;
    }

    private ItemMeta Resolve(PlayEvent e, Dictionary<Guid, ItemMeta> cache)
    {
        if (cache.TryGetValue(e.ItemId, out var known))
        {
            return known;
        }

        BaseItem? item = null;
        try
        {
            item = _library.GetItemById(e.ItemId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Item {Id} could not be loaded", e.ItemId);
        }

        ItemMeta meta;
        if (item is Episode ep)
        {
            var series = ep.SeriesId != Guid.Empty ? _library.GetItemById(ep.SeriesId) : null;
            var genres = series?.Genres is { Length: > 0 } sg ? sg : ep.Genres ?? Array.Empty<string>();
            string? image = series is not null && series.HasImage(ImageType.Primary, 0) ? series.Id.ToString("N")
                : ep.HasImage(ImageType.Primary, 0) ? ep.Id.ToString("N") : null;
            meta = new ItemMeta(
                ep.Name ?? e.Name ?? "Episode",
                false,
                ep.SeriesId != Guid.Empty ? ep.SeriesId.ToString("N") : "name:" + (ep.SeriesName ?? e.SeriesName ?? ep.Name),
                series?.Name ?? ep.SeriesName ?? e.SeriesName ?? "Unknown show",
                genres,
                series?.ProductionYear,
                image,
                EpisodeLabel(ep.ParentIndexNumber, ep.IndexNumber));
        }
        else if (item is not null)
        {
            meta = new ItemMeta(
                item.Name ?? e.Name ?? "Movie",
                true,
                null,
                null,
                item.Genres ?? Array.Empty<string>(),
                item.ProductionYear,
                item.HasImage(ImageType.Primary, 0) ? item.Id.ToString("N") : null,
                null);
        }
        else
        {
            // The item is gone from the library. Keep what the history remembers.
            bool isMovie = !string.Equals(e.Kind, "Episode", StringComparison.OrdinalIgnoreCase);
            string? seriesName = e.SeriesName;
            string name = e.Name ?? (isMovie ? "Movie" : "Episode");
            if (!isMovie && seriesName is null && name.Contains(" - ", StringComparison.Ordinal))
            {
                // Playback Reporting names episodes "Series - s01e02 - Title".
                seriesName = name[..name.IndexOf(" - ", StringComparison.Ordinal)];
            }

            meta = new ItemMeta(
                name,
                isMovie,
                isMovie ? null : (e.SeriesId is Guid sid && sid != Guid.Empty ? sid.ToString("N") : "name:" + (seriesName ?? name)),
                isMovie ? null : seriesName ?? "Unknown show",
                Array.Empty<string>(),
                null,
                null,
                null);
        }

        cache[e.ItemId] = meta;
        return meta;
    }

    private static string? EpisodeLabel(int? season, int? episode)
        => season is null && episode is null ? null
            : string.Create(CultureInfo.InvariantCulture, $"S{season ?? 1}E{episode ?? 0}");

    private WrappedStats Build(int year, List<PlayEvent> events, IReadOnlyList<User> users, bool includeUserBreakdown)
    {
        var meta = new Dictionary<Guid, ItemMeta>();
        var s = new WrappedStats
        {
            Year = year,
            GeneratedAt = DateTime.UtcNow,
        };

        if (events.Count == 0)
        {
            if (includeUserBreakdown)
            {
                s.Users = users.Select(u => new UserTotal { Id = u.Id.ToString("N"), Name = u.Username }).ToList();
            }

            return s;
        }

        events.Sort((a, b) => a.DateUtc.CompareTo(b.DateUtc));
        double total = 0;
        var months = new double[12];
        var weekdays = new double[7];
        var days = new Dictionary<string, (double Seconds, int Plays, List<PlayEvent> Events)>();
        var movies = new Dictionary<Guid, (double Seconds, int Plays)>();
        var shows = new Dictionary<string, (double Seconds, HashSet<Guid> Episodes, ItemMeta Meta)>();
        var genres = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var episodeIds = new HashSet<Guid>();

        foreach (var e in events)
        {
            var m = Resolve(e, meta);
            var local = e.DateUtc.ToLocalTime();
            total += e.Seconds;
            months[local.Month - 1] += e.Seconds;
            weekdays[(int)local.DayOfWeek] += e.Seconds;

            var dayKey = Day(local);
            days.TryGetValue(dayKey, out var day);
            day.Events ??= new List<PlayEvent>();
            day.Events.Add(e);
            days[dayKey] = (day.Seconds + e.Seconds, day.Plays + 1, day.Events);

            if (m.IsMovie)
            {
                movies.TryGetValue(e.ItemId, out var mv);
                movies[e.ItemId] = (mv.Seconds + e.Seconds, mv.Plays + 1);
            }
            else
            {
                episodeIds.Add(e.ItemId);
                var sk = m.ShowKey!;
                if (!shows.TryGetValue(sk, out var sh))
                {
                    sh = (0, new HashSet<Guid>(), m);
                }

                sh.Episodes.Add(e.ItemId);
                shows[sk] = (sh.Seconds + e.Seconds, sh.Episodes, sh.Meta.ImageId is null && m.ImageId is not null ? m : sh.Meta);
            }

            if (m.Genres.Length > 0)
            {
                var share = e.Seconds / m.Genres.Length;
                foreach (var g in m.Genres)
                {
                    genres[g] = genres.GetValueOrDefault(g) + share;
                }
            }
        }

        s.Totals = new Totals
        {
            Minutes = Minutes(total),
            Plays = events.Count,
            Movies = movies.Count,
            Episodes = episodeIds.Count,
            Shows = shows.Count,
            Titles = movies.Count + shows.Count,
            DaysWatched = days.Count,
            Viewers = events.Select(e => e.UserId).Distinct().Count()
        };

        s.TopMovies = movies
            .OrderByDescending(kv => kv.Value.Seconds).ThenByDescending(kv => kv.Value.Plays)
            .Take(5)
            .Select(kv =>
            {
                var m = meta[kv.Key];
                return new TitleStat { Id = kv.Key.ToString("N"), Name = m.Name, Year = m.Year, Minutes = Minutes(kv.Value.Seconds), Plays = kv.Value.Plays, ImageId = m.ImageId };
            }).ToList();

        s.TopShows = shows
            .OrderByDescending(kv => kv.Value.Seconds).ThenByDescending(kv => kv.Value.Episodes.Count)
            .Take(5)
            .Select(kv => new TitleStat
            {
                Id = kv.Key,
                Name = kv.Value.Meta.SeriesName ?? "Unknown show",
                Year = kv.Value.Meta.Year,
                Minutes = Minutes(kv.Value.Seconds),
                Episodes = kv.Value.Episodes.Count,
                ImageId = kv.Value.Meta.ImageId
            }).ToList();

        var genreTotal = genres.Values.Sum();
        s.TopGenres = genres
            .OrderByDescending(kv => kv.Value)
            .Take(5)
            .Select(kv => new GenreStat { Name = kv.Key, Minutes = Minutes(kv.Value), Share = genreTotal > 0 ? Math.Round(kv.Value / genreTotal, 4) : 0 })
            .ToList();

        s.Months = months.Select(Minutes).ToArray();
        s.Weekdays = weekdays.Select(Minutes).ToArray();
        var bm = Array.IndexOf(months, months.Max());
        s.BusiestMonth = new MonthStat { Month = bm + 1, Minutes = Minutes(months[bm]) };

        var binge = days.OrderByDescending(kv => kv.Value.Seconds).ThenBy(kv => kv.Key, StringComparer.Ordinal).First();
        s.BingeDay = new DayStat
        {
            Date = binge.Key,
            Minutes = Minutes(binge.Value.Seconds),
            Plays = binge.Value.Plays,
            Titles = binge.Value.Events
                .GroupBy(e => meta[e.ItemId].IsMovie ? e.ItemId.ToString("N") : meta[e.ItemId].ShowKey!)
                .Select(g =>
                {
                    var m = meta[g.First().ItemId];
                    return new TitleStat
                    {
                        Id = g.Key,
                        Name = m.IsMovie ? m.Name : m.SeriesName ?? m.Name,
                        Minutes = Minutes(g.Sum(x => x.Seconds)),
                        Plays = g.Count(),
                        Episodes = m.IsMovie ? 0 : g.Select(x => x.ItemId).Distinct().Count(),
                        ImageId = m.ImageId
                    };
                })
                .OrderByDescending(t => t.Minutes)
                .Take(3)
                .ToList()
        };

        var sortedDays = days.Keys.Select(k => DateTime.ParseExact(k, "yyyy-MM-dd", CultureInfo.InvariantCulture)).OrderBy(d => d).ToList();
        int best = 1, run = 1;
        DateTime bestStart = sortedDays[0], runStart = sortedDays[0], bestEnd = sortedDays[0];
        for (int i = 1; i < sortedDays.Count; i++)
        {
            if ((sortedDays[i] - sortedDays[i - 1]).TotalDays == 1)
            {
                run++;
            }
            else
            {
                run = 1;
                runStart = sortedDays[i];
            }

            if (run > best)
            {
                best = run;
                bestStart = runStart;
                bestEnd = sortedDays[i];
            }
        }

        s.Totals.LongestStreakDays = best;
        s.Totals.StreakStart = Day(bestStart);
        s.Totals.StreakEnd = Day(bestEnd);

        s.First = Moment(events[0], meta);
        s.Last = Moment(events[^1], meta);

        if (includeUserBreakdown)
        {
            s.Users = users.Select(u =>
            {
                var mine = events.Where(e => e.UserId == u.Id).ToList();
                var top = mine
                    .GroupBy(e => meta[e.ItemId].IsMovie ? e.ItemId.ToString("N") : meta[e.ItemId].ShowKey!)
                    .OrderByDescending(g => g.Sum(x => x.Seconds))
                    .FirstOrDefault();
                var topMeta = top is null ? null : meta[top.First().ItemId];
                return new UserTotal
                {
                    Id = u.Id.ToString("N"),
                    Name = u.Username,
                    Minutes = Minutes(mine.Sum(e => e.Seconds)),
                    Titles = mine.Select(e => meta[e.ItemId].IsMovie ? e.ItemId.ToString("N") : meta[e.ItemId].ShowKey!).Distinct().Count(),
                    TopTitle = topMeta is null ? null : (topMeta.IsMovie ? topMeta.Name : topMeta.SeriesName),
                    TopImageId = topMeta?.ImageId,
                    HasImage = u.ProfileImage is not null
                };
            }).OrderByDescending(t => t.Minutes).ToList();
        }

        return s;
    }

    private static PlayMoment Moment(PlayEvent e, Dictionary<Guid, ItemMeta> meta)
    {
        var m = meta[e.ItemId];
        return new PlayMoment
        {
            Name = m.IsMovie ? m.Name : (m.SeriesName ?? m.Name),
            SeriesName = m.SeriesName,
            EpisodeLabel = m.IsMovie ? null : (m.EpisodeLabel is null ? m.Name : m.EpisodeLabel + " · " + m.Name),
            Kind = m.IsMovie ? "Movie" : "Episode",
            Date = Day(e.DateUtc.ToLocalTime()),
            ImageId = m.ImageId
        };
    }

    private sealed record ItemMeta(
        string Name,
        bool IsMovie,
        string? ShowKey,
        string? SeriesName,
        string[] Genres,
        int? Year,
        string? ImageId,
        string? EpisodeLabel);
}
