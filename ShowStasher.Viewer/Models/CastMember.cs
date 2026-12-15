namespace ShowStasher.Viewer.Models
{
    public class CastMember
    {
        public int TmdbPersonId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Character { get; set; } = string.Empty;
        public string? ProfilePath { get; set; }

        public string ProfileUrl =>
            string.IsNullOrWhiteSpace(ProfilePath) ? string.Empty : $"https://image.tmdb.org/t/p/w185{ProfilePath}";

        public string DisplayCharacter => string.IsNullOrWhiteSpace(Character) ? string.Empty : $"as {Character}";
    }
}
