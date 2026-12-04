using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.XtreamTv.Guide;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.XtreamTv.Api;

/// <summary>
/// Serves the guide (XMLTV) for Jellyfin's Live TV guide settings to read.
/// </summary>
/// <remarks>
/// Open to Jellyfin's own guide download, which can't sign in. It holds only public TV listings and
/// channel names: never the provider address or login.
/// </remarks>
[ApiController]
[AllowAnonymous]
[Route("XtreamTv")]
public class XtreamTvGuideController : ControllerBase
{
    private readonly GuideFileBuilder _guideFileBuilder;

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamTvGuideController"/> class.
    /// </summary>
    /// <param name="guideFileBuilder">The guide file builder.</param>
    public XtreamTvGuideController(GuideFileBuilder guideFileBuilder)
    {
        _guideFileBuilder = guideFileBuilder;
    }

    /// <summary>
    /// Gets the guide for the line-up's channels.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The XMLTV file.</returns>
    [HttpGet("Guide.xml")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetGuide(CancellationToken cancellationToken)
    {
        var path = await _guideFileBuilder.GetFileAsync(cancellationToken).ConfigureAwait(false);
        if (path is null)
        {
            return NotFound();
        }

        return PhysicalFile(path, "application/xml");
    }
}
