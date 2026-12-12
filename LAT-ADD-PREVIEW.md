# Preview missing LAT-ADD versions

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

After the addon deploys its availability endpoint, an administrator can POST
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

## Limits

- The preview assumes a completed Jellyfin scan. It skips virtual items and .strm links, and does not open files to verify readability. Incorrect or missing provider IDs and differing episode numbering can produce false gaps.
- This build has no automatic writer or hourly trigger for the four libraries. Existing catalog imports use the original routing and can mix qualities. Keep them disabled for a split-library trial.
- The tier filter applies to the new library-specific placeholder paths only. An unknown resolution or conflicting labels are excluded. A controlled playback test with both qualities and a restricted Jellyfin user is required before rollout.

## Isolated validation on Jellyfin 12.4.0

The offline trial used a separate fixture build to seed synthetic entries. The fixture controller is outside the plugin repository. The normal plugin still offers preview only. The trial used two test accounts and four separate library roots. Jellyfin controlled library access.

- A regular-only account saw the regular movie and show. Requests for the 4K movie, its playback information and the 4K show returned HTTP 404. The unrestricted account saw both copies.
- The local episode stayed in place. The scoped episode plan inserted only missing approved slots even with duplicate and extra episodes in the metadata. Repeating the test produced the same identities. A library scan retained all 14 test items.
- Direct-play requests at offsets 0 and 49,000 returned HTTP 206. All 12 sampled ranges matched the expected local 1080p or 2160p fixture bytes across movies, episodes and the two accounts.
- A scan with the initial fetcher defaults generated 19 metadata calls against the mock addon, which returned empty metadata. With remote metadata and image fetchers disabled for the four scratch libraries, the repeated trial generated no metadata calls. This is a synthetic comparison. Keep local metadata readers available and verify actual fetcher settings before using shared production libraries.
- Adding a regular movie file and one regular episode produced exactly two replacement candidates. Their 4K copies were unaffected. The preview did not remove any items.

Live verification of the feed and provider aliases, automatic retirement with watch-state transfer, and hourly scheduling still require validation. A safe production configuration must prevent the generic series extension and catalog jobs from filling unapproved slots.
