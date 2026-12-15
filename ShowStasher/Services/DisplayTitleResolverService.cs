using ShowStasher.MVVM.Models;
using System;
using System.Threading.Tasks;

namespace ShowStasher.Services
{
    public class DisplayTitleResolverService
    {
        private readonly TMDbService? _tmdbService;
        private readonly JikanService _jikanService;

        public DisplayTitleResolverService(TMDbService? tmdbService, JikanService jikanService)
        {
            _tmdbService = tmdbService;
            _jikanService = jikanService;
        }

        public async Task<string> ResolveDisplayTitleAsync(ParsedMediaInfo parsed, bool isOfflineMode)
        {
            if (isOfflineMode || string.IsNullOrWhiteSpace(parsed?.Title))
                return parsed?.Title ?? string.Empty;

            if (parsed.Type?.Equals("Anime", StringComparison.OrdinalIgnoreCase) == true)
            {
                var animeTitle = await _jikanService.GetDisplayTitleAsync(parsed.Title, parsed.Year);
                if (!string.IsNullOrWhiteSpace(animeTitle))
                    return animeTitle;
            }
            else
            {
                var tmdbTitle = _tmdbService != null
                    ? await _tmdbService.GetDisplayTitleAsync(parsed.Title, parsed.Type, parsed.Year)
                    : null;

                if (!string.IsNullOrWhiteSpace(tmdbTitle))
                    return tmdbTitle;
            }

            return parsed.Title;
        }
    }
}
