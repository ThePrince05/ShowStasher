# ShowStasher — SCHEMA / HANDOVER FILE

> **Purpose:** single source of truth for any human or AI continuing this repo.
> Update this file in the **same commit** as any structural change.
> Last updated: 2026-12-15 · Branch: `feature/netflix-viewer`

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
    CastMember.cs               name / character / profile-image URL
    EpisodeFile.cs              one media file on disk (+ optional TMDb episode title)
    TmdbCandidate.cs            search/trending hit before it is matched to a folder
    TmdbDetail.cs               full TMDb detail (backdrop, genres, trailer, cast, similar…)
  Helpers/
    FilenameParser.cs           COPIED from ShowStasher/Helpers (namespace changed only)
    TitleNormalizer.cs          NEW: shared NormalizeTitleKey + title variants (extracted
                                from TMDbService/SqliteDbService which duplicated it)
  Services/
    ApiThrottle.cs              COPIED verbatim (sliding-window rate limiter)
    ApiHttpClient.cs            COPIED, adapted: log delegate is Action<string,string>
                                (level text) instead of MainViewModel.AppLogLevel;
                                User-Agent "ShowStasher.Viewer/1.0"
    LibraryScanner.cs           NEW: enumerates roots -> List<LibraryTitle>; per-title
                                episode enumeration on demand (EnumerateEpisodes)
    ViewerDbService.cs          NEW: shared SQLite DB (see §4); settings, legacy cache
                                reads, MetadataMatches, detail cache, library index,
                                playback history
    TmdbClient.cs               NEW refactor of TMDbService: NO UI prompting (automatic
                                best-match scoring), append_to_response details
                                (videos,credits,similar,recommendations,certification),
                                trending endpoints, SA age-rating conversion (kept)
    PosterCacheService.cs       NEW: downloads poster/backdrop/profile images to
                                %APPDATA%\ShowStasher\images\… throttled, cached on disk
    RecommendationService.cs    NEW: trending + for-you rows. RULE: a recommendation is
                                only returned if it resolves to a LibraryTitle on disk
                                (by TmdbId first, else normalised title + type/year).
    PlaybackService.cs          NEW: Process.Start(UseShellExecute) = default player;
                                records playback history
  Themes/NetflixDark.xaml       ShowStasher dark palette (see §6) + card/rail templates,
                                TitleBarButton chrome styles, thin-scroll styles
  Assets/Images/app.ico         Viewer variant icon (navy tile + play badge), multi-size
  Assets/Images/viewer-logo.png matching header logo (256px PNG)
  MVVM/ViewModels/
    MainViewModel.cs            shell: navigation (Home/Movies/TV/WatchLater/Detail with
                                a back-stack), search, scan+enrich orchestration,
                                status/progress, settings persistence
    HomeViewModel.cs            hero + rows (Trending owned / Trending not-owned /
                                Recommended / Recently added / Continue watching / Top rated)
    BrowseViewModel.cs          filter (type/genre/search/sort) + paging (96/page)
    DetailViewModel.cs          selected title: backdrop, synopsis, cast, trailer key,
                                seasons/episodes, "More like this" (owned only), Play,
                                Watch Later toggle
    WatchLaterViewModel.cs      Watch Later page (resolved via WatchLaterResolver)
  MVVM/Views/
    MainWindow.xaml(.cs)        top bar (logo SEARCH nav Settings) + ContentControl
    HomeView.xaml               hero banner + horizontal poster rails
    BrowseView.xaml             filter bar + WrapPanel card grid + "Load more"
    DetailView.xaml             backdrop hero, meta, cast row, trailer (default browser),
                                episode list, more-like-this rail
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

## 4. Database schema — `%APPDATA%\ShowStasher\Database.db` (SHARED with organiser)

Both apps open the **same** SQLite file so artwork/metadata/TMDb key are shared.
WAL journal mode is enabled by the Viewer. All Viewer DDL is `CREATE TABLE IF NOT EXISTS`.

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
LibraryIndex(FolderPath PK, RootPath, LookupKey, Type, Title, Year, ScannedAt)
  -- last folder scan; lets the app paint instantly, then a background rescan refreshes.
PlaybackHistory(Id PK, FolderPath, FilePath, PlayedAt)  -- drives "Continue watching"
WatchLater(Key PK, FolderPath, TmdbId, MediaType, Title, Year, Type, PosterUrl, AddedAt)
  -- Key is "path:<folder>" for library titles, "tmdb:<movie|tv>:<id>" for candidates
WatchedHistory(FilePath PK, FolderPath, TmdbId, MediaType, Title, Type, Season, Episode,
  FinishedAt, DurationSeconds, WatchedSeconds)  -- MPC-HC finished-watch records
LibraryIndex.Resolution (added by migration)      -- best filename resolution tag per title
```

Viewer `Settings` keys: `ViewerMoviesPath` (default `E:\Movies`),
`ViewerTvPath` (default `E:\TV Series`), `ViewerLastScanUtc`.

Images are files, not blobs: `%APPDATA%\ShowStasher\images\poster_{tmdbId}_{type}.jpg`,
`backdrop_…jpg`, `person_{id}.jpg`. Cards bind to the local file once downloaded,
placeholder (`Assets/Images/placeholder.png`) until then.

## 5. Matching & enrichment pipeline (important invariants)

1. **Scan** roots → `LibraryTitle` per title folder. Title/year come from the folder name
   run through `FilenameParser.Parse` (movies: `Title (Year)`; series: folder = show name).
   `LookupKey = TitleNormalizer.Normalize(title)` (lowercase, strip `[^\w\s]`).
2. **Instant paint**: merge (a) `LibraryIndex`, (b) legacy `MediaMetadataCache`
   poster/synopsis/rating/PG/cast for that LookupKey, (c) `MetadataMatches` TmdbId.
3. **Enrich** (background, throttled 25 req/s via `ApiThrottle`, concurrency 4):
   titles without a TmdbId are auto-matched by `TmdbClient.SearchBestAsync`
   (score = exact normalised-title match ≫ year ±1 ≫ popularity). The chosen id is saved
   to `MetadataMatches` (same table the organiser trusts) and the full detail to
   `DetailCache`. **Never prompt per title** — ambiguous titles stay unmatched with a
   placeholder and can be fixed manually from the detail page (Match picker).
4. **Recommendations invariant**: `RecommendationService` intersects every TMDb similar /
   recommendations result with the on-disk index (TmdbId → normalised title → title+year,
   type-strict) — "Recommended for you" and "More like this" only ever contain owned
   titles. "For you" seeds are now top-rated overall **plus** top-rated titles from the
   user's two most frequent primary genres (capped at 10). "More like this" layers
   TMDb recommendations → keyword neighbours → shared-cast neighbours (owned, same
   media type, ≤18). Home also has genre-affinity rails ("Because you like X") for
   the top-3 primary genres with ≥8 rated titles. Trending is the one exception: `GetTrendingSplitAsync` splits a single
   trending fetch into the owned rail **and** a separate "Trending — not in your
   library" discovery rail (`FilterNotOwned`). Not-owned cards (dimmed, "NOT ON DISK"
   badge) open an ephemeral `LibraryTitle` with `IsOnDisk=false`: full detail fetch
   (backdrop/poster/synopsis/genres/cast/trailer) works, but Play / Open folder /
   Episodes are hidden and an amber "NOT IN YOUR LIBRARY" banner is shown.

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
  `(view, SelectedNav, detail title, scroll offset)` entries. Every transition
  (`GoHome/GoMovies/GoTv/GoWatchLater`, search-to-Browse, `OpenTitle/OpenCandidate`
  — including detail→detail via "More like this") pushes the current entry first;
  the detail page's Back button pops it via `GoBackCommand` (falling back to Home
  only when the stack is empty). Home/Browse/WatchLater views restore their
  `ScrollOffset` on `ScrollChanged` (suspended while a restore is pending) and a
  `PendingScrollOffset` set by GoBack — including for Detail titles via
  `LoadAsync(restoreOffset:)` — which each view retries on `LayoutUpdated` until
  reachable, since content (posters/episodes) grows asynchronously after load.
- **Loading screen**: full-window overlay (viewer logo, wordmark, MahApps
  `ProgressRing`, live `StatusText`) shown while `MainViewModel.IsLoading` — i.e.
  until the initial scan + cache paint completes — then faded out by
  `MainWindow` code-behind. Enrichment continues behind it (footer progress).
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
  matched titles appear under the active genre without re-touching it. Further
  filters: minimum rating (50/60/70/80%+), decade (`YearMatches`), original language
  (distinct `LanguageName` values from TMDb `original_language`), sort by Popularity,
  and **Anime only** (`LibraryTitle.IsAnime` = Animation genre + Japanese
  language/origin country — western animation excluded). Enrichment starts right
  after the instant index paint (not after the rescan), refreshes filter options
  every 50 titles, and applies results to the *current* post-scan title objects
  (`CurrentFor` by folder path) so filters fill in live during the first run.
- Mouse wheel over a horizontal rail (Home/Detail) is redirected to the page
  scroller (`PreviewMouseWheel` in HomeView/DetailView code-behind) — otherwise the
  rail's internal ScrollViewer swallows ticks and the page won't scroll. Rails use
  `ThinHorizontalScrollBar` (organiser-style pill thumb) via `PosterRail` resources.
- Poster `BitmapImage` uses `DecodePixelWidth=200`, `CacheOption=OnLoad`, loaded from the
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
- [ ] First-run enrichment of ~1,500 titles is gradual by design (progress in status bar);
      posters appear as each title is matched/downloaded. Leave the app open a few
      minutes on first run to warm the cache, or just use it — it resumes every launch.
- [ ] TODO next: extract `ShowStasher.Core` (see §3), "Continue watching" progress via
      player position file, multi-root libraries, genre rows on Home.
