using ShowStasher.MVVM.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ShowStasher.Services
{
    public sealed class UndoResult
    {
        public UndoResult(bool success, string message, int restoredFiles = 0)
        {
            Success = success;
            Message = message;
            RestoredFiles = restoredFiles;
        }

        public bool Success { get; }
        public string Message { get; }
        public int RestoredFiles { get; }
    }

    /// <summary>
    /// Puts an organized file (and its subtitles/NFO) back where it came from,
    /// then removes folders that only existed because of that move.
    /// </summary>
    public static class MoveUndoService
    {
        private static readonly HashSet<string> LibraryRootNames = new(StringComparer.OrdinalIgnoreCase)
        {
            DestinationPlanner.MovieRoot,
            DestinationPlanner.SeriesRoot,
            "Anime",
            "Unknown"
        };

        public static UndoResult UndoMove(MoveHistory item)
        {
            if (item == null)
                return new UndoResult(false, "No history entry selected.");

            if (string.IsNullOrWhiteSpace(item.SourcePath) ||
                string.IsNullOrWhiteSpace(item.DestinationPath) ||
                string.IsNullOrWhiteSpace(item.OriginalFileName) ||
                string.IsNullOrWhiteSpace(item.NewFileName))
            {
                return new UndoResult(false, "This history entry is incomplete and cannot be undone.");
            }

            string destinationVideo = Path.Combine(item.DestinationPath, item.NewFileName);
            string sourceVideo = Path.Combine(item.SourcePath, item.OriginalFileName);

            if (!File.Exists(destinationVideo))
                return new UndoResult(false, $"The organized file no longer exists:\n{destinationVideo}");

            if (File.Exists(sourceVideo))
                return new UndoResult(false, $"A file with the original name already exists:\n{sourceVideo}");

            int restored = 0;

            try
            {
                Directory.CreateDirectory(item.SourcePath);
                MoveFile(destinationVideo, sourceVideo);
                restored++;

                // Subtitles/NFO files were renamed alongside the video; map them back.
                foreach (string sidecar in Directory.EnumerateFiles(item.DestinationPath))
                {
                    if (!DestinationPlanner.TryGetSidecarRestoreName(
                            item.NewFileName, sidecar, item.OriginalFileName, out string restoredName))
                    {
                        continue;
                    }

                    string restoredPath = Path.Combine(item.SourcePath, restoredName);
                    if (File.Exists(restoredPath))
                        continue;

                    MoveFile(sidecar, restoredPath);
                    restored++;
                }

                CleanupFolders(item.DestinationPath);

                return new UndoResult(
                    true,
                    restored == 1
                        ? $"Restored '{item.OriginalFileName}'."
                        : $"Restored '{item.OriginalFileName}' and {restored - 1} sidecar file(s).",
                    restored);
            }
            catch (Exception ex)
            {
                return new UndoResult(false, $"Undo failed: {ex.Message}", restored);
            }
        }

        private static void MoveFile(string source, string destination)
        {
            if (DestinationPlanner.IsSameVolume(source, destination))
            {
                File.Move(source, destination);
                return;
            }

            File.Copy(source, destination, overwrite: false);
            File.Delete(source);
        }

        /// <summary>
        /// Removes the season/movie folder when it is now empty, and removes stray
        /// poster.jpg/synopsis.txt left behind. Never deletes unknown files.
        /// </summary>
        private static void CleanupFolders(string startFolder)
        {
            var libraryRoot = FindLibraryRoot(startFolder);
            if (libraryRoot == null)
                return;

            var current = new DirectoryInfo(startFolder);

            while (current != null &&
                   !string.Equals(current.FullName, libraryRoot.FullName, StringComparison.OrdinalIgnoreCase))
            {
                if (current.GetDirectories().Length > 0)
                    return;

                FileInfo[] files = current.GetFiles();

                if (files.Length > 0 && !files.All(IsExtrasFile))
                    return;

                foreach (FileInfo extras in files)
                    extras.Delete();

                DirectoryInfo? parent = current.Parent;
                current.Delete();
                current = parent;
            }
        }

        private static DirectoryInfo? FindLibraryRoot(string folder)
        {
            var current = new DirectoryInfo(folder);

            while (current != null)
            {
                if (current.Parent != null && LibraryRootNames.Contains(current.Name))
                    return current;

                current = current.Parent;
            }

            return null;
        }

        private static bool IsExtrasFile(FileInfo file) =>
            file.Name.Equals("poster.jpg", StringComparison.OrdinalIgnoreCase) ||
            file.Name.Equals("synopsis.txt", StringComparison.OrdinalIgnoreCase);
    }
}
