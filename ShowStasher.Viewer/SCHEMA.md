# ShowStasher — SCHEMA / HANDOVER FILE

> **Purpose:** single source of truth for any human or AI continuing this repo.
> Update this file in the **same commit** as any structural change.
> Last updated: 2026-12-17 · Branch: `feature/netflix-viewer`

## 1. What this repo is

| Project | Role |
|---|---|
| `ShowStasher/` | Original WPF organiser: scans a messy folder, renames/moves files into `Movies/` + `TV Series/` letter folders using TMDb (movies/series) and Jikan (anime). **Do not break it.** |
| `ShowStasher.Viewer/` | **NEW** Netflix-style browser for the organised library on drive `E:` (volume label **"Mr Legend"**). Card grid, detail page (synopsis, cast, trailer, episodes), and trending/recommendations **filtered to titles actually on disk**. |
| `ShowStasher.Tests/` | xUnit tests for the original app (`FilenameParser`, `ApiHttpClient`, `ApiThrottle`, `WatchFolderService`). |

Build/run everything:

```powershell
dotnet build "D:\Projects\Visual Studio\ShowStasher\Code\ShowStasher.sln"
dotnet run --project "D:\Projects\Visual Studio\ShowStasher\Code\ShowStasher.Viewer\ShowStasher.Viewer.csproj"
dotnet test  "D:\Projects\Visual Studio\ShowStasher\Code\ShowStasher.sln"
```

Target framework for all projects: `net8.0-windows10.0.17763.0`, WPF, `PlatformTarget=x86` (matches original).

**Viewer icon & shortcuts:** `ShowStasher.Viewer` embeds `Assets/Images/app.ico`
(`<ApplicationIcon>`; a Viewer-specific variant of the organiser logo — dark navy
tile, striped clapper, blue play-button badge — drawn at 512px and packed as
multi-size 16–256 PNG frames; the organiser's own `top-image 2.ico` small frames
are blurry). `Assets/Images/viewer-logo.png` (256px) is the matching header logo.
`scripts/pin-viewer-taskbar.ps1` builds Release and creates Desktop + Start Menu +
taskbar-pins-folder shortcuts to the stable Release exe path. Windows 11 has no
programmatic "Pin to taskbar" verb for shortcuts: to do the final pin, launch the
Viewer and right-click its taskbar icon → "Pin to taskbar" (one time).

## 2. Library layout the Viewer reads (never writes/moves media files)

Default roots (configurable in Viewer → Settings, persisted in DB `Settings`):

- Movies: `E:\Movies\<Letter>\<Title> (<Year>)\<file>.mkv|mp4|…`
- TV:     `E:\TV Series\<Letter>\<Show>\Season <n>\<nn> - <EpisodeTitle>.mkv|…`

Observed 2026-12-15: ~1,269 movie folders, ~1,105 series folders, ~11,711 episode files,
~1,321 movie files. The Viewer only **enumerates** these folders; playback shells out to the
user's default player (MKV codecs are unreliable in WPF `MediaElement`/browsers).

## 3. Viewer architecture

```
ShowStasher.Viewer/
  App.xaml(.cs)                 StartupUri=MainWindow; dark Netflix resources only
  SCHEMA.md                     copy of this file (keep in sync)
  Models/
    WatchLaterItem.cs           Watch Later entry + key scheme + resolver to titles
    ParsedMediaInfo.cs          verbatim copy of organiser model (parser input/output)
    LibraryTitle.cs             one on-disk title (movie folder or series folder) + metadata
    CastMember.cs               name / character / profile-image URL / TMDb person id
    EpisodeFile.cs              one media file on disk (+ optional TMDb episode title)
    TmdbCandidate.cs            search/trending hit before it is matched to a folder
    TmdbDetail.cs               full TMDb detail (backdrop, genres, trailer, cast, similar…)
    WatchProviderInfo.cs        TMDb /watch/providers region entry (flatrate/free/ads/rent/buy)
    HotFeed.cs                  What's Hot snapshot + section models (cached in ApiCache)
  Helpers/
    FilenameParser.cs           COPIED from ShowStasher/Helpers (namespace changed only)
    TitleNormalizer.cs          NEW: shared NormalizeTitleKey + title variants (extracted
                                from TMDbService/SqliteDbService which duplicated it)
  Services/
    ApiThrottle.cs              COPIED verbatim (sliding-window rate limiter)
    ApiHttpClient.cs            COPIED, adapted: log delegate is Action<string,string>
                                (level text) instead of MainViewModel.AppLogLevel;
                                User-Agent "ShowStasher.Viewer/1.0"
    NetworkState.cs             NEW: cheap interface check + startup TCP probe (false
                                after failed probe for a 45s cooldown); optional
                                isOnline predicate injected into TmdbClient and
                                PosterCacheService so tests can force offline/online
    LibraryScanner.cs           NEW: enumerates roots -> List<LibraryTitle>; per-title
                                episode enumeration on demand (EnumerateEpisodes);
                                detects format hint from folder name, then file names
    ViewerDbService.cs          NEW: shared SQLite DB `ShowStasher.db` (see §4);
                                settings, legacy cache reads, MetadataMatches,
                                folder-exact ViewerMetadataMatches, detail cache,
                                library index, playback history, ApiCache
    TmdbClient.cs               NEW refactor of TMDbService: NO UI prompting. Scores
                                candidates by exact title > year ± > format hint
                                (animated/live-action via TMDb genre_ids) > popularity;
                                near-tied TV candidates are disambiguated by fetching
                                season/episode counts; excludes TMDb ids already owned
                                by a same-name sibling folder. Request circuit breaker
                                (5 consecutive failures -> 20s open) and IsOffline;
                                append_to_response details (videos,credits,similar,
                                recommendations,certification,keywords), trending,
                                discover filters, person combined credits and
                                /watch/providers (ZA region) endpoints; SA age-rating
                                conversion (kept). ParseCandidate also reads backdrop_path.
    PosterCacheService.cs       NEW: physically caches poster/backdrop/profile images
                                under %APPDATA%\ShowStasher\images\ (matched titles:
                                poster_{movie|tv}_{tmdbId}.jpg;
                                backdrop_{movie|tv}_{tmdbId}.jpg; unmatched:
                                poster_key_{IdentityKey}.jpg + backdrop_key_…jpg;
                                legacy key_{LookupKey} files still served read-only;
                                bare TMDb candidates share poster_{mediaType}_{id}.jpg
                                and backdrop_{mediaType}_{id}.jpg). Cached files are
                                served with NO network/URL needed; prefetch API warms
                                all files before the loading screen closes; circuit
                                breaker (6 failures -> 20s open); corrupt files
                                deleted/re-fetched once
    RecommendationService.cs    NEW: trending + for-you rows. RULE: a recommendation is
                                only returned if it resolves to a LibraryTitle on disk
                                (TmdbId first, then title+year+format; type-strict).
                                Same-name/year animated-vs-live-action twins resolve via
                                format; if format cannot separate them the candidate is
                                dropped (never guessed). Also owns cast matching
                                (TMDb person id wins; normalised name fallback for
                                legacy name-only rows), person credits merge, cached
                                watch providers and the 6h cached What's Hot snapshot.
    HotFeedService.cs           NEW: builds the What's Hot snapshot from TMDb trending
                                (week) + popular movie/TV + anime rails (hot, airing,
                                top rated via discover genre 16 + original_language ja)
    PlaybackService.cs          NEW: Process.Start(UseShellExecute) = default player;
                                records playback history
  Behaviors/
    AutoScrollBehavior.cs       NEW: attached behavior for PosterRail ListBoxes; slow
                                Netflix-style drift, ping-pong at edges, pauses on
                                hover/focus/manual input, drives the rail ScrollViewer.
                                Only the topmost visible enabled rail per window/page
                                drifts (re-checked every tick, so dynamic rows and
                                What's Hot tabs pick the right first rail)
  Themes/NetflixDark.xaml       ShowStasher dark palette (see §6) + card/rail templates,
                                TitleBarButton chrome styles, thin-scroll styles;
                                PosterRail sets CanContentScroll=False (pixel scrolling)
  Assets/Images/app.ico         Viewer variant icon (navy tile + play badge), multi-size
  Assets/Images/viewer-logo.png matching header logo (256px PNG)
  MVVM/ViewModels/
    MainViewModel.cs            shell: navigation (Home/Movies/TV/What's Hot/WatchLater/
                                Detail/Person with a back-stack), search, scan+enrich
                                orchestration, status/progress, settings persistence.
                                Startup (loading screen) awaits: scan -> enrichment ->
                                image prefetch -> Home + WatchLater + What's Hot +
                                Browse posters (see §6 Loading screen)
    HomeViewModel.cs            hero + rows (Trending owned / Trending not-owned /
                                Recommended / Recently added / Continue watching /
                                Top rated / genre rails); RefreshAsync populates local
                                rows even offline, skips TMDb calls when offline, and
                                awaits every visible image (rail posters, discovery
                                posters, hero backdrop) before returning
    BrowseViewModel.cs          filter (type/genre/search/rating/decade/language/parental
                                rating/cast/runtime/anime/4K/hide-watched/matched) +
                                search-field scope + paging (96/page)
    DetailViewModel.cs          selected title: backdrop, synopsis, clickable cast
                                (opens Person), trailer key, seasons/episodes,
                                "More like this" (owned only), Where to watch (ZA),
                                Play, Watch Later toggle
    WatchLaterViewModel.cs      Watch Later page (resolved via WatchLaterResolver)
    PersonViewModel.cs          NEW: cast/person page — owned titles featuring the
                                person (local cast matches merged with TMDb credits)
    WhatsHotViewModel.cs        NEW: online What's Hot page — tabs All/Movies/TV
                                Series/Anime, hero + provider line, owned rail, cached
                                snapshot rails; owned hits open Detail, not-owned open
                                candidate preview
  MVVM/Views/
    MainWindow.xaml(.cs)        top bar (logo SEARCH nav incl. What's Hot Settings) +
                                ContentControl + data templates for all pages
    HomeView.xaml               hero banner + horizontal poster rails (auto-scrolling)
    BrowseView.xaml             filter bar + WrapPanel card grid + "Load more"
    DetailView.xaml             backdrop hero, meta, cast row (buttons), where-to-watch
                                block, trailer (default browser), episode list,
                                more-like-this rail (auto-scrolling)
    PersonView.xaml(.cs)        header with profile image/back button + owned title grid
    WhatsHotView.xaml(.cs)      header/tabs + hero backdrop + provider line + rails
    SettingsWindow.xaml(.cs)    Movies/TV roots, TMDb key, Rescan
    MatchPickerWindow.xaml(.cs) manual TMDb match fallback (search -> pick candidate)
  Converters/BoolToVisibilityConverter.cs
```

### Why copies instead of a shared Core library (for the next developer/AI)

`ShowStasher` (organiser) services are coupled to its UI: `TMDbService` prompts through
`IMetadataSelectionService`, logs via nested `MainViewModel.AppLogLevel`, and the DB logger
signature leaks everywhere. Extracting a `ShowStasher.Core` project and rewiring the
organiser is the correct long-term refactor, but it risks breaking a working app.
The Viewer therefore carries **adapted copies** of the pure pieces
(`FilenameParser`, `ApiThrottle`, `ApiHttpClient`) and a decoupled rewrite of the TMDb
layer (`TmdbClient`). If you do the Core extraction later, delete the Viewer's copies and
reference Core from both projects; keep the public surface of `ApiHttpClient`/`ITmdbClient`
stable so ViewModels don't change.

## 4. Database schema — `%APPDATA%\ShowStasher\ShowStasher.db` (SHARED with organiser)

Both apps open the **same** SQLite file so artwork/metadata/TMDb key are shared.
The file was renamed from `Database.db` to `ShowStasher.db` (some security products
block the old sidecar names); on first run each app copies a legacy `Database.db`
(and its `-wal` if present) to the new name when the new file does not exist.
WAL journal mode is enabled by the Viewer, with a rollback-journal (`DELETE`)
fallback if the WAL connection probe fails. All Viewer DDL is `CREATE TABLE IF NOT EXISTS`.

Existing tables (owned by organiser, Viewer reads + reuses, never drops):

```sql
MediaMetadataCache(Id PK, LookupKey, Title, Type, Year, Synopsis, Cast, Rating INT(%) ,
  PG, PosterUrl, Season, Episode, EpisodeTitle, UNIQUE(LookupKey,Type,Season,Episode))
  -- Type stored lower-case 'movie'/'series'; Season/Episode = -1 sentinel when null.
  -- Series rows are per-episode (many rows per show, same poster/synopsis).
History(...)            -- organiser move log. Viewer does not use.
Settings(Key PK, Value) -- TMDbApiKey (shared!), LastSourcePath, LastDestinationPath,
                        -- OfflineMode, templates… Viewer adds its own keys (below).
MetadataMatches(LookupKey, MediaType, ProviderId, Title, Year, UpdatedAt,
  PK(LookupKey,MediaType))  -- user-approved TMDb id per normalised folder title. REUSED.
```

Viewer tables (new):

```sql
DetailCache(TmdbId INT, MediaType TEXT, Json TEXT, FetchedAt TEXT, PK(TmdbId,MediaType))
  -- TmdbDetail serialised with Newtonsoft; TTL 30 days; poster/backdrop URLs inside.
  -- Schema v2 rows also carry OriginalLanguage/OriginCountries/Keywords/VoteCount/
  -- Popularity; v1 rows are refetched in the background (startup may load them
  -- with allowStaleSchema:true so genres/posters paint instantly).
LibraryIndex(FolderPath PK, RootPath, LookupKey, Type, Title, Year, ScannedAt,
  Resolution, FormatHint)
  -- last folder scan; lets the app paint instantly while the fresh scan runs behind
  -- the loading overlay. FormatHint = "animated" | "live-action" | NULL (folder-derived).
ViewerMetadataMatches(FolderPath PK, IdentityKey, LookupKey, MediaType, ProviderId,
  Title, Year, FormatHint, UpdatedAt)
  -- Viewer-owned, folder-exact TMDb match (authoritative). IdentityKey =
  -- lowercase LookupKey | Type | ParsedYear (or "unknown") | FormatHint (or "any"),
  -- built from folder-derived fields only so it separates same-name folders by year
  -- and animated vs live-action. Indexed by IdentityKey; looked up by folder first,
  -- then IdentityKey (survives moving a folder to another root). Shared organiser
  -- MetadataMatches is only written when the folder is alone in its LookupKey+type group.
PlaybackHistory(Id PK, FolderPath, FilePath, PlayedAt)  -- drives "Continue watching"
WatchLater(Key PK, FolderPath, TmdbId, MediaType, Title, Year, Type, PosterUrl, AddedAt)
  -- Key is "path:<folder>" for library titles, "tmdb:<movie|tv>:<id>" for candidates
WatchedHistory(FilePath PK, FolderPath, TmdbId, MediaType, Title, Type, Season, Episode,
  FinishedAt, DurationSeconds, WatchedSeconds)  -- MPC-HC finished-watch records
ApiCache(Key PK, Json TEXT, FetchedAt TEXT)
  -- Viewer API response cache (Newtonsoft JSON, UTC ISO "o" timestamps):
  --   person:{tmdbPersonId}                 combined credits, 7-day TTL
  --   watch:{movie|tv}:{tmdbId}:{REGION}    watch providers, 7-day TTL (REGION default ZA)
  --   hot:feed:v1:za                        What's Hot snapshot, 6-hour TTL
  -- Offline/failure returns any stale cached entry; upsert ON CONFLICT(Key).
```

Viewer `Settings` keys: `ViewerMoviesPath` (default `E:\Movies`),
`ViewerTvPath` (default `E:\TV Series`), `ViewerLastScanUtc`.

**Image cache (physical files, offline-safe):** files live under
`%APPDATA%\ShowStasher\images\` and are NOT blobs in the DB. Naming:
matched title → `poster_{movie|tv}_{tmdbId}.jpg` / `backdrop_{movie|tv}_{tmdbId}.jpg`;
unmatched title → `poster_key_{Sanitize(IdentityKey)}.jpg` / `backdrop_key_…jpg`
(year/format discrimination means same-name unmatched twins no longer collide);
pre-upgrade unmatched files named `poster_key_{Sanitize(LookupKey)}.jpg` are still
served read-only when the new file is missing; cast → `person_{tmdbPersonId}.jpg`;
bare TMDb candidates share `poster_{mediaType}_{id}.jpg` and
`backdrop_{mediaType}_{id}.jpg` (What's Hot cards/hero). `GetPosterImageAsync` /
`GetBackdropImageAsync` / `GetCandidatePosterImageAsync` /
`GetCandidateBackdropImageAsync` check the disk FIRST and decode from disk with
no URL and no network, so cached artwork renders with no internet. Missing/uncached
files show the shared placeholder (`Assets/Images/placeholder.png`). Corrupt cached
files are deleted and re-fetched once when online.

## 5. Matching & enrichment pipeline (important invariants)

1. **Scan** roots → `LibraryTitle` per title folder. Title/year come from the folder name
   run through `FilenameParser.Parse` (movies: `Title (Year)`; series: folder = show name).
   `LookupKey = TitleNormalizer.Normalize(title)` (lowercase, strip `[^\w\s]`).
   `FormatHint` is detected from the **folder name** (`Animated`/`Animation`/`Anime`/
   `Cartoon` → `"animated"`; `Live Action`/`Live-Action` → `"live-action"`; empty =
   unknown), falling back to video file names when the folder has no hint. The hint is
   never overwritten from matched metadata so a folder's identity stays stable.
   `IdentityKey = LookupKey|Type|ParsedYear-or-unknown|FormatHint-or-any`.
2. **Instant paint**: merge (a) `LibraryIndex`, (b) legacy `MediaMetadataCache`
   poster/synopsis/rating/PG/cast for that LookupKey, (c) folder-exact
   `ViewerMetadataMatches` (folder path first, then IdentityKey), (d) shared
   `MetadataMatches` only when `LibraryTitle.CanUseSharedMetadata` allows it (folder is
   unique in its LookupKey+type duplicate group, OR the stored year exactly matches the
   folder year and no same-year twin exists in the group), (e) `DetailCache` by TMDb id.
   This prevents same-name folders (remakes, animated vs live-action) from inheriting
   each other's metadata.
3. **Enrich** (awaited by the loading screen, throttled 25 req/s via `ApiThrottle`,
   concurrency 4): titles without a TmdbId (or missing schema-v2 fields) are auto-matched
   by `TmdbClient.SearchBestAsync`. Score = exact normalised title ≫ year match (±1
   partial, farther is a penalty) ≫ format hint (TMDb `genre_ids` include 16 = Animation
   vs the folder hint) ≫ popularity. Near-tied TV candidates (within 40 score, up to 5)
   are detail-fetched and re-scored by on-disk season count (exact is a strong bonus;
   mismatches modest penalties) and episode-count ratio. Same-name sibling folders (same
   LookupKey+type) match one at a time under a shared semaphore, and each folder excludes
   TMDb ids already claimed by its siblings (never assign the same id to two twins).
   Result is always saved to `ViewerMetadataMatches` (folder-exact), and saved to shared
   `MetadataMatches` only when the folder is the unique owner of its LookupKey+type.
   Full detail goes to `DetailCache`. **Never prompt per title** — ambiguous titles stay
   unmatched with a placeholder and can be fixed manually from the detail page (Match
   picker), which also writes `ViewerMetadataMatches` (and shared `MetadataMatches` only
   when unique). Offline: `NetworkState` probe + `TmdbClient` circuit breaker
   (5 consecutive failures → open 20s, then probe again) and `PosterCacheService`
   circuit breaker (6 failures → open 20s) make startup/enrichment skip network fast
   and serve cached artwork.
4. **Recommendations invariant**: `RecommendationService` intersects every TMDb similar /
   recommendations result with the on-disk index (TmdbId → exact title+year list →
   title variants with year ±1, type-strict) — "Recommended for you" and "More like
   this" only ever contain owned titles. When multiple owned folders share the same
   title+year+type (animated vs live-action), `PickByFormat` uses the candidate's
   `genre_ids` (Animation) against the folder's format hint/genres; if format cannot
   separate them (missing genre info or two same-format twins) the candidate resolves
   to nothing (ambiguous — never guessed the wrong folder). "For you" seeds are now
   top-rated overall **plus** top-rated titles from the
   user's two most frequent primary genres (capped at 10). "More like this" layers
   TMDb recommendations (≤12) → owned **cast-sharing** neighbours across both movies
   and series (TMDb person id wins; distinct known ids never match by name; normalised
   name fallback for legacy name-only rows; most shared cast then rating) → keyword
   neighbours (same media type), excluded self, de-duplicated by folder, capped at 18.
   The Detail cast row is clickable: clicking a person opens the **Person page**
   (`GetOwnedTitlesForPersonAsync`), which merges local top-billed cast matches
   (`GetTitlesFeaturing`, works offline) with TMDb `/person/{id}/combined_credits`
   intersected with the library (owned only), newest first — so owned titles where
   the person was credited lower in the cast are included too. Home also has
   genre-affinity rails ("Because you like X") for the top-3 primary genres with ≥8
   rated titles. Trending is the one exception: `GetTrendingSplitAsync` splits a single
   trending fetch into the owned rail **and** a separate "Trending — not in your
   library" discovery rail (`FilterNotOwned`). Not-owned cards (dimmed, "NOT ON DISK"
   badge) open an ephemeral `LibraryTitle` with `IsOnDisk=false`: full detail fetch
   (backdrop/poster/synopsis/genres/cast/trailer) works, but Play / Open folder /
   Episodes are hidden and an amber "NOT IN YOUR LIBRARY" banner is shown.
5. **What's Hot — explicit online-discovery exception**: the dedicated full-page
   "What's Hot" view is TMDb-powered discovery (trending week, hot anime, airing
   anime, top-rated anime, popular movies, popular TV; anime = Animation genre 16 +
   original language `ja`, merged/deduped by media type+id, popularity-sorted).
   Unlike every owned-only recommendation rail it deliberately shows not-owned hits:
   each hit is resolved against the library via `ResolveCandidates`, badged
   "IN LIBRARY" when owned (opens the local detail page) or opens a metadata-only
   preview when not owned. `HotFeedService` snapshot is cached in `ApiCache`
   (`hot:feed:v1:za`, 6h); offline/failure serves the stale snapshot when present,
   else a clear empty state (never blocks startup). Watch providers for the detail
   page and What's Hot hero come from TMDb `/watch/providers` (JustWatch data,
   region ZA) cached 7 days with stale fallback; the provider line summarises
   Stream/Free/Rent/Buy and links to the JustWatch/TMDb watch page.

## 6. UI notes

- **Loyal to the organiser's dark mode**: `Themes/NetflixDark.xaml` carries the exact
  palette values from `ShowStasher/Themes/DarkTheme.xaml` (`#0F172A` window, `#111827`
  header/cards, `#334155` borders, `#3B82F6` accent, `#172033` inputs, Inter type,
  10px-radius buttons / 12–14px surfaces, thin 8px scrollbars copied from the
  organiser's `MainWindow`). The streaming layout (hero, rails, poster cards) is kept;
  only the skin is ShowStasher's. MainWindow uses the organiser's custom chrome:
  borderless window, 50px header with `top-image.png` icon + min/max/close
  `TitleBarButton`s, 35px footer. No light mode in Viewer (organiser keeps its own).
- **Navigation history**: `MainViewModel` keeps a back-stack of
  `(view, SelectedNav, detail title, person, scroll offset)` entries. Every transition
  (`GoHome/GoMovies/GoTv/GoWhatsHot/GoWatchLater`, search-to-Browse,
  `OpenTitle/OpenCandidate/OpenPerson` — including detail→detail via "More like this",
  detail→Person cast clicks, and Person→owned title) pushes the current entry first;
  the detail/person page's Back button pops it via `GoBackCommand` (falling back to
  Home only when the stack is empty). Home/Browse/WatchLater/What's Hot views restore
  their `ScrollOffset` on `ScrollChanged` (suspended while a restore is pending) and a
  `PendingScrollOffset` set by GoBack — including for Detail titles and Person pages
  via `LoadAsync(restoreOffset:)` — which each view retries on `LayoutUpdated` until
  reachable, since content (posters/episodes) grows asynchronously after load.
  `NavEntry` carries the `CastMember` identity so Back from an owned title opened on
  the Person page restores that same person's page and scroll position.
- **Loading screen**: overlay below the title bar (viewer logo, wordmark, MahApps
  `ProgressRing`, live `StatusText`, `ProgressValue` bar, paths subtitle, and a
  "Minimize to background" button) shown while `MainViewModel.IsLoading`. The header
  stays uncovered so the window can be minimised (or closed/maximised) while it loads;
  startup continues in the background, `TaskbarItemInfo` mirrors progress
  (indeterminate while preparing, percentage during enrichment, cleared when ready),
  and the overlay is collapsed immediately (no fade) if loading finishes while the
  window is minimised, so restoring shows the ready Home. `InitializeAsync` prepares
  EVERYTHING before dismissing it:
  (1) network probe in parallel with last-index paint, (2) fresh scan + cached metadata,
  (3) full online enrichment/match (skipped fast when offline/no API key; circuit
  breakers abort early if the network dies), (4) `PosterCacheService.PrefetchImagesAsync`
  to physically cache every poster + backdrop JPG (stat-only when offline),
  (5) `Home.RefreshAsync()`, `WatchLater.RefreshAsync()` and
  `WhatsHot.RefreshAsync()` run in parallel (Home builds all rails and awaits rail
  posters, discovery candidate posters and the hero backdrop; What's Hot builds from
  the cached/online snapshot and awaits card/hero artwork), then `Browse.Items`
  posters are awaited. Only then is `IsLoading=false` (and the footer shows
  "Ready — …"), so Home appears fully painted and navigation does not wait on art.
  Poster/hero images are loaded from the disk cache on warm starts.
- **Auto-scrolling rails**: `Behaviors/AutoScrollBehavior.cs` attached via
  `beh:AutoScrollBehavior.Enabled="True"` on every Home `PosterRail`, the Detail
  "More like this" rail, and the What's Hot owned/section rails. **Only the first
  (topmost) visible rail on each page auto-scrolls** — the other enabled rails on
  the window stay still, checked dynamically every tick so a newly visible row
  (Continue watching, a What's Hot tab) takes over only when it is actually above
  the rest. A 16ms `DispatcherTimer` drifts that rail's internal
  `ScrollViewer` ~34 px/s while it overflows, pauses when the pointer/focus is over the
  rail (`IsMouseOver`/`IsKeyboardFocusWithin`), after manual click/wheel/key input, at
  both edges (ping-pong: glides back instead of jumping), and when hidden/unloaded.
  `PosterRail` sets `ScrollViewer.CanContentScroll=False` so offsets are fractional
  pixels (rails hold ≤~24 cards). Existing wheel-over-rail page scrolling still works.
- **Same-name disambiguation in UI**: `LibraryTitle.MetaLine` appends `FormatLabel`
  ("Animated" / "Live Action", from explicit folder hint first, else matched TMDb genres;
  empty while unknown), so cards/detail hero show e.g. `2005 • ★ 83% • Animated • TV
  Series` for one twin and `• Live Action •` for the other. Hero/Detail display matched
  year/title per folder; backdrops/posters are keyed per title identity/TMDb id.
- **Poster scaling**: card metrics are application resources (`PosterCardWidth`
  150–300, height = ×1.5, title/meta font sizes) recomputed from window width in
  `MainWindow.OnSizeChanged` (`width/8.5`, clamped) and consumed via
  `DynamicResource` in the card templates — big posters on big TVs, unchanged
  150px layout on laptop widths. Poster decode width is 320px.
- **4K labelling**: `LibraryScanner.DetectResolution` tags file names
  (2160p/4K/UHD → "4K", then 1080p/720p/480p); the best tag per title is stored on
  `LibraryTitle.ResolutionLabel` (persisted in `LibraryIndex.Resolution`, shown in
  `MetaLine`) with a "4K" badge on cards when applicable, and per-episode labels on
  the Detail episode list. Season picker items read "Season N" via an
  `ItemTemplate` (`StringFormat='Season {0}'`) over the raw int list.
- **MPC-HC watch tracking**: `PlaybackTrackerService` polls MPC-HC's localhost web
  interface (`variables.json`, falling back to `variables.html`; parsers in
  `MpcStatusParser` tolerate fork differences in field names/units/state encoding)
  every 2s when `ViewerTrackMpcHc` is on (Settings toggle, default on). A session
  ending at ≥85% watched (or ≤3 min left) records `WatchedHistory`, badges the
  title/episode ("WATCHED ✓" / "STARTED ✓"), feeds the Home "Finished watching"
  rail, honours the Browse "Hide watched" filter, and removes the title from
  Watch Later. Requires MPC-HC's web interface enabled (Options → Player,
  port 13579); silently inert otherwise. Settings shows a live
  `MpcStatusText` connection readout. On finish the file's `PlaybackHistory`
  rows are deleted and Home's Continue Watching excludes finished movies
  (belt-and-braces with the deletion), so a finished title never lingers there;
  unfinished series stay (only complete series leave). Parser fallbacks cover
  MPC-BE-style nested `data` JSON and file paths only present in page markup.
- **Window placement**: first run sizes to 92% of `SystemParameters.WorkArea` centred
  (a fixed 1420×880 at >100% scaling overflows the screen and pushes the caption
  buttons off-edge). Position/size/maximised are persisted (`ViewerWindow*` settings,
  one transaction on close) and restored clamped to the virtual screen. Two gotchas:
  (1) parse placement with `InvariantCulture` — saving invariant but parsing current
  culture silently fails on comma-decimal locales (en-ZA); (2) the header drag handler
  must ignore presses that started on a `ButtonBase`, or it steals caption/nav clicks.
- Browse grid is **paged** (96 cards/page, "Load more") — the library is ~2,400 titles;
  a virtualised WrapPanel over all of them decodes too many posters at once. Genre
  matching aliases TMDb's split vocabulary (`BrowseViewModel.GenreMatches`): movies use
  "Fantasy"/"Science Fiction", series use combined "Sci-Fi & Fantasy" — each matches
  the other direction. `RefreshGenres` reapplies filters after enrichment so newly
  matched titles appear under the active genre without re-touching it. Filters:
  type, genre, minimum rating (50/60/70/80%+), decade (`YearMatches`), original language
  (distinct `LanguageName` values from TMDb `original_language`), sort by Popularity,
  **Anime only** (`LibraryTitle.IsAnime` = Animation genre + Japanese language/origin —
  western animation excluded), **PG rating** (`PgMatches`: Any/A/PG/7/13/16/18/Unrated),
  **Cast** textbox (`CastMatches`, characters/diacritics trimmed via normalised names),
  **Length** (`RuntimeMatches`: Under 90 / 90–119 / 120–179 / 180+ min; movie runtime or
  per-episode length for series), **4K only** (`Has4K`), **Hide watched**, and
  **Matched only**. The header search is scoped by "Search in"
  (`Everything/Title/Cast/Genre/PG rating/Keywords`); `MatchesSearch` in Everything
  searches title, cast, genres, parental rating, keywords, language, resolution tag
  ("4K"/"1080p"…) and exact year, while a scope restricts to that field.
  **Clear** resets every filter including search scope. Enrichment starts right
  after the instant index paint (not after the rescan), refreshes filter options
  every 50 titles, and applies results to the *current* post-scan title objects
  (`CurrentFor` by folder path) so filters fill in live during the first run.
- **Cast/Person page**: the Detail cast row is a horizontal ListBox of buttons
  (`OpenPersonCommand` → `MainViewModel.OpenPerson`). `PersonView` shows a dark header
  with circular profile image/name/subtitle/Back, then a wrapping owned-title grid
  (`PosterCardTemplate`) or an empty-state card. `PersonViewModel.LoadAsync` paints
  local top-billed cast matches immediately (offline-safe) then merges
  `GetOwnedTitlesForPersonAsync` (TMDb combined credits intersected with the library)
  and re-requests posters; searches work for movies AND series and open normal Detail.
- **Where to watch (ZA)**: `DetailView` adds a "Where to watch — South Africa" block
  with the provider summary (`Stream: … • Free: … • Rent: … • Buy: …` from JustWatch
  data via TMDb `/watch/providers`, region `ZA`) and a "JustWatch ↗" button opening
  the TMDb/JustWatch link in the default browser via `PlaybackService.OpenUrl`. When
  TMDb returns a ZA entry but no providers, a fallback sentence points to JustWatch;
  with no entry the block stays hidden. Providers are cached 7 days in `ApiCache` with
  stale fallback; details are reset at the start of every title load.
- **What's Hot page**: header nav button "What's Hot" (active underline) opens the
  dedicated full page (`WhatsHotView`). Header shows title + "ONLINE TRENDS" badge,
  last-updated/offline status, Refresh button and tab chips All / Movies / TV Series /
  Anime. Content: error/empty card (offline with no cached snapshot), a hero with
  backdrop (cached `backdrop_{mediaType}_{id}.jpg`), type/owned/rating badges, meta,
  provider line, synopsis and action button ("Open in your library" vs preview),
  then "Hot in your library" owned rail (resolved against local library) and the
  filtered section rails (Trending this week, Hot anime, Airing anime now, Top rated
  anime, Popular movies right now, Popular TV right now). Tabs filter the cached
  snapshot without refetching; ownership badges recompute on library changes/rescan
  via `NotifyLibraryChanged`. Owned cards use `OpenCard` → `OpenTitle`, not-owned use
  `OpenCandidate` (preview Detail); `WhatsHotViewModel` loads candidate posters and
  hero backdrop through `PosterCacheService`. Only the first visible rail auto-scrolls
  (the owned rail when shown, else the first section); wheel over a rail is
  redirected to the page scroller like Home/Detail; `GoBack` restores scroll offset.
  Refresh (force) refetches TMDb and updates the 6h `ApiCache` snapshot; offline falls
  back to stale cache/empty state.
- Mouse wheel over a horizontal rail (Home/Detail) is redirected to the page
  scroller (`PreviewMouseWheel` in HomeView/DetailView code-behind) — otherwise the
  rail's internal ScrollViewer swallows ticks and the page won't scroll. Rails use
  `ThinHorizontalScrollBar` (organiser-style pill thumb) via `PosterRail` resources and
  auto-scroll slowly when left alone (see Auto-scrolling rails above).
- Poster `BitmapImage` uses `DecodePixelWidth` (320 default for posters, 1280 for the Home hero backdrop, 780 for detail backdrops, 92 for cast profiles), `CacheOption=OnLoad`, loaded from the
  local image cache; downloads happen only for displayed cards on a dedicated,
  unthrottled image HTTP client (the TMDb API throttle must not gate image CDN calls).
  `LibraryTitle.PosterLoadedUrl` tracks the URL the current bitmap was decoded from:
  a failed download shows the shared placeholder WITHOUT marking the URL loaded, so
  the next request (page rebuild, enrichment finishing, navigating back) retries;
  a cached file that fails to decode is deleted and re-fetched once. The placeholder
  is a single shared frozen bitmap — never decode a copy per title.
- **Crash hardening:** `App` installs Dispatcher/AppDomain/UnobservedTask handlers that
  log to `%APPDATA%\ShowStasher\viewer-errors.log` (and mark handled) so background
  faults don't kill the app; check that log first when a user reports a crash.
  Known gotcha that led here: binding `WebView2.Source` threw
  `NotImplementedException` mid-layout when WPF pushed null into it on unload (the
  old "random crash when leaving a detail page"). Trailers now open directly in the
  user's default browser via `PlaybackService.OpenUrl` (shell association, e.g.
  Brave) and the WebView2 dependency has been removed entirely.
- Play = `ProcessStartInfo(UseShellExecute=true)` on the media file (default player/VLC).

## 7. Conventions for whoever continues

- MVVM with `CommunityToolkit.Mvvm` (`[ObservableProperty]`, `[RelayCommand]`), as organiser.
- JSON via Newtonsoft `JObject` for TMDb (matches existing service style).
- Log through `Action<string,string>` delegate injected into services (level text:
  INFO/WARN/ERROR). No service may reference ViewModels or `Application.Current` except
  dispatcher marshaling in ViewModels.
- Any new table/Settings key/service → update §3–§5 of this file in the same commit.
- Commit on `feature/netflix-viewer`; do not commit `bin/`, `obj/`, `*.db`, or the
  `%APPDATA%` image cache (already gitignored patterns cover bin/obj/*.db).

## 8. Status

- [x] Explored organiser code + `E:` ("Mr Legend") library + shared DB cache (1,559 rows,
      138 distinct titles, TMDb key present).
- [x] Viewer project scaffold, schema, scanner, DB, TMDb client, recommendations (§5 rule).
- [x] Home / Browse / Detail / Settings / Match-picker UI, WebView2 trailer, playback.
- [x] `ShowStasher.Viewer.Tests` (xUnit): TitleNormalizer, LibraryScanner temp-tree scan,
      RecommendationService owned-only filter (incl. movie-vs-series type strictness) and
      not-owned filter, SA rating conversion. Full suite: 89 tests pass (59 + 30).
- [x] Smoke-tested against the real `E:` library: scan found 1,178 movies + 335 series,
      hero/rails render, TMDb auto-matching persists to `MetadataMatches`/`DetailCache`.
- [x] Re-skinned to the organiser's dark theme (§6) and added Home's "Trending — not in
      your library" rail (`GetTrendingSplitAsync`); verified live: of 40 trending titles,
      4 owned / 35 not-owned, and a not-owned card opens a metadata-only detail page
      (e.g. *Avengers: Doomsday* — banner shown, Play/Open-folder/episodes hidden).
- [x] App icon embedded (Viewer-specific navy/play-badge variant, crisp multi-size
      `app.ico`, also used as the header logo) and Desktop/Start/taskbar
      shortcuts created by `scripts/pin-viewer-taskbar.ps1`; verified the Release exe
      launches from the shortcut with the correct icon (shell-icon extraction at
      16px/32px). Win11 taskbar pin itself needs the one-time right-click on the
      running app's taskbar icon (no programmatic verb exists).
- [x] Fixed finished titles lingering in Continue Watching (history rows deleted
      on finish + refresh-time exclusion; Settings now shows live MPC connection
      status). Verified with an HTML-format fake MPC server: finish recorded,
      PlaybackHistory row removed, card moved to Finished watching with 4K badge.
- [x] Loading overlay, scale-aware poster sizes (150–300px by window width),
      4K/resolution badges from file names, "Season N" picker labels, detail-page
      scroll restore in the back-stack, and MPC-HC finished-watch tracking
      (fake-localhost-server verified end-to-end; test row cleaned up afterwards).
- [x] Expanded filters (rating / decade / language / Anime-only / Popular sort),
      TMDb detail schema v2 (language, origin countries, keywords, vote count,
      popularity) with background backfill, expanded recommendations (genre-seeded
      "For you", keyword+cast "More like this", Home "Because you like X" rails).
      Live-verified: Fantasy series filter = 168 titles; Anime-only = 131 series.
      Gotcha: `TmdbDetail.SchemaVersion` must NOT have an initializer (=2) —
      Newtonsoft runs initializers on deserialize, making v1 rows look current
      and silently blocking the backfill.
- [x] Wheel-over-rail page scrolling (Home/Detail), thin horizontal rail scrollbar,
      genre alias matching (Fantasy now includes "Sci-Fi & Fantasy" series — 168 live),
      and trailers opening in the default browser (WebView2 removed entirely).
- [x] Watch Later: detail-page toggle (library + candidate titles), Watch Later page
      with remove buttons, Home preview rail, `WatchLater` DB table. Poster reliability
      rework (retry-on-failure via `PosterLoadedUrl`, shared placeholder, separate
      unthrottled image client, corrupt-cache self-heal, image release on page/detail
      change) and crash hardening (global handlers → `viewer-errors.log`; removed the
      WebView2.Source binding whose null-push on unload crashed/corrupted layout when
      leaving a detail page — the "random crash"). Verified live end-to-end (add via
      detail → listed on Watch Later page → clean exit, empty error log).
- [x] Enrichment runs on a dedicated pass at startup, awaited by the loading screen
      (see §6), and every title's poster/backdrop is physically cached before the library
      appears; Home/Trending/etc. are built for the offline case too (trending/recommend
      calls skipped, local rows still populated), and image/metadata request failures
      open short circuit breakers so offline startup never stalls on HTTP timeouts.
- [x] Offline image caching verified: cached files under `%APPDATA%\ShowStasher\images\`
      are served with no network/URL; prefetch is idempotent (second pass = 0 HTTP calls);
      corrupt files heal; legacy unmatched `key_<LookupKey>` cache files remain readable.
- [x] Same-name disambiguation: folder `FormatHint` (animated/live-action) from folder
      or file name, discriminated `IdentityKey`, folder-exact `ViewerMetadataMatches`
      table + duplicate-group guards on shared `MetadataMatches`/legacy cache, format-
      aware TMDb scoring/search (+ sibling id exclusion + TV season/episode tie-break),
      format-aware owned resolution (`PickByFormat`, ambiguous twins dropped), and
      `Animated`/`Live Action` in card `MetaLine`.
- [x] DB renamed `Database.db` → `ShowStasher.db` in both apps with one-time copy
      migration and WAL→DELETE fallback.
- [x] Netflix-style auto-scrolling poster rails on Home (all rails incl. genre rails)
      and Detail "More like this", with hover/interaction pause and edge ping-pong;
      limited to the first visible rail per page (other rails stay still).
- [x] Loading overlay now shows `StatusText`, a `ProgressValue` bar and real library
      paths; loading dismisses only after scan + enrichment + image prefetch + Home/
      WatchLater/What's Hot/Browse posters are ready. The overlay leaves the title bar
      usable (plus a "Minimize to background" button), keeps loading while minimised,
      and mirrors progress in the taskbar.
- [x] Tests expanded: `LibraryIdentityTests`, `TmdbClientTests` (scoring, year/format/
      sibling exclusion, season tie-break, circuit breaker/offline), `PosterCacheServiceTests`
      (offline serving, prefetch, idempotence, identity paths, circuit breaker, legacy
      cache), RecommendationService twin tests, scanner format-hint test. Full suite:
      187 tests pass (128 Viewer + 59 organiser).
- [x] Cast click + Person page: owned cast matches (movies and series, id-first with
      normalised-name fallback; distinct known ids cannot name-collide) merged with
      TMDb combined credits intersected with the library; local matches paint
      immediately/offline, remote merge adds lower-billed credits; owned-only.
      "More like this" now layers TMDb recommendations (≤12) → cast-sharing owned
      titles across movies/series → same-type keyword neighbours, deduped, max 18
      (duplicate cast hits no longer stop the cast layer). Detail adds a
      "Where to watch — South Africa" block (TMDb `/watch/providers`, JustWatch link,
      7-day `ApiCache`, stale fallback).
- [x] Browse search/filters expanded: header search scope (Everything/Title/Cast/Genre/
      PG rating/Keywords; Everything also matches language/resolution/exact year),
      parental-rating dropdown, cast textbox, runtime buckets, 4K-only checkbox, Clear
      resets all including scope. All pure matching helpers unit-tested.
- [x] "What's Hot" dedicated page + nav (All/Movies/TV Series/Anime tabs): online
      trending/popular/anime rails from TMDb discover with anime = Animation + `ja`,
      merged/deduped; cached snapshot in `ApiCache` (6h, stale fallback offline, clear
      empty state when none); tabs filter locally; card artwork/cache shared; owned
      hits badge IN LIBRARY and open local Detail, not-owned open preview; hero
      backdrop + provider line; ownership recomputed on library changes; back-stack
      preserves scroll offset. New `DiscoveryApiTests` cover discover, person credits,
      watch providers, What's Hot service/merge/anime, owned-candidate resolve and
      person merge; `FilterExpansionTests` cover cast features, search scopes,
      PG/runtime filters. Full suite: 228 tests pass (169 Viewer + 59 organiser).
- [ ] Real-library UI smoke of Person/What's Hot/pages still recommended before
      release (unit/build verified only so far).
- [ ] First-run enrichment/prefetch of ~1,500 titles happens behind the loading screen
      now, so a cold first run takes as long as it takes to match + download posters and
      backdrops; warm runs stat the disk cache and skip the network. If offline, the
      pass is skipped quickly and cached artwork/details are shown.
- [ ] TODO next: extract `ShowStasher.Core` (see §3), "Continue watching" progress via
      player position file, multi-root libraries, genre rows on Home.
