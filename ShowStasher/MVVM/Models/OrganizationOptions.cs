using System;
using System.Collections.Generic;
using System.Linq;

namespace ShowStasher.MVVM.Models
{
    /// <summary>What to do when the destination file already exists.</summary>
    public enum ConflictPolicy
    {
        Skip,
        Overwrite,
        Rename
    }

    /// <summary>A selectable conflict policy plus the text shown in settings.</summary>
    public sealed class ConflictPolicyOption
    {
        public ConflictPolicyOption(ConflictPolicy value, string displayName, string description)
        {
            Value = value;
            DisplayName = displayName;
            Description = description;
        }

        public ConflictPolicy Value { get; }
        public string DisplayName { get; }
        public string Description { get; }

        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// Live organization settings shared by the planner and the organizer, so the
    /// preview and the real transfer always use the same templates and policy.
    /// </summary>
    public sealed class OrganizationOptions
    {
        public const string DefaultMovieFolderTemplate = @"Movies\{bucket}\{title} ({year})";
        public const string DefaultSeriesFolderTemplate = @"TV Series\{bucket}\{title} ({year})\Season {season}";
        public const string DefaultMovieFileTemplate = @"{title}{ext}";
        public const string DefaultSeriesFileTemplate = @"{episode} - {episodeTitle}{ext}";

        public string MovieFolderTemplate { get; set; } = DefaultMovieFolderTemplate;
        public string SeriesFolderTemplate { get; set; } = DefaultSeriesFolderTemplate;
        public string MovieFileTemplate { get; set; } = DefaultMovieFileTemplate;
        public string SeriesFileTemplate { get; set; } = DefaultSeriesFileTemplate;

        public ConflictPolicy ConflictPolicy { get; set; } = ConflictPolicy.Skip;
    }

    /// <summary>
    /// A metadata provider choice the user already made for a filename title,
    /// stored so future runs do not ask again.
    /// </summary>
    public sealed class MetadataMatch
    {
        public string LookupKey { get; set; } = string.Empty;
        public string MediaType { get; set; } = string.Empty;
        public int ProviderId { get; set; }
        public string? Title { get; set; }
        public int? Year { get; set; }
        public DateTime UpdatedAt { get; set; }

        public string TypeLabel => string.Equals(MediaType, "movie", StringComparison.OrdinalIgnoreCase)
            ? "Movie"
            : "Series";

        public string DisplayName
        {
            get
            {
                string title = string.IsNullOrWhiteSpace(Title) ? LookupKey : Title!;
                return Year.HasValue ? $"{title} ({Year.Value})" : title;
            }
        }
    }
}
