using Gelato.LatAdd;
using Gelato.Services;
using Microsoft.Extensions.DependencyInjection;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Gelato.Controllers;

/// <summary>
/// Administrator dry run. Compare a supplied availability snapshot to Jellyfin's database.
/// No addon, filesystem scans, folder creation or library writes.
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

            var local = new HashSet<LibrarySlot>();
            var managed = new HashSet<LibrarySlot>();
            var roots = new HashSet<Guid>();
            var folders = library.GetVirtualFolders();
            foreach (var series in new[] { false, true })
            foreach (var fourK in new[] { false, true })
            {
                ct.ThrowIfCancellationRequested();
                var target = selection.Target(series, fourK);
                var folder = folders.SingleOrDefault(f =>
                    Guid.TryParse(f.ItemId, out var id) && id == target
                );
                if (
                    folder?.CollectionType?.ToString() != (series ? "tvshows" : "movies")
                    || library.GetItemById(target) is not CollectionFolder collection
                )
                    return BadRequest("Select two movie libraries and two show libraries.");
                if (!collection.PhysicalFolderIds.Any())
                    return BadRequest(
                        $"Jellyfin has no indexed folders for {folder.Name}. Check for an empty or unscanned library."
                    );
                if (collection.PhysicalFolderIds.Any(id => !roots.Add(id)))
                    return BadRequest("Selected libraries cannot share a folder.");

                var items = library.GetItemList(new InternalItemsQuery
                {
                    AncestorIds = collection.PhysicalFolderIds.ToArray(),
                    IncludeItemTypes = series
                        ? [BaseItemKind.Series, BaseItemKind.Episode]
                        : [BaseItemKind.Movie],
                    Recursive = true,
                });
                var shows = items.OfType<Series>().ToDictionary(s => s.Id);
                foreach (var video in items.OfType<Video>())
                {
                    ct.ThrowIfCancellationRequested();
                    if (!video.IsPrimaryVersion())
                        continue;
                    var owned = QualityPath.TryRead(video.Path, out var owner, out var tier)
                        && owner == target
                        && tier == fourK;
                    if (
                        !owned
                        && (
                            !video.IsFileProtocol
                            || string.IsNullOrEmpty(video.Path)
                            || video.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)
                        )
                    )
                        continue;

                    var destination = owned ? managed : local;
                    if (video is Movie movie)
                    {
                        foreach (var id in QualityPath.ProviderIds(movie.ProviderIds))
                            destination.Add(new LibrarySlot(target, id));
                    }
                    else if (
                        video is Episode ep
                        && ep.ParentIndexNumber is int season
                        && ep.IndexNumber is int number
                        && number >= 0
                        && shows.TryGetValue(ep.SeriesId, out var show)
                    )
                    {
                        foreach (var id in QualityPath.ProviderIds(show.ProviderIds))
                        {
                            destination.Add(new LibrarySlot(target, id, season, number));
                            // A single file can contain more than one episode.
                            if (ep.IndexNumberEnd is int end && end > number && end - number <= 1000)
                                for (var extra = number; extra < end; extra++)
                                    destination.Add(new LibrarySlot(target, id, season, extra + 1));
                        }
                    }
                }
            }
            return Ok(QualityPlan.Create(selection, request.Available, local, managed));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
        {
            return BadRequest(ex.Message);
        }
    }
}
