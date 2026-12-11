using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Wrapped.Data;

/// <summary>
/// Listens to playback start and stop and writes one <see cref="PlayEvent"/> per finished stretch of playback.
/// Counts how far playback got (stop position minus start position), capped at the runtime.
/// </summary>
public sealed class PlaybackRecorder : IHostedService
{
    private const double MinimumSeconds = 30;

    private readonly ISessionManager _sessionManager;
    private readonly PlayHistoryStore _store;
    private readonly ILogger<PlaybackRecorder> _logger;
    private readonly ConcurrentDictionary<string, Start> _starts = new();

    /// <summary>Initializes a new instance of the <see cref="PlaybackRecorder"/> class.</summary>
    /// <param name="sessionManager">Session manager.</param>
    /// <param name="store">History store.</param>
    /// <param name="logger">Logger.</param>
    public PlaybackRecorder(ISessionManager sessionManager, PlayHistoryStore store, ILogger<PlaybackRecorder> logger)
    {
        _sessionManager = sessionManager;
        _store = store;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStart += OnStart;
        _sessionManager.PlaybackStopped += OnStop;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStart -= OnStart;
        _sessionManager.PlaybackStopped -= OnStop;
        return Task.CompletedTask;
    }

    private static bool IsTracked(BaseItem? item) => item is Movie || item is Episode;

    private static string Key(PlaybackProgressEventArgs e)
        => (e.PlaySessionId ?? string.Empty) + "|" + (e.DeviceId ?? string.Empty) + "|" + (e.Item?.Id.ToString("N") ?? string.Empty);

    private void OnStart(object? sender, PlaybackProgressEventArgs e)
    {
        if (!IsTracked(e.Item))
        {
            return;
        }

        _starts[Key(e)] = new Start(e.PlaybackPositionTicks ?? 0, DateTime.UtcNow);
    }

    private void OnStop(object? sender, PlaybackStopEventArgs e)
    {
        try
        {
            if (Plugin.Instance?.Configuration.RecordPlayback == false || !IsTracked(e.Item) || e.Users is null || e.Users.Count == 0)
            {
                return;
            }

            var item = e.Item!;
            var runtimeTicks = item.RunTimeTicks ?? 0;
            _starts.TryRemove(Key(e), out var start);

            long startTicks = start?.PositionTicks ?? 0;
            long stopTicks = e.PlaybackPositionTicks ?? (e.PlayedToCompletion ? runtimeTicks : 0);
            double seconds = TimeSpan.FromTicks(Math.Max(0, stopTicks - startTicks)).TotalSeconds;

            if (seconds <= 0 && start is not null)
            {
                // No position reported: fall back to the wall clock since start.
                seconds = (DateTime.UtcNow - start.WallClockUtc).TotalSeconds;
            }

            if (runtimeTicks > 0)
            {
                seconds = Math.Min(seconds, TimeSpan.FromTicks(runtimeTicks).TotalSeconds);
            }

            if (seconds < MinimumSeconds)
            {
                return;
            }

            var episode = item as Episode;
            foreach (var user in e.Users)
            {
                _store.Append(new PlayEvent
                {
                    UserId = user.Id,
                    ItemId = item.Id,
                    DateUtc = DateTime.UtcNow,
                    Seconds = Math.Round(seconds),
                    Name = item.Name,
                    Kind = item is Movie ? "Movie" : "Episode",
                    SeriesId = episode?.SeriesId,
                    SeriesName = episode?.SeriesName
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Wrapped could not record a playback stop");
        }
    }

    private sealed record Start(long PositionTicks, DateTime WallClockUtc);
}
