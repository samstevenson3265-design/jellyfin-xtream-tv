using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.Playback;

/// <summary>
/// What a stream turned out to contain the last time it was checked.
/// </summary>
public sealed class StreamFormat
{
    /// <summary>
    /// Gets or sets the container, e.g. "mpegts".
    /// </summary>
    public string? Container { get; set; }

    /// <summary>
    /// Gets or sets the overall bitrate, if known.
    /// </summary>
    public int? Bitrate { get; set; }

    /// <summary>
    /// Gets or sets the running time for films and episodes (null for live).
    /// </summary>
    public long? RunTimeTicks { get; set; }

    /// <summary>
    /// Gets or sets the video, audio and subtitle tracks.
    /// </summary>
    public List<MediaStream> MediaStreams { get; set; } = [];

    /// <summary>
    /// Gets or sets when the stream was checked.
    /// </summary>
    public DateTime CheckedUtc { get; set; }
}

/// <summary>
/// Remembers each stream's format on disk, so a channel is only checked once rather than every time it plays.
/// </summary>
public sealed class StreamFormatCache
{
    private static readonly TimeSpan _maxAge = TimeSpan.FromDays(14);
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = false };

    private readonly string _filePath;
    private readonly ILogger _logger;
    private readonly Lock _saveLock = new();
    private ConcurrentDictionary<string, StreamFormat>? _entries;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamFormatCache"/> class.
    /// </summary>
    /// <param name="cacheFolder">The folder to keep the cache file in.</param>
    /// <param name="logger">Logger.</param>
    public StreamFormatCache(string cacheFolder, ILogger logger)
    {
        _filePath = Path.Combine(cacheFolder, "stream-formats.json");
        _logger = logger;
    }

    /// <summary>
    /// Gets a remembered format, if there is a recent one.
    /// </summary>
    /// <param name="key">The stream key, e.g. "live:1234".</param>
    /// <returns>The format, or null.</returns>
    public StreamFormat? Get(string key)
    {
        var entries = Load();
        if (entries.TryGetValue(key, out var format) && DateTime.UtcNow - format.CheckedUtc < _maxAge)
        {
            return format;
        }

        return null;
    }

    /// <summary>
    /// Remembers a stream's format.
    /// </summary>
    /// <param name="key">The stream key.</param>
    /// <param name="format">The format.</param>
    public void Set(string key, StreamFormat format)
    {
        var entries = Load();
        entries[key] = format;
        Save(entries);
    }

    /// <summary>
    /// Forgets a stream's format, so it is checked again next time.
    /// </summary>
    /// <param name="key">The stream key.</param>
    public void Remove(string key)
    {
        var entries = Load();
        if (entries.TryRemove(key, out _))
        {
            Save(entries);
        }
    }

    private ConcurrentDictionary<string, StreamFormat> Load()
    {
        if (_entries is not null)
        {
            return _entries;
        }

        var loaded = new ConcurrentDictionary<string, StreamFormat>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(_filePath))
            {
                var json = File.ReadAllText(_filePath);
                var data = JsonSerializer.Deserialize<Dictionary<string, StreamFormat>>(json, _jsonOptions);
                if (data is not null)
                {
                    foreach (var pair in data)
                    {
                        loaded[pair.Key] = pair.Value;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Xtream TV: couldn't read the stream format cache, starting a fresh one");
        }

        _entries = loaded;
        return loaded;
    }

    private void Save(ConcurrentDictionary<string, StreamFormat> entries)
    {
        lock (_saveLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
                var tempPath = _filePath + ".tmp";
                File.WriteAllText(tempPath, JsonSerializer.Serialize(entries, _jsonOptions));
                File.Move(tempPath, _filePath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Xtream TV: couldn't save the stream format cache");
            }
        }
    }
}
