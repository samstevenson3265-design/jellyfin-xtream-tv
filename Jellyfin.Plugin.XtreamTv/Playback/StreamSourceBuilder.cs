using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.Playback;

/// <summary>
/// Builds the playback description Jellyfin needs for a provider stream.
/// </summary>
/// <remarks>
/// IPTV apps are fast because they hand the stream straight to the TV's own player.
/// Jellyfin can do the same (it relays the stream to the TV untouched), but only when it
/// knows the stream's video and audio formats. So the first time a stream plays we check
/// its format with a quick, time-limited probe and remember the answer. After that the
/// stream starts without any checking or converting on the server.
/// </remarks>
public sealed class StreamSourceBuilder
{
    private const int ProbeAnalyzeMs = 1500;
    private const int FallbackAnalyzeMs = 2000;
    private const int RepackageAnalyzeMs = 1500;
    private static readonly TimeSpan _probeTimeout = TimeSpan.FromSeconds(10);

    private readonly IMediaEncoder _mediaEncoder;
    private readonly ILogger _logger;
    private readonly StreamFormatCache _cache;
    private readonly SemaphoreSlim _probeLock = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamSourceBuilder"/> class.
    /// </summary>
    /// <param name="mediaEncoder">Jellyfin's media encoder, used for probing.</param>
    /// <param name="applicationPaths">Jellyfin's paths, for the cache folder.</param>
    /// <param name="logger">Logger.</param>
    public StreamSourceBuilder(IMediaEncoder mediaEncoder, IApplicationPaths applicationPaths, ILogger<StreamSourceBuilder> logger)
    {
        _mediaEncoder = mediaEncoder;
        _logger = logger;
        _cache = new StreamFormatCache(Path.Combine(applicationPaths.CachePath, "xtream-tv"), logger);
    }

    /// <summary>
    /// Builds the media source for a stream, checking its format first if it hasn't been checked before.
    /// </summary>
    /// <param name="cacheKey">A stable key for the stream, e.g. "live:1234".</param>
    /// <param name="url">The provider URL of the stream.</param>
    /// <param name="container">The container from the provider, e.g. "ts" or "mkv".</param>
    /// <param name="isLive">Whether this is a live channel (endless stream).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The media source.</returns>
    public async Task<MediaSourceInfo> BuildAsync(string cacheKey, string url, string container, bool isLive, CancellationToken cancellationToken)
    {
        var source = CreateBaseSource(url, container, isLive);

        var format = _cache.Get(cacheKey) ?? await ProbeAsync(cacheKey, source, isLive, cancellationToken).ConfigureAwait(false);
        if (format is null)
        {
            // We couldn't learn the format: let Jellyfin convert it, but keep its analysis short.
            source.AnalyzeDurationMs = FallbackAnalyzeMs;
            source.MediaStreams =
            [
                new MediaStream { Type = MediaStreamType.Video, Index = -1, IsInterlaced = isLive },
                new MediaStream { Type = MediaStreamType.Audio, Index = -1 },
            ];
            return source;
        }

        ApplyFormat(source, format, container);

        if (isLive && !(Plugin.Instance?.Configuration.LiveDirectPlay ?? false))
        {
            // Some TVs (LG among them) let the sound drift behind the picture when they play a raw
            // provider stream themselves. Turning off direct play makes Jellyfin repackage the stream:
            // same video and audio, no quality loss, but with clean timing the TV keeps in sync.
            // It starts a second or two later.
            source.SupportsDirectPlay = false;
            source.AnalyzeDurationMs = RepackageAnalyzeMs;

            // Jellyfin won't pass interlaced video through untouched (it wants to deinterlace it, which
            // means re-encoding). The TV deinterlaces perfectly well itself, as it does in direct play,
            // so report the picture as progressive for repackaging. This copy of the list is only used
            // for this playback; the remembered format keeps the real value.
            source.MediaStreams = source.MediaStreams
                .Select(m => m.Type == MediaStreamType.Video && m.IsInterlaced ? CloneAsProgressive(m) : m)
                .ToList();
        }

        return source;
    }

    /// <summary>
    /// Forgets what a stream contained, so it is checked again next time it plays.
    /// </summary>
    /// <param name="cacheKey">The stream key.</param>
    public void Forget(string cacheKey) => _cache.Remove(cacheKey);

    private static MediaSourceInfo CreateBaseSource(string url, string container, bool isLive)
    {
        return new MediaSourceInfo
        {
            Name = isLive ? "Live" : "Default",
            Path = url,
            Protocol = MediaProtocol.Http,
            EncoderProtocol = MediaProtocol.Http,
            Container = container,
            IsRemote = true,
            IsInfiniteStream = isLive,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            SupportsTranscoding = true,
            SupportsProbing = false,
            RequiresOpening = false,
            RequiresClosing = false,
            AnalyzeDurationMs = FallbackAnalyzeMs,
        };
    }

    private static void ApplyFormat(MediaSourceInfo source, StreamFormat format, string providerContainer)
    {
        // Like IPTV apps, leave subtitles off unless the stream insists (forced subtitles) or the viewer
        // picks them. Many provider files flag picture-based subtitles as "default", which would make
        // Jellyfin burn them into the picture and convert the whole film.
        foreach (var stream in format.MediaStreams)
        {
            if (stream.Type == MediaStreamType.Subtitle && !stream.IsForced)
            {
                stream.IsDefault = false;
            }
        }

        // Jellyfin only passes video through untouched ("stream copy") when it knows the video bitrate.
        // Provider streams rarely state it, so without an estimate Jellyfin re-encodes everything in
        // software. Fill in a sensible figure from the overall bitrate or the picture size.
        foreach (var stream in format.MediaStreams)
        {
            if (stream.Type == MediaStreamType.Video && (stream.BitRate is null or <= 0))
            {
                stream.BitRate = format.Bitrate is > 0 ? format.Bitrate : EstimateVideoBitrate(stream.Height);
            }
        }

        source.MediaStreams = format.MediaStreams;
        source.Bitrate = format.Bitrate;
        if (!source.IsInfiniteStream)
        {
            source.RunTimeTicks = format.RunTimeTicks;
        }

        // Device profiles use "ts" for MPEG-TS; ffprobe reports "mpegts".
        var container = format.Container ?? providerContainer;
        source.Container = container switch
        {
            "mpegts" => "ts",
            "matroska,webm" => "mkv",
            "mov,mp4,m4a,3gp,3g2,mj2" => "mp4",
            _ => container,
        };

        var audio = format.MediaStreams.FirstOrDefault(s => s.Type == MediaStreamType.Audio);
        source.DefaultAudioStreamIndex = audio?.Index;
    }

    private static int EstimateVideoBitrate(int? height)
    {
        return height switch
        {
            > 1080 => 25_000_000,
            > 720 => 10_000_000,
            > 576 => 6_000_000,
            _ => 3_000_000,
        };
    }

    private static MediaStream CloneAsProgressive(MediaStream original)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(original);
        var copy = System.Text.Json.JsonSerializer.Deserialize<MediaStream>(json) ?? original;
        copy.IsInterlaced = false;
        return copy;
    }

    private async Task<StreamFormat?> ProbeAsync(string cacheKey, MediaSourceInfo source, bool isLive, CancellationToken cancellationToken)
    {
        // One probe at a time, so we never use more than one of the account's connections for checking.
        await _probeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another request may have checked it while we waited.
            var cached = _cache.Get(cacheKey);
            if (cached is not null)
            {
                return cached;
            }

            var probeSource = CreateBaseSource(source.Path, source.Container, isLive);
            probeSource.AnalyzeDurationMs = ProbeAnalyzeMs;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_probeTimeout);

            var stopwatch = Stopwatch.StartNew();
            var info = await _mediaEncoder.GetMediaInfo(
                new MediaInfoRequest
                {
                    MediaSource = probeSource,
                    MediaType = DlnaProfileType.Video,
                    ExtractChapters = false,
                },
                timeout.Token).ConfigureAwait(false);

            var streams = info.MediaStreams?.ToList() ?? [];
            var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
            var audio = streams.FirstOrDefault(s => s.Type == MediaStreamType.Audio);
            if (video is null && audio is null)
            {
                _logger.LogWarning("Xtream TV: checked {Key} but found no video or audio", cacheKey);
                return null;
            }

            var format = new StreamFormat
            {
                Container = info.Container,
                Bitrate = info.Bitrate,
                RunTimeTicks = isLive ? null : info.RunTimeTicks,
                MediaStreams = streams,
                CheckedUtc = DateTime.UtcNow,
            };
            _cache.Set(cacheKey, format);

            _logger.LogInformation(
                "Xtream TV: checked {Key} in {Ms} ms: {Container}, video {Video} {Width}x{Height}, audio {Audio}",
                cacheKey,
                stopwatch.ElapsedMilliseconds,
                info.Container,
                video?.Codec,
                video?.Width,
                video?.Height,
                audio?.Codec);

            return format;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Xtream TV: checking {Key} took too long, playing it with conversion instead", cacheKey);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Xtream TV: couldn't check {Key}, playing it with conversion instead", cacheKey);
            return null;
        }
        finally
        {
            _probeLock.Release();
        }
    }
}
