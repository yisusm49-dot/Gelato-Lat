# LAT-ADD quality libraries

An administrator can compare a supplied availability list with four existing Jellyfin libraries. The preview reads Jellyfin's database. It makes no addon requests, creates no folders, and writes no items. It does not activate an import schedule.

Use an administrator session to obtain the library IDs from `GET /gelato/libraries`. Choose four distinct libraries with separate indexed locations, two of type `movies` and two of type `tvshows`. Check that each chosen library contains the intended quality. The preview treats the administrator's choice as authoritative. Jellyfin manages user access.

Submit JSON to `POST /gelato/lat-add/preview`. This example uses synthetic IDs.

```json
{
  "Libraries": {
    "Movies": "11111111-1111-1111-1111-111111111111",
    "Movies4K": "22222222-2222-2222-2222-222222222222",
    "Series": "33333333-3333-3333-3333-333333333333",
    "Series4K": "44444444-4444-4444-4444-444444444444"
  },
  "Available": [
    {"Id":"tt9000001", "Regular":true, "FourK":true},
    {"Id":"tt9000002", "Season":1, "Episode":1, "Regular":true, "FourK":true},
    {"Id":"tt9000002", "Season":1, "Episode":2, "Regular":true, "FourK":false}
  ]
}
```

Use a consistent external ID per title, such as an IMDb ID, `tmdb:123` or `tvdb:123`. For episodes use the series ID and Jellyfin's season and episode numbers. Include both flags, even when one is false. Never send credentials or playback URLs in the list.

If the regular movie and regular episode 1 are local, `Add` lists the 4K movie, 4K episode 1 and regular episode 2. Duplicate entries for the same ID, library and episode collapse into one. `Replaced` lists candidates where an indexed local file matches a placeholder managed by this feature. No candidate is deleted. Absence from the supplied list alone never retires a placeholder.

## Configured addon preview

With LAT-ADD 0.62.0 or later, an administrator can POST
the four GUIDs (the contents of the Libraries object above) to
`/gelato/lat-add/preview/configured`. This uses only the primary configured
HTTPS addon. It returns the plan, the last verification time, the next
check time and a stale flag. Only use this with LAT-ADD.

The plugin stores a snapshot per endpoint under its data directory. It
reserves an hour before each attempt, including failed requests, and sends
the previous ETag on revalidation. Longer rate limits extend the wait.
A missing endpoint or temporary error returns a stale preview if possible,
otherwise HTTP 503. Authentication refusals discard cached rows. There is
no fallback to individual stream requests. A stale plan is for inspection
only. The next check time is the earliest allowed request, not a timer.

Known IMDb and numeric or string TMDB aliases can suppress duplicate
additions in the matching library. Playback keeps the original addon ID.

## Importing into existing libraries

On the Libraries tab select four distinct destinations and save. Choose only
movie and show libraries with separate, indexed folders. Jellyfin controls
access by library. Do not select Remux. Each library must already contain the
intended quality. Gelato checks provider IDs and episode numbers in that
library rather than inspecting the resolution of local files.

A planned episode may already have a missing-episode entry in Jellyfin.
When exactly one unlocked virtual episode has no path, stream or other
version and belongs to the selected series and season, the importer fills
that entry in place. Its item ID, metadata and watch history stay intact.
A locked or ambiguous entry can still appear in the preview and remain
unfilled. The importer does not delete existing missing-episode entries.

Keep the ordinary catalog imports and local series extension disabled.
Disable pre-probing and people imports, enable lazy images and keep the
minimum request interval at 2,000 ms or higher. Disable addon search if
ordinary search imports should also be excluded. Check Jellyfin's remote
metadata and image fetchers separately, as those can generate extra calls.
For a sync-only setup, deselect Gelato in each target library's metadata
and image fetcher lists for movies, series, seasons and episodes where
offered. Keep the other fetchers and local readers unchanged. This does
not turn off the quality importer's own sequential metadata requests.

1. Leave hourly sync off and preview the saved libraries. No changes are
   made to library items. Check that the proposed counts are plausible.
2. Use the five-title button once for a write trial. This administrator action
   posts to `/gelato/lat-add/preview/canary`. It processes up to five distinct
   movie or series IDs, including matching versions and all eligible episodes.
   Each click can add another batch. It never retires items.
3. Check playback, seeking and access from both restricted and unrestricted
   accounts. Ensure ordinary imports and scans cannot mix the two tiers.
4. Enable hourly sync and save only when ready for automatic writes. The
   worker checks the setting a minute after startup and then one hour after
   each pass. It processes at most 30 titles per pass, sequentially. The
   in-memory cursor cycles past unresolved titles and resets on restart.
   A large initial library can take several days. A 304 permits another
   batch using the saved inventory. Stale or unavailable data blocks writes.
5. Disable hourly sync and save to stop future passes. This does not remove
   previously added items or move items when changing destinations.

Only hourly mode retires matched scoped movie or episode placeholders.
It requires one readable local match and skips multi-episode replacements,
ambiguous files and locked placeholders. It copies newer playback progress,
preserves favorites and the higher play count, and redirects linked references
before removing the placeholder without deleting media files. No automatic
cleanup of empty series containers or migration of legacy imports is included.
Back up the Jellyfin database before enabling writes. A partially completed
batch is not transactional. Preview again after an interruption.

## Limits

- The preview assumes a completed Jellyfin scan. It skips virtual items and .strm links, and does not open files to verify readability. Incorrect or missing provider IDs and differing episode numbering can produce false gaps.
- Existing catalog imports use the original routing and can mix qualities. Keep them disabled for a split-library trial.
- The tier filter applies to the new library-specific placeholder paths only. An unknown resolution or conflicting labels are excluded. A controlled playback test with both qualities and a restricted Jellyfin user is required before rollout.

## Isolated validation on Jellyfin 12.4.0

The offline trial used a separate fixture build to seed synthetic entries. The fixture controller is outside the plugin repository. This earlier test exercised the preview and playback components. The trial used two test accounts and four separate library roots. Jellyfin controlled library access.

- A regular-only account saw the regular movie and show. Requests for the 4K movie, its playback information and the 4K show returned HTTP 404. The unrestricted account saw both copies.
- The local episode stayed in place. The scoped episode plan inserted only missing approved slots even with duplicate and extra episodes in the metadata. Repeating the test produced the same identities. A library scan retained all 14 test items.
- Direct-play requests at offsets 0 and 49,000 returned HTTP 206. All 12 sampled ranges matched the expected local 1080p or 2160p fixture bytes across movies, episodes and the two accounts.
- A scan with the initial fetcher defaults generated 19 metadata calls against the mock addon, which returned empty metadata. With remote metadata and image fetchers disabled for the four scratch libraries, the repeated trial generated no metadata calls. This is a synthetic comparison. Keep local metadata readers available and verify actual fetcher settings before using shared production libraries.
- Adding a regular movie file and one regular episode produced exactly two replacement candidates. Their 4K copies were unaffected. The preview did not remove any items.

## Isolated synchronization trial

A separate Jellyfin 12.4.0 trial used the release build, four scratch libraries
and a local HTTPS mock. The five-title canary made five metadata requests and
added nine missing slots across both qualities. The first scheduled pass
fetched the remaining title and retired two regular placeholders after local
files were indexed. The movie retained its resume point, the episode retained
watched status and both retained favorites and play counts. Their 4K copies
were unaffected. A restricted user saw no 4K items and received HTTP 403 from
both configured preview and canary actions. Across both passes there was
one availability request, six metadata requests and zero stream requests.

The production endpoint was tested separately for availability only. Real
library matching, remote metadata fetcher behavior and playback still require
a controlled trial before general use.


## Missing-episode regression check

On isolated Jellyfin 12.4.0, seed a synthetic missing episode in a local
season, mark it watched and favorite, and include its number in both tiers
of the mock inventory. The configured preview should offer it and the
canary should fill the original row. Verify the same ID, play count and
favorite after a library scan, with the other tier on a distinct ID.
The previous build left the original row virtual. With the fix, disabling
only Gelato as a library metadata and image fetcher reduced additional
mock metadata calls during the scan from three to zero. No live catalog
scan is needed to repeat this comparison.

## One-time catch-up for an enabled hourly sync

After verifying the four existing targets and backing up Jellyfin, create an
empty file named `catch-up.once` in the Gelato data directory beside the
`availability` directory. The scheduled worker renames the marker before
processing anything. The first scheduled check happens one minute after
startup. Without a marker, the hourly and five-title modes are unchanged.

Catch-up walks at most 64 batches of 30 title groups, with a 15-second
pause between batches. Each batch rebuilds the local inventory and uses
the shared hourly availability cache. Only groups missing at the beginning
are candidates. Each group gets one turn even when no usable metadata
exists. The existing request spacing, single worker and cooldown still
apply. Only the first batch does the usual local replacement checks.

A scan, configuration change, stale snapshot, rate limit or error can end
the pass early. Interruptions do not replay it on restart. Regular hourly
sync handles remaining gaps. Check the configured preview for remaining
slots instead of treating attempted titles as successful imports.

## Series replaced by local files

A series that exists only in LAT-ADD is created as a stand-in in the target
library. Once the library's own series with the same provider ID is scanned,
new episodes go to that local series. Each stand-in episode is retired when
its local file is readable. When the stand-in has no episodes left, its empty
Gelato seasons and the series itself are removed, and a favorite series stays
a favorite on the local one. Until then both series can appear side by side.

If `catch-up.once` cannot be renamed, the catch-up is skipped with a
`LAT-ADD catch-up skipped` warning that gives the reason. Hourly sync runs as
usual. Fix the permissions and create the marker again.
