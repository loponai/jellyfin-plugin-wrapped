using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Wrapped.Data;

/// <summary>
/// Wrapped's own play history: one JSON object per line in {data}/wrapped/plays.jsonl.
/// It only grows from the day the plugin is installed.
/// </summary>
public sealed class PlayHistoryStore
{
    private readonly object _lock = new();
    private readonly string _path;
    private readonly ILogger<PlayHistoryStore> _logger;
    private List<PlayEvent>? _cache;
    private DateTime _cacheStamp;

    /// <summary>Initializes a new instance of the <see cref="PlayHistoryStore"/> class.</summary>
    /// <param name="paths">Application paths.</param>
    /// <param name="logger">Logger.</param>
    public PlayHistoryStore(IApplicationPaths paths, ILogger<PlayHistoryStore> logger)
    {
        _logger = logger;
        var dir = Path.Combine(paths.DataPath, "wrapped");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "plays.jsonl");
    }

    /// <summary>Gets the path of the history file.</summary>
    public string FilePath => _path;

    /// <summary>Appends one event.</summary>
    /// <param name="ev">The event.</param>
    public void Append(PlayEvent ev)
    {
        var line = JsonSerializer.Serialize(ev) + "\n";
        lock (_lock)
        {
            File.AppendAllText(_path, line, Encoding.UTF8);
            _cache = null;
        }
    }

    /// <summary>Reads every stored event.</summary>
    /// <returns>All events.</returns>
    public IReadOnlyList<PlayEvent> ReadAll()
    {
        lock (_lock)
        {
            if (!File.Exists(_path))
            {
                return Array.Empty<PlayEvent>();
            }

            var stamp = File.GetLastWriteTimeUtc(_path);
            if (_cache is not null && stamp == _cacheStamp)
            {
                return _cache;
            }

            var list = new List<PlayEvent>();
            foreach (var line in File.ReadLines(_path))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    var ev = JsonSerializer.Deserialize<PlayEvent>(line);
                    if (ev is not null && ev.UserId != Guid.Empty)
                    {
                        ev.Source = "recorder";
                        list.Add(ev);
                    }
                }
                catch (JsonException)
                {
                    _logger.LogDebug("Skipping a damaged line in {Path}", _path);
                }
            }

            _cache = list;
            _cacheStamp = stamp;
            return list;
        }
    }

    /// <summary>Reads the events of one calendar year (server local time).</summary>
    /// <param name="year">The year.</param>
    /// <returns>Events in that year.</returns>
    public IReadOnlyList<PlayEvent> ReadYear(int year)
        => ReadAll().Where(e => e.DateUtc.ToLocalTime().Year == year).ToList();
}
