using System.Net;
using Gelato.LatAdd;
using MediaBrowser.Model.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Gelato.Services;

/// <summary>Independent of catalog imports. Never use /stream for discovery.</summary>
internal sealed class QualitySync(
    AvailabilityClient client,
    MediaBrowser.Common.Configuration.IApplicationPaths paths,
    ILibraryManager library,
    ITaskManager tasks,
    GelatoManager manager,
    ILogger<QualitySync> log
) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _cursor = "";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            if (GelatoPlugin.Instance?.Configuration.LatHourly == true)
            {
                try
                {
                    var pass = QualityCatchUp.Claim(Path.Combine(paths.DataPath, "Gelato"), reason =>
                        log.LogWarning("LAT-ADD catch-up skipped, marker not claimable: {Reason}", reason));
                    do
                    {
                        if (pass is { First: false })
                            await Task.Delay(QualityCatchUp.Rest, stoppingToken);
                        var result = await RunBatchAsync(false, pass, stoppingToken);
                        if (pass is null)
                            log.LogInformation("LAT-ADD hourly sync: {Result}", result);
                        else
                            log.LogInformation("LAT-ADD catch-up: {Result}", result);
                    } while (pass is { More: true });
                    if (pass != null)
                        log.LogInformation("LAT-ADD catch-up ended. Resuming hourly sync.");
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // Our own messages carry no addon URL. Others may include the token, so log their type only.
                    if (ex is ArgumentException or InvalidDataException)
                        log.LogWarning("LAT-ADD sync stopped: {Reason}", ex.Message);
                    else
                        log.LogWarning("LAT-ADD sync stopped ({Failure})", ex.GetType().Name);
                }
            }
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    internal static IEnumerable<IGrouping<(bool Series, string Id), LibrarySlot>> Batch(
        QualityPlan plan, string cursor, int limit)
    {
        return plan.Add.GroupBy(s => (Series: s.Season.HasValue, s.Id))
            .OrderBy(g => string.CompareOrdinal(g.Key.Id, cursor) <= 0)
            .ThenBy(g => g.Key.Id, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Series)
            .Take(limit);
    }

    public Task<string> RunAsync(bool canary, CancellationToken ct) =>
        RunBatchAsync(canary, null, ct);

    private async Task<string> RunBatchAsync(bool canary, QualityCatchUp? pass, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct))
            throw new ArgumentException("A quality import is already running.");
        try
        {
            var plugin = GelatoPlugin.Instance!;
            var cfg = plugin.GetConfig(Guid.Empty);
            var targets = cfg.QualityTargets();
            var source = cfg.Url;
            bool Scanning() => tasks.ScheduledTasks.Any(t =>
                t.ScheduledTask.Key == "RefreshLibrary" && t.State != TaskState.Idle);
            if (Scanning())
                throw new ArgumentException("Wait for the current library scan to finish.");
            if (cfg.LatHourly == canary)
                throw new ArgumentException("Turn off hourly sync before running the canary.");
            if (cfg.ExtendLocalSeriesTrees || cfg.Catalogs.Any(c => c.Enabled) || cfg.PreProbe
                || cfg.ImportPeople || cfg.AddonRequestIntervalMs < 2000 || !cfg.LazyImages)
                throw new ArgumentException("Disable catalog imports, local series extension, pre-probe and people imports. Enable lazy images and set request spacing to at least 2000 ms.");
            if (string.IsNullOrWhiteSpace(cfg.Url)
                || !Uri.TryCreate(cfg.GetBaseUrl() + "/availability.json", UriKind.Absolute, out var endpoint)
                || endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo.Length != 0
                || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
                throw new ArgumentException("Configure an HTTPS LAT-ADD manifest first.");

            pass?.CheckScope(cfg.Url, targets);
            var inventory = new QualityInventory(library, targets, ct);
            var snapshot = await client.ReadAsync(endpoint, ct);
            if (snapshot.Stale || snapshot.Available is null)
                throw new ArgumentException("Availability unavailable. Wait for the next hourly check.");
            var plan = QualityPlan.Create(targets, snapshot.Available, inventory.Local, inventory.Managed);
            if (!canary && (pass == null || pass.First))
            {
                var files = inventory.Files.ToLookup(f => f.Slot, f => f.Video);
                foreach (var group in inventory.Placeholders.GroupBy(p => p.Video.Id))
                {
                    var matches = group.SelectMany(p => files[p.Slot]).DistinctBy(f => f.Id).ToArray();
                    if (matches.Length != 1 || !Current())
                        continue;
                    var file = matches[0];
                    if (file is Episode ep && ep.IndexNumberEnd > ep.IndexNumber)
                        continue;
                    if (group.First().Video is Episode stub && file is Episode local
                        && (stub.ParentIndexNumber != local.ParentIndexNumber || stub.IndexNumber != local.IndexNumber))
                        continue;
                    try
                    {
                        await manager.RetireQualityItem(group.First().Video, file, ct);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        log.LogWarning("Local replacement deferred until the file is readable.");
                    }
                }
            }

            var batch = pass?.Take(plan) ?? Batch(plan, canary ? "" : _cursor, canary ? 5 : 30).ToArray();
            var selected = new QualityPlan(batch.SelectMany(g => g).ToHashSet(), new HashSet<LibrarySlot>());
            var episodes = QualityEpisodes.Group(targets, selected).ToDictionary(t => (t.Library, t.Id));
            var attempted = 0;
            var written = 0;
            foreach (var title in batch)
            {
                ct.ThrowIfCancellationRequested();
                if (!Current())
                    break;
                var (series, id) = title.Key;
                if (id.Contains('/') || id.Contains('?') || id.Contains('#'))
                    continue;
                attempted++;
                if (!canary)
                    _cursor = id;
                var type = series ? StremioMediaType.Series : StremioMediaType.Movie;
                StremioMeta? meta;
                try
                {
                    meta = await cfg.Stremio!.GetMetaAsync(id, type, cancellationToken: ct);
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    continue;
                }
                if (meta is null || meta.Id != id || meta.Type != type)
                    continue;
                foreach (var target in title.Select(s => s.Library).Distinct())
                {
                    ct.ThrowIfCancellationRequested();
                    if (!Current())
                        break;
                    var root = inventory.Roots[target];
                    if (series)
                    {
                        var tree = episodes[(target, id)];
                        if (meta.Videos == null || !tree.SelectMissing(meta.Videos).Any())
                            continue;
                        // Once the local series is scanned it wins over the stand-in we created.
                        if (!QualityShows.TryPick(inventory.Shows
                                .Where(s => s.Library == target && s.Id == id).Select(s => s.Show),
                                out var show))
                            continue;
                        if (show == null)
                            show = await Create(root, meta, tree.SeriesPath, ct) as Series;
                        if (show == null || manager.IsBeingScanned(show)
                            || (!show.IsFileProtocol && show.Path != tree.SeriesPath))
                            continue;
                        await manager.SyncSeriesTreesAsync(cfg, meta, ct, existingSeries: show, planned: tree);
                    }
                    else if (await Create(root, meta, QualityPath.For(targets, new(target, id)), ct) is not Movie)
                        continue;
                    written++;
                }
            }
            if (pass != null && !Current())
                throw new ArgumentException("Scan started or configuration changed.");
            return $"Attempted {attempted} titles. Processed {written} title and library combinations.";

            bool Current() => !Scanning() && plugin.Configuration.Url == source
                && plugin.Configuration.LatHourly == !canary && plugin.Configuration.QualityTargets() == targets;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<BaseItem?> Create(Folder folder, StremioMeta meta, string path, CancellationToken ct)
    {
        var item = manager.IntoBaseItem(meta, path);
        if (item == null || library.GetItemById(item.Id) != null)
            return null;
        item.DateLastRefreshed = DateTime.UtcNow;
        folder.AddChild(item);
        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, ct);
        return item;
    }
}
