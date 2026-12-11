using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Wrapped.Data;

/// <summary>
/// Reads the Playback Reporting plugin's database when it is installed. Read only; never writes to it.
/// </summary>
public sealed class PlaybackReportingReader
{
    private readonly IApplicationPaths _paths;
    private readonly ILogger<PlaybackReportingReader> _logger;

    /// <summary>Initializes a new instance of the <see cref="PlaybackReportingReader"/> class.</summary>
    /// <param name="paths">Application paths.</param>
    /// <param name="logger">Logger.</param>
    public PlaybackReportingReader(IApplicationPaths paths, ILogger<PlaybackReportingReader> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    /// <summary>Gets the database path if the file exists, otherwise null.</summary>
    public string? DatabasePath
    {
        get
        {
            var p = Path.Combine(_paths.DataPath, "playback_reporting.db");
            return File.Exists(p) ? p : null;
        }
    }

    /// <summary>Reads movie and episode plays between two local dates.</summary>
    /// <param name="fromLocal">Start (inclusive).</param>
    /// <param name="toLocal">End (exclusive).</param>
    /// <returns>Events, or an empty list when the database is missing or unreadable.</returns>
    public IReadOnlyList<PlayEvent> Read(DateTime fromLocal, DateTime toLocal)
    {
        var list = new List<PlayEvent>();
        var path = DatabasePath;
        if (path is null)
        {
            return list;
        }

        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Shared }.ToString();
            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DateCreated, UserId, ItemId, ItemType, ItemName, PlayDuration FROM PlaybackActivity "
                + "WHERE DateCreated >= $from AND DateCreated < $to AND ItemType IN ('Movie','Episode')";
            cmd.Parameters.AddWithValue("$from", fromLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$to", toLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!Guid.TryParse(r.IsDBNull(1) ? null : r.GetString(1), out var userId)
                    || !Guid.TryParse(r.IsDBNull(2) ? null : r.GetString(2), out var itemId))
                {
                    continue;
                }

                var dateText = r.IsDBNull(0) ? null : r.GetValue(0).ToString();
                if (!DateTime.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date))
                {
                    continue;
                }

                var seconds = r.IsDBNull(5) ? 0 : Convert.ToDouble(r.GetValue(5), CultureInfo.InvariantCulture);
                if (seconds < 30)
                {
                    continue;
                }

                list.Add(new PlayEvent
                {
                    UserId = userId,
                    ItemId = itemId,
                    DateUtc = date.ToUniversalTime(),
                    Seconds = seconds,
                    Kind = r.IsDBNull(3) ? null : r.GetString(3),
                    Name = r.IsDBNull(4) ? null : r.GetString(4),
                    Source = "playbackReporting"
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Wrapped could not read the Playback Reporting database at {Path}", path);
        }

        return list;
    }
}
