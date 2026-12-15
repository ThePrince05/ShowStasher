namespace ShowStasher.Viewer.Models
{
    // Copied from ShowStasher/MVVM/Models/ParsedMediaInfo.cs so the copied
    // FilenameParser keeps working unchanged. See /SCHEMA.md §3.
    public class ParsedMediaInfo
    {
        public string Title { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty; // Movie, Series
        public int? Year { get; set; }
        public int? Season { get; set; }
        public int? Episode { get; set; }
    }
}
