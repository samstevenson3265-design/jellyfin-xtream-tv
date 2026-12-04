using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;

namespace Jellyfin.Plugin.XtreamTv.LiveTv;

/// <summary>
/// An open Live TV channel. Jellyfin reads the provider stream straight from its address (as with the
/// Xtream Live TV folders), so there is nothing to buffer here: opening is instant.
/// </summary>
public sealed class XtreamTunerStream : ILiveStream
{
    private static readonly HttpClient _httpClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamTunerStream"/> class.
    /// </summary>
    /// <param name="mediaSource">The channel's media source.</param>
    /// <param name="tunerHostId">The tuner's id in Jellyfin's Live TV settings.</param>
    public XtreamTunerStream(MediaSourceInfo mediaSource, string? tunerHostId)
    {
        MediaSource = mediaSource;
        TunerHostId = tunerHostId ?? string.Empty;
        UniqueId = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        ConsumerCount = 1;
        EnableStreamSharing = true;
    }

    /// <inheritdoc />
    public int ConsumerCount { get; set; }

    /// <inheritdoc />
    public string OriginalStreamId { get; set; } = string.Empty;

    /// <inheritdoc />
    public string TunerHostId { get; }

    /// <inheritdoc />
    public bool EnableStreamSharing { get; private set; }

    /// <inheritdoc />
    public MediaSourceInfo MediaSource { get; set; }

    /// <inheritdoc />
    public string UniqueId { get; }

    /// <inheritdoc />
    public Task Open(CancellationToken openCancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task Close()
    {
        EnableStreamSharing = false;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Stream GetStream()
    {
        // Only used if a client asks Jellyfin for the raw stream file; normally ffmpeg reads the address itself.
        return _httpClient.GetStreamAsync(new Uri(MediaSource.Path)).GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
