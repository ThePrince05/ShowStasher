using ShowStasher.MVVM.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ShowStasher.Helpers;
using System.Collections.ObjectModel;
using static ShowStasher.MVVM.ViewModels.MainViewModel;

namespace ShowStasher.Services
{
    public class FileOrganizerService
    {
        private readonly Action<string, AppLogLevel> _log;
        private readonly TMDbService? _tmdbService;
        private readonly JikanService _jikanService;
        private readonly SqliteDbService _dbService;
        private readonly DisplayTitleResolverService _displayTitleResolver;
        private readonly DestinationPlanner _planner;
        private readonly OrganizationOptions _options;

        public FileOrganizerService(
            Action<string, AppLogLevel> log,
            TMDbService? tmdbService,
            JikanService jikanService,
            SqliteDbService cacheService,
            DisplayTitleResolverService displayTitleResolver,
            DestinationPlanner planner,
            OrganizationOptions options)
        {
            _log = log;
            _tmdbService = tmdbService;
            _jikanService = jikanService;
            _dbService = cacheService;
            _displayTitleResolver = displayTitleResolver;
            _planner = planner;
            _options = options;
        }

        /// <summary>
        /// Moves the selected preview items into the library. Reports per-file status
        /// so the UI can show a live transfer list, and returns what was moved so the
        /// run can be undone as a batch.
        /// </summary>
        public virtual async Task<OrganizationResult> OrganizeFilesAsync(
            IEnumerable<PreviewItem> selectedItems,
            string destinationFolder,
            bool isOfflineMode,
            IProgress<int>? progress = null,
            Func<Task>? pauseCheck = null,
            CancellationToken cancellationToken = default,
            Action<FileStatusUpdate>? onStatus = null)
        {
            var selectedFiles = selectedItems
                .SelectMany(item => GetAllFiles(item))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var result = new OrganizationResult { Total = selectedFiles.Count };
            int processedCount = 0;

            progress?.Report(1);

            if (selectedFiles.Count == 0)
            {
                _log("No files selected for organization.", AppLogLevel.Warning);
                progress?.Report(100);
                return result;
            }

            var processedEpisodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string file in selectedFiles)
                onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Queued));

            _log($"Organizing {selectedFiles.Count} files...", AppLogLevel.Action);

            await Task.Run(async () =>
            {
                foreach (var file in selectedFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (pauseCheck != null)
                        await pauseCheck();

                    onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Working));

                    try
                    {
                        var parsed = FilenameParser.Parse(file);
                        if (string.IsNullOrWhiteSpace(parsed.Title))
                        {
                            _log($"Skipped: Could not parse title from '{Path.GetFileName(file)}'.", AppLogLevel.Warning);
                            result.Skipped.Add(file);
                            onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Skipped, "Could not parse a title from the filename."));
                            continue;
                        }

                        string episodeKey = parsed.Type == "Series"
                            ? $"{parsed.Title}|S{parsed.Season ?? -1:00}|E{parsed.Episode ?? -1:00}"
                            : $"{parsed.Title}|Movie";

                        if (!processedEpisodes.Add(episodeKey))
                        {
                            _log($"Skipped: '{Path.GetFileName(file)}' duplicates another episode in this batch.", AppLogLevel.Warning);
                            result.Skipped.Add(file);
                            onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Skipped, "Duplicates another file in this batch."));
                            continue;
                        }

                        MediaMetadata? metadata;

                        if (isOfflineMode)
                        {
                            metadata = await TryLoadFromCacheOnly(parsed);

                            if (metadata == null)
                            {
                                _log($"No cached metadata found for '{parsed.Title}', falling back to filename data.", AppLogLevel.Warning);
                                metadata = new MediaMetadata
                                {
                                    LookupKey = parsed.Title,
                                    Title = parsed.Title,
                                    Season = parsed.Season,
                                    Episode = parsed.Episode,
                                    Type = parsed.Type
                                };
                            }
                        }
                        else
                        {
                            metadata = await EnsureMetadataInCacheAsync(parsed, isOfflineMode);

                            if (metadata == null)
                            {
                                _log($"Skipped: Metadata not found for '{parsed.Title}' S{parsed.Season}E{parsed.Episode}.", AppLogLevel.Warning);
                                result.Skipped.Add(file);
                                onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Skipped, "No metadata match was found."));
                                continue;
                            }
                        }

                        if (metadata.Type == "Series")
                            _log($"Organizing: {metadata.Title} S{metadata.Season:D2}E{metadata.Episode:D2} – {metadata.EpisodeTitle}", AppLogLevel.Action);
                        else
                            _log($"Organizing movie: {metadata.Title}", AppLogLevel.Action);

                        MoveHistory? history = await MoveAndOrganizeAsync(
                            file, metadata, destinationFolder, isOfflineMode, pauseCheck, cancellationToken);

                        if (history != null)
                        {
                            result.Moved.Add(history);
                            onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Done, Path.GetFileName(history.NewFileName)));
                        }
                        else
                        {
                            result.Skipped.Add(file);
                            onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Skipped, "Target file already exists."));
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _log($"Error processing '{Path.GetFileName(file)}': {ex.Message}", AppLogLevel.Error);
                        result.Failed.Add(file);
                        onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Failed, ex.Message));
                    }
                    finally
                    {
                        processedCount++;
                        double progressOffset = 1.0 + (processedCount / (double)selectedFiles.Count) * 99.0;
                        progress?.Report((int)progressOffset);
                    }
                }
            }, cancellationToken);

            _log("Organization complete.", AppLogLevel.Success);
            return result;
        }

        private IEnumerable<string> GetAllFiles(PreviewItem item)
        {
            // Sidecar files travel with their video and must not be organized independently.
            if (item.IsSidecar)
                yield break;

            if (item.IsFile && !string.IsNullOrEmpty(item.SourcePath))
            {
                yield return item.SourcePath;
            }
            else if (item.Children != null)
            {
                foreach (var child in item.Children)
                {
                    foreach (var f in GetAllFiles(child))
                        yield return f;
                }
            }
        }

        private async Task<MediaMetadata?> TryLoadFromCacheOnly(ParsedMediaInfo parsed)
        {
            if (string.IsNullOrWhiteSpace(parsed.Title))
            {
                _log("Parsed title is null/empty during cache lookup — skipping", AppLogLevel.Warning);
                return null;
            }

            string normalizedKey = NormalizeTitleKey(parsed.Title);
            int sentinel = -1;

            if (!parsed.Type.Equals("Movie", StringComparison.OrdinalIgnoreCase))
            {
                var cached = await _dbService.GetCachedMetadataAsync(
                    normalizedKey, parsed.Type,
                    year: parsed.Year,
                    season: parsed.Season,
                    episode: parsed.Episode);

                if (cached != null)
                {
                    cached.Type = parsed.Type;
                    return cached;
                }

                _log($"No cached metadata found for series/anime '{parsed.Title}'", AppLogLevel.Warning);
            }
            else
            {
                var cached = await _dbService.GetCachedMetadataAsync(
                    normalizedKey, "movie",
                    year: parsed.Year,
                    season: sentinel,
                    episode: sentinel);

                if (cached != null)
                {
                    cached.Type = "Movie";
                    return cached;
                }

                _log($"No cached metadata found for movie '{parsed.Title}'", AppLogLevel.Warning);
            }

            return null;
        }

        private async Task<MediaMetadata?> EnsureMetadataInCacheAsync(ParsedMediaInfo parsed, bool isOfflineMode)
        {
            if (string.IsNullOrWhiteSpace(parsed.Title))
            {
                _log("Parsed title is null/empty during metadata ensure — skipping", AppLogLevel.Warning);
                return null;
            }

            string normalizedKey = NormalizeTitleKey(parsed.Title);

            try
            {
                var cached = await _dbService.GetCachedMetadataAsync(normalizedKey, parsed.Type, parsed.Year, parsed.Season, parsed.Episode);
                if (cached != null)
                {
                    cached.Type = parsed.Type;
                    cached.LookupKey = normalizedKey;
                    _log($"Cache hit for key='{normalizedKey}' -> using cached display title '{cached.Title}'", AppLogLevel.Success);
                    return cached;
                }

                if (isOfflineMode)
                {
                    _log($"Offline mode: No cache found for '{parsed.Title}' (key='{normalizedKey}')", AppLogLevel.Info);
                    return null;
                }

                string displayTitle = await _displayTitleResolver.ResolveDisplayTitleAsync(parsed, isOfflineMode);

                MediaMetadata? fetched = null;

                if (parsed.Type.Equals("Anime", StringComparison.OrdinalIgnoreCase))
                {
                    try { fetched = await _jikanService.GetAnimeMetadataAsync(parsed.Title, parsed.Season, parsed.Episode); }
                    catch (Exception ex) { _log($"Jikan fetch failed: {parsed.Title} – {ex.Message}", AppLogLevel.Error); }

                    if (fetched == null && _tmdbService != null)
                    {
                        try { fetched = await _tmdbService.GetSeriesMetadataAsync(parsed.Title, parsed.Season, parsed.Episode); }
                        catch (Exception ex) { _log($"TMDb fallback failed: {parsed.Title} – {ex.Message}", AppLogLevel.Error); }
                    }
                }
                else if (parsed.Type.Equals("Series", StringComparison.OrdinalIgnoreCase))
                {
                    if (_tmdbService != null)
                    {
                        try { fetched = await _tmdbService.GetSeriesMetadataAsync(parsed.Title, parsed.Season, parsed.Episode); }
                        catch (Exception ex) { _log($"TMDb series fetch failed: {parsed.Title} – {ex.Message}", AppLogLevel.Error); }
                    }

                    if (fetched == null)
                    {
                        try { fetched = await _jikanService.GetAnimeMetadataAsync(parsed.Title, parsed.Season, parsed.Episode); }
                        catch (Exception ex) { _log($"Jikan fallback failed: {parsed.Title} – {ex.Message}", AppLogLevel.Error); }
                    }
                }
                else
                {
                    if (_tmdbService != null)
                    {
                        try { fetched = await _tmdbService.GetMovieMetadataAsync(parsed.Title, parsed.Year); }
                        catch (Exception ex) { _log($"TMDb movie fetch failed: {parsed.Title} – {ex.Message}", AppLogLevel.Error); }
                    }
                }

                if (fetched != null)
                {
                    fetched.Type = parsed.Type;
                    fetched.Season = parsed.Season;
                    fetched.Episode = parsed.Episode;
                    fetched.LookupKey = normalizedKey;
                    if (!string.IsNullOrWhiteSpace(displayTitle) && string.IsNullOrWhiteSpace(fetched.Title))
                        fetched.Title = displayTitle;

                    var exist = await _dbService.GetCachedMetadataAsync(normalizedKey, parsed.Type, parsed.Year, parsed.Season, parsed.Episode);
                    if (exist == null)
                    {
                        _log($"Caching new metadata under key='{normalizedKey}' (DisplayTitle='{fetched.Title ?? displayTitle}')", AppLogLevel.Action);
                        await _dbService.SaveMetadataAsync(normalizedKey, fetched);
                    }
                    else
                    {
                        _log($"Metadata already cached for key='{normalizedKey}'", AppLogLevel.Info);
                    }

                    return fetched;
                }

                if (!string.IsNullOrWhiteSpace(displayTitle))
                {
                    var minimal = new MediaMetadata
                    {
                        LookupKey = normalizedKey,
                        Title = displayTitle,
                        Type = parsed.Type,
                        Year = parsed.Year,
                        Season = parsed.Season,
                        Episode = parsed.Episode
                    };

                    try
                    {
                        _log($"Caching minimal metadata under key='{normalizedKey}' (DisplayTitle='{displayTitle}')", AppLogLevel.Action);
                        await _dbService.SaveMetadataAsync(normalizedKey, minimal);
                    }
                    catch (Exception ex)
                    {
                        _log($"Failed to cache minimal metadata for '{parsed.Title}' – {ex.Message}", AppLogLevel.Error);
                    }

                    return minimal;
                }

                _log($"Failed to fetch metadata for '{parsed.Title}' and no display title resolved.", AppLogLevel.Error);
                return null;
            }
            catch (Exception ex)
            {
                _log($"Unexpected error in EnsureMetadataInCacheAsync for '{parsed.Title}': {ex.Message}", AppLogLevel.Error);
                return null;
            }
        }

        /// <summary>
        /// Moves one file according to the planner. Returns the history entry when a move
        /// happened, or null when the target already existed.
        /// </summary>
        private async Task<MoveHistory?> MoveAndOrganizeAsync(
            string filePath,
            MediaMetadata metadata,
            string destinationRoot,
            bool isOfflineMode,
            Func<Task>? pauseCheck,
            CancellationToken cancellationToken)
        {
            DestinationPlan plan = _planner.Plan(metadata, filePath, destinationRoot, isOfflineMode);
            Directory.CreateDirectory(plan.FolderPath);

            string newFilePath = Path.Combine(plan.FolderPath, plan.FileName);
            _log($"Generated filename: '{Path.GetFileName(newFilePath)}' in folder: '{plan.FolderPath}'", AppLogLevel.Info);

            bool overwriting = false;

            if (File.Exists(newFilePath))
            {
                switch (_options.ConflictPolicy)
                {
                    case ConflictPolicy.Skip:
                        _log($"Skipped moving: target already exists → '{newFilePath}'", AppLogLevel.Warning);
                        SaveSynopsis(plan.ExtrasFolderPath, metadata, isOfflineMode);
                        await SavePosterAsync(plan.ExtrasFolderPath, metadata, isOfflineMode);
                        return null;

                    case ConflictPolicy.Overwrite:
                        overwriting = true;
                        _log($"Overwriting existing file: '{newFilePath}'", AppLogLevel.Warning);
                        break;

                    case ConflictPolicy.Rename:
                        newFilePath = DestinationPlanner.GetUniqueFilePath(newFilePath);
                        _log($"Target exists; keeping both as '{Path.GetFileName(newFilePath)}'", AppLogLevel.Warning);
                        break;
                }
            }

            try
            {
                if (DestinationPlanner.IsSameVolume(filePath, newFilePath))
                {
                    // Same drive: a rename is instant and atomic. With Overwrite the
                    // replace is atomic, so no window exists where both files are gone.
                    File.Move(filePath, newFilePath, overwriting);
                }
                else
                {
                    // Copy next to the destination first when overwriting, so an
                    // interrupted copy never destroys the file that is already there.
                    string copyTarget = overwriting ? newFilePath + ".showstasher-tmp" : newFilePath;

                    // A temp left behind by an interrupted earlier run must not make
                    // this retry fail with "file already exists".
                    if (overwriting && File.Exists(copyTarget))
                        File.Delete(copyTarget);

                    try
                    {
                        await CopyFileWithPauseAsync(filePath, copyTarget, pauseCheck, cancellationToken);

                        if (overwriting)
                            File.Move(copyTarget, newFilePath, overwrite: true);

                        File.Delete(filePath);
                    }
                    catch
                    {
                        if (File.Exists(copyTarget))
                        {
                            try { File.Delete(copyTarget); } catch { /* best effort */ }
                        }

                        throw;
                    }
                }

                _log($"Moved file:\nFROM: {filePath}\nTO:   {newFilePath}", AppLogLevel.Success);
                MoveHistory history = await LogFileMoveToHistoryAsync(filePath, newFilePath, metadata);

                // Subtitles are optional: a failed sidecar never removes the moved video.
                await MoveSidecarsAsync(filePath, newFilePath, cancellationToken);

                SaveSynopsis(plan.ExtrasFolderPath, metadata, isOfflineMode);
                await SavePosterAsync(plan.ExtrasFolderPath, metadata, isOfflineMode);

                return history;
            }
            catch (OperationCanceledException)
            {
                // The cross-volume copy cleaned up after itself above. The same-volume
                // move is atomic, so there is nothing extra to delete here.
                throw;
            }
        }

        /// <summary>Moves subtitles and .nfo files next to the renamed video file.</summary>
        private async Task MoveSidecarsAsync(string sourceVideoPath, string newVideoPath, CancellationToken cancellationToken)
        {
            string? targetFolder = Path.GetDirectoryName(newVideoPath);
            if (string.IsNullOrEmpty(targetFolder))
                return;

            foreach (SidecarFile sidecar in _planner.FindSidecars(sourceVideoPath))
            {
                cancellationToken.ThrowIfCancellationRequested();

                string targetPath = Path.Combine(targetFolder, DestinationPlanner.BuildSidecarFileName(newVideoPath, sidecar));
                bool overwritingSidecar = false;

                if (File.Exists(targetPath))
                {
                    if (_options.ConflictPolicy == ConflictPolicy.Skip)
                    {
                        _log($"Sidecar already exists, left in place: '{targetPath}'", AppLogLevel.Warning);
                        continue;
                    }

                    if (_options.ConflictPolicy == ConflictPolicy.Overwrite)
                    {
                        overwritingSidecar = true;
                    }
                    else
                    {
                        targetPath = GetUniqueSidecarPath(newVideoPath, sidecar, targetFolder);
                        _log($"Sidecar exists; keeping both as '{Path.GetFileName(targetPath)}'", AppLogLevel.Warning);
                    }
                }

                try
                {
                    if (DestinationPlanner.IsSameVolume(sidecar.SourcePath, targetPath))
                    {
                        // Atomic on one volume: the existing sidecar is replaced in a
                        // single step, never deleted ahead of time.
                        File.Move(sidecar.SourcePath, targetPath, overwritingSidecar);
                    }
                    else
                    {
                        // Copy next to the target first, then swap, so a failed copy
                        // cannot destroy the subtitle that is already in the library.
                        string copyTarget = overwritingSidecar ? targetPath + ".showstasher-tmp" : targetPath;

                        if (overwritingSidecar && File.Exists(copyTarget))
                            File.Delete(copyTarget);

                        try
                        {
                            using (var source = new FileStream(sidecar.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
                            using (var destination = new FileStream(copyTarget, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                            {
                                await source.CopyToAsync(destination, 81920, cancellationToken);
                            }

                            if (overwritingSidecar)
                                File.Move(copyTarget, targetPath, overwrite: true);

                            File.Delete(sidecar.SourcePath);
                        }
                        catch
                        {
                            if (File.Exists(copyTarget))
                            {
                                try { File.Delete(copyTarget); } catch { /* best effort */ }
                            }

                            throw;
                        }
                    }

                    _log($"Moved sidecar: '{Path.GetFileName(sidecar.SourcePath)}' → '{Path.GetFileName(targetPath)}'", AppLogLevel.Info);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _log($"Failed to move sidecar '{Path.GetFileName(sidecar.SourcePath)}': {ex.Message}", AppLogLevel.Warning);
                }
            }
        }

        private static string GetUniqueSidecarPath(string newVideoPath, SidecarFile sidecar, string targetFolder)
        {
            string stem = Path.GetFileNameWithoutExtension(newVideoPath);

            for (int i = 2; i < 1000; i++)
            {
                string candidate = Path.Combine(targetFolder, $"{stem} ({i}){sidecar.Suffix}{sidecar.Extension}");
                if (!File.Exists(candidate))
                    return candidate;
            }

            throw new IOException($"Could not find a free sidecar name next to '{newVideoPath}'.");
        }

        private async Task CopyFileWithPauseAsync(string source, string destination, Func<Task>? pauseCheck, CancellationToken cancellationToken)
        {
            const int bufferSize = 81920; // 80 KB chunks
            using FileStream sourceStream = new(source, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, true);
            using FileStream destinationStream = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize, true);

            byte[] buffer = new byte[bufferSize];
            int bytesRead;

            while ((bytesRead = await sourceStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (pauseCheck != null)
                    await pauseCheck();

                await destinationStream.WriteAsync(buffer, 0, bytesRead, cancellationToken);
            }
        }

        private async Task<MoveHistory> LogFileMoveToHistoryAsync(string originalFilePath, string newFilePath, MediaMetadata metadata)
        {
            var historyEntry = new MoveHistory
            {
                OriginalFileName = Path.GetFileName(originalFilePath),
                NewFileName = Path.GetFileName(newFilePath),
                SourcePath = Path.GetDirectoryName(originalFilePath)!,
                DestinationPath = Path.GetDirectoryName(newFilePath)!,
                MovedAt = DateTime.UtcNow,
                LookupKey = metadata.LookupKey,
                Type = metadata.Type,
                Season = metadata.Season,
                Episode = metadata.Episode
            };

            await _dbService.SaveMoveHistoryAsync(historyEntry);
            return historyEntry;
        }

        public async Task<ObservableCollection<PreviewItem>> GetDryRunTreeAsync(
            string sourceFolder,
            bool isOfflineMode,
            string? destinationRoot = null)
        {
            var rootItems = new ObservableCollection<PreviewItem>();
            var allFiles = Directory.GetFiles(sourceFolder, "*.*", SearchOption.AllDirectories);
            var addedExtras = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string effectiveRoot = string.IsNullOrWhiteSpace(destinationRoot)
                ? "PREVIEW DESTINATION"
                : destinationRoot;
            bool canDetectConflicts = !string.IsNullOrWhiteSpace(destinationRoot);

            foreach (var file in allFiles)
            {
                // Only real video files become edition targets; subtitles and artwork are
                // picked up as sidecars of their video below.
                if (!DestinationPlanner.IsMediaFile(file))
                    continue;

                var parsed = FilenameParser.Parse(file);
                if (string.IsNullOrWhiteSpace(parsed.Title))
                {
                    _log($"Could not parse title from '{file}'", AppLogLevel.Warning);
                    continue;
                }

                MediaMetadata? metadata;

                if (isOfflineMode)
                {
                    metadata = await TryLoadFromCacheOnly(parsed) ?? new MediaMetadata
                    {
                        Title = parsed.Title,
                        LookupKey = parsed.Title,
                        Type = parsed.Type,
                        Season = parsed.Season,
                        Episode = parsed.Episode,
                        Year = parsed.Year
                    };
                }
                else
                {
                    metadata = await EnsureMetadataInCacheAsync(parsed, isOfflineMode);
                    if (metadata == null)
                    {
                        _log($"Failed to fetch metadata for '{parsed.Title}' — skipped from preview", AppLogLevel.Warning);
                        continue;
                    }
                }

                // The preview and the real move both go through the planner, so the tree
                // is exactly the layout that will be created on disk.
                DestinationPlan plan = _planner.Plan(metadata, file, effectiveRoot, isOfflineMode);
                string[] folderParts = plan.RelativeFolderPath.Split(Path.DirectorySeparatorChar);

                // Show what the conflict policy will actually do to a taken name.
                string previewFileName = plan.FileName;
                string? conflictNote = null;

                if (canDetectConflicts && File.Exists(Path.Combine(plan.FolderPath, plan.FileName)))
                {
                    switch (_options.ConflictPolicy)
                    {
                        case ConflictPolicy.Skip:
                            conflictNote = "exists · will be skipped";
                            break;

                        case ConflictPolicy.Overwrite:
                            conflictNote = "exists · will be replaced";
                            break;

                        case ConflictPolicy.Rename:
                            string unique = DestinationPlanner.GetUniqueFilePath(Path.Combine(plan.FolderPath, plan.FileName));
                            previewFileName = Path.GetFileName(unique);
                            conflictNote = "exists · will be kept as a copy";
                            break;
                    }
                }

                AddFileToPreviewTree(
                    rootItems,
                    folderParts.Append(previewFileName).ToArray(),
                    file,
                    previewFileName,
                    conflictNote: conflictNote,
                    destinationRoot: destinationRoot);

                foreach (SidecarFile sidecar in _planner.FindSidecars(file))
                {
                    // Subtitles follow the name the video will actually get (including
                    // any "(2)" added by the rename policy).
                    string sidecarName = DestinationPlanner.BuildSidecarFileName(previewFileName, sidecar);
                    AddFileToPreviewTree(
                        rootItems,
                        folderParts.Append(sidecarName).ToArray(),
                        sidecar.SourcePath,
                        sidecarName,
                        isSidecar: true,
                        destinationRoot: destinationRoot);
                }

                if (addedExtras.Add(plan.RelativeExtrasFolderPath))
                {
                    string[] extrasParts = plan.RelativeExtrasFolderPath.Split(Path.DirectorySeparatorChar);
                    AddFileToPreviewTree(rootItems, extrasParts.Append("synopsis.txt").ToArray(), null);
                    AddFileToPreviewTree(rootItems, extrasParts.Append("poster.jpg").ToArray(), null);
                }
            }

            return rootItems;
        }

        private void AddFileToPreviewTree(
            ObservableCollection<PreviewItem> rootItems,
            string[] pathParts,
            string? sourceFile,
            string? renamedFilename = null,
            bool isSidecar = false,
            string? conflictNote = null,
            string? destinationRoot = null)
        {
            var current = rootItems;
            PreviewItem? currentParent = null;
            var accumulatedPathSegments = new List<string>();

            for (int i = 0; i < pathParts.Length; i++)
            {
                bool isLast = (i == pathParts.Length - 1);
                string rawPart = pathParts[i];

                string nodeName;
                string folderOrFileForPath;

                if (isLast)
                {
                    if (sourceFile != null)
                    {
                        string originalName = Path.GetFileNameWithoutExtension(sourceFile);
                        string extension = Path.GetExtension(sourceFile);
                        string renamedBase = renamedFilename != null
                            ? Path.GetFileNameWithoutExtension(renamedFilename)
                            : originalName;

                        nodeName = $"{originalName} → {renamedBase}";
                        folderOrFileForPath = renamedBase + extension;
                    }
                    else
                    {
                        nodeName = rawPart;
                        folderOrFileForPath = rawPart;
                    }
                }
                else
                {
                    // Show the folder exactly as it will appear on disk.
                    nodeName = rawPart;
                    folderOrFileForPath = rawPart;
                }

                accumulatedPathSegments.Add(folderOrFileForPath);
                string relativePath = Path.Combine(accumulatedPathSegments.ToArray());
                string destinationPath = string.IsNullOrWhiteSpace(destinationRoot)
                    ? relativePath
                    : Path.Combine(destinationRoot, relativePath);

                var existing = current.FirstOrDefault(p =>
                    string.Equals(p.Name, nodeName, StringComparison.OrdinalIgnoreCase)
                    && p.IsFile == isLast);

                bool shouldShowCheckbox = (i >= 3) && (!isLast || sourceFile != null) && !isSidecar;

                if (existing == null)
                {
                    existing = new PreviewItem
                    {
                        Name = nodeName,
                        OriginalName = isLast && sourceFile != null
                                       ? Path.GetFileNameWithoutExtension(sourceFile)
                                       : null,
                        RenamedName = isLast && sourceFile != null
                                      ? (renamedFilename != null
                                            ? Path.GetFileNameWithoutExtension(renamedFilename)
                                            : Path.GetFileNameWithoutExtension(sourceFile))
                                      : null,
                        IsFile = isLast,
                        IsFolder = !isLast,
                        IsSidecar = isSidecar,
                        SourcePath = isLast ? sourceFile : null,
                        DestinationPath = destinationPath,
                        Children = new ObservableCollection<PreviewItem>(),
                        ShowCheckbox = shouldShowCheckbox,
                        IsChecked = true,
                        ConflictNote = isLast ? conflictNote ?? string.Empty : string.Empty,
                        Parent = currentParent
                    };
                    current.Add(existing);
                }
                else
                {
                    existing.IsFile = isLast;
                    existing.IsFolder = !isLast;
                    existing.IsSidecar = isSidecar;
                    existing.DestinationPath = destinationPath;
                    existing.Parent = currentParent;
                    existing.ShowCheckbox = shouldShowCheckbox;
                    existing.ConflictNote = isLast ? conflictNote ?? string.Empty : string.Empty;

                    if (isLast)
                    {
                        existing.SourcePath = sourceFile;
                        existing.OriginalName = sourceFile != null ? Path.GetFileNameWithoutExtension(sourceFile) : null;
                        existing.RenamedName = renamedFilename != null
                            ? Path.GetFileNameWithoutExtension(renamedFilename)
                            : (sourceFile != null ? Path.GetFileNameWithoutExtension(sourceFile) : null);
                    }
                    else
                    {
                        existing.OriginalName = null;
                        existing.RenamedName = null;
                        existing.SourcePath = null;
                    }
                }

                currentParent = existing;
                current = existing.Children;
            }
        }

        private void SaveSynopsis(string folder, MediaMetadata metadata, bool isOfflineMode)
        {
            if (isOfflineMode)
                return;

            if (string.IsNullOrWhiteSpace(metadata.Synopsis))
            {
                _log($"Synopsis is empty for '{metadata.Title}', skipping save.", AppLogLevel.Warning);
                return;
            }

            string synopsisPath = Path.Combine(folder, "synopsis.txt");

            if (!File.Exists(synopsisPath))
            {
                File.WriteAllText(synopsisPath,
                    $"{DestinationPlanner.ToTitleCase(metadata.Title)} \n" +
                    $"PG Rating: {metadata.PG} \n" +
                    $"User Score: {metadata.Rating}/100 \n" +
                    $"Cast: {metadata.Cast} \n\n" +
                    $"{metadata.Synopsis}");

                _log($"Saved synopsis.txt for '{metadata.Title}' in '{folder}'", AppLogLevel.Success);
            }
        }

        private async Task SavePosterAsync(string folder, MediaMetadata metadata, bool isOfflineMode)
        {
            if (isOfflineMode || _tmdbService == null)
                return;

            if (string.IsNullOrWhiteSpace(metadata.PosterUrl))
            {
                _log($"No poster URL found for '{metadata.Title}', skipping download.", AppLogLevel.Warning);
                return;
            }

            string posterPath = Path.Combine(folder, "poster.jpg");

            if (!File.Exists(posterPath))
            {
                _log($"Downloading poster for '{metadata.Title}' to '{posterPath}'", AppLogLevel.Action);
                await _tmdbService.DownloadPosterAsync(metadata.PosterUrl, posterPath);
                _log($"Poster saved for '{metadata.Title}'", AppLogLevel.Success);
            }
        }

        private string NormalizeTitleKey(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
                return "";

            return Regex.Replace(title.ToLowerInvariant(), @"[^\w\s']", "")
                        .Trim();
        }
    }
}
