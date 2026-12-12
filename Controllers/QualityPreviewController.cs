using Gelato.LatAdd;
using Gelato.Services;
using Microsoft.Extensions.DependencyInjection;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Gelato.Controllers;

/// <summary>
/// Administrator previews and a separate opt-in five-title canary.
/// </summary>
[ApiController]
[Route("gelato/lat-add/preview")]
[Authorize(Policy = Policies.RequiresElevation)]
public sealed class QualityPreviewController(ILibraryManager library) : ControllerBase
{
    public sealed record PreviewRequest(QualityLibraries Libraries, Availability[] Available);

    /// <summary>Explicit admin request only. Never accept a manifest URL from the caller.</summary>
    [HttpPost("configured")]
    public async Task<IActionResult> Configured([FromBody] QualityLibraries libraries, CancellationToken ct)
    {
        var config = GelatoPlugin.Instance?.Configuration;
        if (config == null || string.IsNullOrWhiteSpace(config.Url)
            || !Uri.TryCreate(config.GetBaseUrl() + "/availability.json", UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo.Length != 0
            || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            return BadRequest("Configure an HTTPS LAT-ADD manifest first.");

        var client = HttpContext.RequestServices.GetRequiredService<AvailabilityClient>();
        var snapshot = await client.ReadAsync(endpoint, ct).ConfigureAwait(false);
        if (snapshot.Available == null)
            return StatusCode(503, new { snapshot.NextCheck });
        var plan = Preview(new PreviewRequest(libraries, snapshot.Available), ct);
        return plan.Result ?? Ok(new { snapshot.Verified, snapshot.NextCheck, snapshot.Stale, Plan = plan.Value });
    }

    [HttpPost("canary")]
    public async Task<IActionResult> Canary(CancellationToken ct)
    {
        var sync = HttpContext.RequestServices.GetRequiredService<QualitySync>();
        try
        {
            return Ok(new { Message = await sync.RunAsync(true, ct).ConfigureAwait(false) });
        }
        catch (HttpRequestException)
        {
            return StatusCode(503, "Metadata unavailable. Check the preview before retrying.");
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost]
    public ActionResult<QualityPlan> Preview([FromBody] PreviewRequest request, CancellationToken ct)
    {
        try
        {
            if (request.Libraries is null || request.Available is null)
                return BadRequest("Supply the four libraries and availability data.");
            var selection = request.Libraries;
            selection.Validate();
            if (request.Available.Any(a => a is null))
                return BadRequest("Expected a movie or episode for each entry.");

            var inventory = new QualityInventory(library, selection, ct);
            return QualityPlan.Create(selection, request.Available, inventory.Local, inventory.Managed);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
        {
            return BadRequest(ex.Message);
        }
    }
}
