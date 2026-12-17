using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using ShowStasher.MVVM.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static ShowStasher.MVVM.ViewModels.MainViewModel;

namespace ShowStasher.Services
{

    public class SqliteDbService
    {
        private readonly Action<string, AppLogLevel> _log;
        private static readonly string AppDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ShowStasher");

        // "Database.db" is blocked at this exact path by some security products
        // (Bitdefender ATD flags the SQLite sidecar names), so use a distinct name.
        private static readonly string DbFile = Path.Combine(AppDataFolder, "ShowStasher.db");
        private static readonly string LegacyDbFile = Path.Combine(AppDataFolder, "Database.db");
        private readonly string ConnectionString;

        /// <summary>
        /// Copies an existing "Database.db" (and its WAL, if any) to the new
        /// file name the first time the app runs after the rename.
        /// </summary>
        private void MigrateLegacyDatabase()
        {
            try
            {
                if (File.Exists(DbFile) || !File.Exists(LegacyDbFile))
                {
                    return;
                }

                File.Copy(LegacyDbFile, DbFile);
                var legacyWal = LegacyDbFile + "-wal";
                if (File.Exists(legacyWal))
                {
                    File.Copy(legacyWal, DbFile + "-wal");
                }

                _log($"Migrated existing database to {Path.GetFileName(DbFile)}", AppLogLevel.Info);
            }
            catch (Exception ex)
            {
                _log($"Database migration skipped: {ex.Message}", AppLogLevel.Warning);
            }
        }

        public SqliteDbService(Action<string, AppLogLevel> log)
        {
            _log = log;

            // Ensure the directory exists
            if (!Directory.Exists(AppDataFolder))
            {
                Directory.CreateDirectory(AppDataFolder);
            }

            MigrateLegacyDatabase();

            ConnectionString = $"Data Source={DbFile}";

            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();

            var tableCmd = connection.CreateCommand();
            tableCmd.CommandText =
            @"
            CREATE TABLE IF NOT EXISTS MediaMetadataCache (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            LookupKey TEXT,
            Title TEXT NOT NULL,
            Type TEXT NOT NULL,
            Year INTEGER,
            Synopsis TEXT,
            Cast TEXT,
            Rating INTEGER,
            PG TEXT,
            PosterUrl TEXT,
            Season INTEGER,
            Episode INTEGER,
            EpisodeTitle TEXT,
            UNIQUE(LookupKey, Type, Season, Episode)
            );

            CREATE TABLE IF NOT EXISTS History (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            OriginalFileName TEXT NOT NULL,
            NewFileName TEXT NOT NULL,
            SourcePath TEXT NOT NULL,
            DestinationPath TEXT NOT NULL,
            MovedAt TEXT NOT NULL,
            LookupKey TEXT,
            Type TEXT,
            Season INTEGER,
            Episode INTEGER
            );

            CREATE TABLE IF NOT EXISTS Settings (
            Key TEXT PRIMARY KEY,
            Value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS MetadataMatches (
            LookupKey TEXT NOT NULL,
            MediaType TEXT NOT NULL,
            ProviderId INTEGER NOT NULL,
            Title TEXT,
            Year INTEGER,
            UpdatedAt TEXT NOT NULL,
            PRIMARY KEY (LookupKey, MediaType)
            );
            ";
            tableCmd.ExecuteNonQuery();

        }

        public async Task<MediaMetadata?> GetCachedMetadataAsync(string lookupKey, string type, int? year = null, int? season = null, int? episode = null)
        {
            try
            {
                string normalizedLookupKey = NormalizeTitleKey(lookupKey);
                type = type.Trim().ToLowerInvariant();
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                var selectCmd = connection.CreateCommand();
                selectCmd.CommandText =
                @"
                SELECT LookupKey, Title, Type, Year, Synopsis, [Cast], Rating, PG, PosterUrl, Season, Episode, EpisodeTitle
                FROM MediaMetadataCache
                WHERE LookupKey = $lookupKey AND Type = $type
                      AND Season = $season AND Episode = $episode
                ";

                int seasonValue = season ?? SentinelValue;
                int episodeValue = episode ?? SentinelValue;

                selectCmd.Parameters.AddWithValue("$lookupKey", normalizedLookupKey);
                selectCmd.Parameters.AddWithValue("$type", type);
                selectCmd.Parameters.AddWithValue("$year", year ?? (object)DBNull.Value);
                selectCmd.Parameters.AddWithValue("$season", seasonValue);
                selectCmd.Parameters.AddWithValue("$episode", episodeValue);

                using var reader = await selectCmd.ExecuteReaderAsync();

                if (await reader.ReadAsync())
                {

                    return new MediaMetadata
                    {
                        LookupKey = reader.IsDBNull(0) ? null : reader.GetString(0),
                        Title = reader.IsDBNull(1) ? null : reader.GetString(1),
                        Type = reader.GetString(2),
                        Year = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                        Synopsis = reader.IsDBNull(4) ? null : reader.GetString(4),
                        Cast = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Rating = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                        PG = reader.IsDBNull(7) ? null : reader.GetString(7),
                        PosterUrl = reader.IsDBNull(8) ? null : reader.GetString(8),
                        Season = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                        Episode = reader.IsDBNull(10) ? null : reader.GetInt32(10),
                        EpisodeTitle = reader.IsDBNull(11) ? null : reader.GetString(11),
                    };
                }

                return null;
            }
            catch (Exception ex)
            {
                _log($"Database error reading cached metadata for '{lookupKey}': {ex.Message}", AppLogLevel.Error);
                return null;
            }
        }

        private const int SentinelValue = -1;


        public async Task SaveMetadataAsync(string lookupKey, MediaMetadata metadata)
        {
            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                int seasonValue = metadata.Season ?? SentinelValue;
                int episodeValue = metadata.Episode ?? SentinelValue;

                var insertCmd = connection.CreateCommand();
                insertCmd.CommandText =
                @"
                INSERT OR REPLACE INTO MediaMetadataCache 
                (LookupKey, Title, Type, Year, Synopsis, Rating, PG, PosterUrl, Season, Episode, EpisodeTitle, Cast)
                VALUES
                ($lookupKey, $title, $type, $year, $synopsis, $rating, $pg, $posterUrl, $season, $episode, $episodeTitle, $cast)
                ";

                insertCmd.Parameters.AddWithValue("$lookupKey", lookupKey);
                insertCmd.Parameters.AddWithValue("$title", metadata.Title ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("$type", metadata.Type.Trim().ToLowerInvariant());
                insertCmd.Parameters.AddWithValue("$year", metadata.Year ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("$synopsis", metadata.Synopsis ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("$cast", metadata.Cast ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("$rating", metadata.Rating ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("$pg", metadata.PG ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("$posterUrl", metadata.PosterUrl ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("$season", seasonValue);
                insertCmd.Parameters.AddWithValue("$episode", episodeValue);
                insertCmd.Parameters.AddWithValue("$episodeTitle", metadata.EpisodeTitle ?? (object)DBNull.Value);

                await insertCmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _log($"Database error saving metadata for '{metadata.Title}': {ex.Message}", AppLogLevel.Error);
            }
        }

        public async Task SaveMoveHistoryAsync(MoveHistory history)
        {
            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                string sql = @"
    INSERT INTO History 
        (OriginalFileName, NewFileName, SourcePath, DestinationPath, MovedAt, LookupKey, Type, Season, Episode)
    VALUES 
        (@OriginalFileName, @NewFileName, @SourcePath, @DestinationPath, @MovedAt, @LookupKey, @Type, @Season, @Episode);";

                using var command = new SqliteCommand(sql, connection);
                command.Parameters.AddWithValue("@OriginalFileName", history.OriginalFileName);
                command.Parameters.AddWithValue("@NewFileName", history.NewFileName);
                command.Parameters.AddWithValue("@SourcePath", history.SourcePath);
                command.Parameters.AddWithValue("@DestinationPath", history.DestinationPath);
                command.Parameters.AddWithValue("@MovedAt", history.MovedAt.ToString("o")); // ISO format
                command.Parameters.AddWithValue("@LookupKey", history.LookupKey ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@Type", history.Type ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@Season", history.Season ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@Episode", history.Episode ?? (object)DBNull.Value);

                await command.ExecuteNonQueryAsync();

                // Capture the row id so batch undo can delete exactly this history row.
                using (var idCommand = new SqliteCommand("SELECT last_insert_rowid();", connection))
                {
                    object? insertedId = await idCommand.ExecuteScalarAsync();
                    if (insertedId != null && insertedId != DBNull.Value)
                        history.Id = Convert.ToInt32(insertedId);
                }

            }
            catch (Exception ex)
            {
                _log($"Database error saving move history for '{history.NewFileName}': {ex.Message}", AppLogLevel.Error);
            }
        }

        /// <summary>
        /// Deletes a single history row without touching the metadata cache.
        /// Used when a move is undone (the cache should remain warm).
        /// </summary>
        public async Task DeleteMoveHistoryRecordAsync(int id)
        {
            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                using var command = new SqliteCommand("DELETE FROM History WHERE Id = @id", connection);
                command.Parameters.AddWithValue("@id", id);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _log($"Database error deleting history record {id}: {ex.Message}", AppLogLevel.Error);
            }
        }

        public Task DeleteMoveHistoryAsync(MoveHistory item)
        {
            if (item == null) return Task.CompletedTask;

            return Task.Run(() =>
            {
                try
                {
                    using var connection = new SqliteConnection(ConnectionString);
                    connection.Open();

                    using var transaction = connection.BeginTransaction();

                    // 1. Delete the specific tracking entry from History
                    using var command = new SqliteCommand("DELETE FROM History WHERE Id = @id", connection, transaction);
                    command.Parameters.AddWithValue("@id", item.Id);
                    command.ExecuteNonQuery();

                    // 2. Cascade delete ALL records sharing this lookup key and type from the cache
                    if (!string.IsNullOrEmpty(item.LookupKey) && !string.IsNullOrEmpty(item.Type))
                    {
                        // Ensure keys are safely normalized to guarantee database matching
                        string normalizedLookupKey = NormalizeTitleKey(item.LookupKey);
                        string normalizedType = item.Type.Trim().ToLowerInvariant();

                        // 🌟 CHANGED: Removed 'Season = @season' and 'Episode = @episode' filters
                        using var cacheCmd = new SqliteCommand(@"
                    DELETE FROM MediaMetadataCache 
                    WHERE LookupKey = @lookupKey 
                      AND Type = @type", connection, transaction);

                        cacheCmd.Parameters.AddWithValue("@lookupKey", normalizedLookupKey);
                        cacheCmd.Parameters.AddWithValue("@type", normalizedType);

                        cacheCmd.ExecuteNonQuery();
                    }

                    transaction.Commit();
                }
                catch (Exception ex)
                {
                    _log($"Database error deleting history: {ex.Message}", AppLogLevel.Error);
                }
            });
        }

        public Task ClearAllHistoryAsync()
        {
            return Task.Run(() =>
            {
                try
                {
                    using var connection = new SqliteConnection(ConnectionString);
                    connection.Open();

                    using var transaction = connection.BeginTransaction();

                    using var command = new SqliteCommand("DELETE FROM History", connection, transaction);
                    command.ExecuteNonQuery();

                    using var cacheCommand = new SqliteCommand("DELETE FROM MediaMetadataCache", connection, transaction);
                    cacheCommand.ExecuteNonQuery();

                    transaction.Commit();
                }
                catch (Exception ex)
                {
                    _log($"Database error clearing history: {ex.Message}", AppLogLevel.Error);
                }
            });
        }

        public async Task<List<MoveHistory>> GetAllMoveHistoryAsync()
        {
            var list = new List<MoveHistory>();
            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                var sql = "SELECT * FROM History ORDER BY MovedAt DESC";
                using var command = new SqliteCommand(sql, connection);
                using var reader = await command.ExecuteReaderAsync();

                // Cache column indexes for safer, faster reading
                int idOrd = reader.GetOrdinal("Id");
                int origOrd = reader.GetOrdinal("OriginalFileName");
                int newOrd = reader.GetOrdinal("NewFileName");
                int srcOrd = reader.GetOrdinal("SourcePath");
                int destOrd = reader.GetOrdinal("DestinationPath");
                int movedOrd = reader.GetOrdinal("MovedAt");
                int lookupOrd = reader.GetOrdinal("LookupKey");
                int typeOrd = reader.GetOrdinal("Type");
                int seasonOrd = reader.GetOrdinal("Season");
                int epOrd = reader.GetOrdinal("Episode");

                while (await reader.ReadAsync())
                {
                    list.Add(new MoveHistory
                    {
                        Id = reader.GetInt32(idOrd),
                        OriginalFileName = reader.IsDBNull(origOrd) ? null : reader.GetString(origOrd),
                        NewFileName = reader.IsDBNull(newOrd) ? null : reader.GetString(newOrd),
                        SourcePath = reader.IsDBNull(srcOrd) ? null : reader.GetString(srcOrd),
                        DestinationPath = reader.IsDBNull(destOrd) ? null : reader.GetString(destOrd),
                        MovedAt = DateTime.Parse(reader.IsDBNull(movedOrd) ? DateTime.MinValue.ToString() : reader.GetString(movedOrd)),

                        // 🌟 FIX: Cleanly keep strings as null if the database value is null
                        LookupKey = reader.IsDBNull(lookupOrd) ? null : reader.GetString(lookupOrd),
                        Type = reader.IsDBNull(typeOrd) ? null : reader.GetString(typeOrd),

                        Season = reader.IsDBNull(seasonOrd) ? null : reader.GetInt32(seasonOrd),
                        Episode = reader.IsDBNull(epOrd) ? null : reader.GetInt32(epOrd)
                    });
                }

                return list;
            }
            catch (Exception ex)
            {
                _log($"Database error loading move history: {ex.Message}", AppLogLevel.Error);
                return list;
            }
        }

        // ------------------------------------------------------------------
        // Persisted metadata matches (user-approved TMDb choices)
        // ------------------------------------------------------------------

        public async Task<MetadataMatch?> GetMetadataMatchAsync(string lookupKey, string mediaType)
        {
            try
            {
                string key = NormalizeTitleKey(lookupKey);
                string type = mediaType.Trim().ToLowerInvariant();

                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                using var command = new SqliteCommand(
                    @"SELECT LookupKey, MediaType, ProviderId, Title, Year, UpdatedAt
                      FROM MetadataMatches
                      WHERE LookupKey = @key AND MediaType = @type", connection);

                command.Parameters.AddWithValue("@key", key);
                command.Parameters.AddWithValue("@type", type);

                using var reader = await command.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return null;

                return new MetadataMatch
                {
                    LookupKey = reader.GetString(0),
                    MediaType = reader.GetString(1),
                    ProviderId = reader.GetInt32(2),
                    Title = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Year = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    UpdatedAt = DateTime.TryParse(reader.GetString(5), out var updated) ? updated : DateTime.UtcNow
                };
            }
            catch (Exception ex)
            {
                _log($"Database error loading saved match: {ex.Message}", AppLogLevel.Error);
                return null;
            }
        }

        public async Task SaveMetadataMatchAsync(MetadataMatch match)
        {
            try
            {
                string key = NormalizeTitleKey(match.LookupKey);
                string type = match.MediaType.Trim().ToLowerInvariant();

                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                using var command = new SqliteCommand(
                    @"INSERT INTO MetadataMatches (LookupKey, MediaType, ProviderId, Title, Year, UpdatedAt)
                      VALUES (@key, @type, @id, @title, @year, @updated)
                      ON CONFLICT(LookupKey, MediaType) DO UPDATE SET
                          ProviderId = excluded.ProviderId,
                          Title = excluded.Title,
                          Year = excluded.Year,
                          UpdatedAt = excluded.UpdatedAt;", connection);

                command.Parameters.AddWithValue("@key", key);
                command.Parameters.AddWithValue("@type", type);
                command.Parameters.AddWithValue("@id", match.ProviderId);
                command.Parameters.AddWithValue("@title", match.Title ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@year", match.Year ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@updated", DateTime.UtcNow.ToString("o"));

                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _log($"Database error saving match for '{match.LookupKey}': {ex.Message}", AppLogLevel.Error);
            }
        }

        public async Task<List<MetadataMatch>> GetAllMetadataMatchesAsync()
        {
            var list = new List<MetadataMatch>();

            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                using var command = new SqliteCommand(
                    @"SELECT LookupKey, MediaType, ProviderId, Title, Year, UpdatedAt
                      FROM MetadataMatches
                      ORDER BY Title COLLATE NOCASE, LookupKey", connection);

                using var reader = await command.ExecuteReaderAsync();

                while (await reader.ReadAsync())
                {
                    list.Add(new MetadataMatch
                    {
                        LookupKey = reader.GetString(0),
                        MediaType = reader.GetString(1),
                        ProviderId = reader.GetInt32(2),
                        Title = reader.IsDBNull(3) ? null : reader.GetString(3),
                        Year = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                        UpdatedAt = DateTime.TryParse(reader.GetString(5), out var updated) ? updated : DateTime.UtcNow
                    });
                }
            }
            catch (Exception ex)
            {
                _log($"Database error loading saved matches: {ex.Message}", AppLogLevel.Error);
            }

            return list;
        }

        public async Task DeleteMetadataMatchAsync(string lookupKey, string mediaType)
        {
            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                using var command = new SqliteCommand(
                    "DELETE FROM MetadataMatches WHERE LookupKey = @key AND MediaType = @type", connection);

                command.Parameters.AddWithValue("@key", NormalizeTitleKey(lookupKey));
                command.Parameters.AddWithValue("@type", mediaType.Trim().ToLowerInvariant());

                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _log($"Database error deleting saved match: {ex.Message}", AppLogLevel.Error);
            }
        }

        public async Task ClearMetadataMatchesAsync()
        {
            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                using var command = new SqliteCommand("DELETE FROM MetadataMatches", connection);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _log($"Database error clearing saved matches: {ex.Message}", AppLogLevel.Error);
            }
        }

        private string NormalizeTitleKey(string title)
        {
            return Regex.Replace(title.ToLowerInvariant(), @"[^\w\s]", "") // remove punctuation
                        .Trim(); // remove surrounding whitespace
        }

        public async Task<string?> GetSettingAsync(string key)
        {
            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                var command = connection.CreateCommand();
                command.CommandText = "SELECT Value FROM Settings WHERE Key = @key";
                command.Parameters.AddWithValue("@key", key);

                var result = await command.ExecuteScalarAsync();
                return result?.ToString();
            }
            catch (Exception ex)
            {
                _log($"Database error reading setting '{key}': {ex.Message}", AppLogLevel.Error);
                return null;
            }
        }

        public async Task SaveOrUpdateSettingAsync(string key, string value)
        {
            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                await connection.OpenAsync();

                var command = connection.CreateCommand();
                    command.CommandText = @"
                INSERT INTO Settings (Key, Value)
                VALUES (@key, @value)
                ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
             ";

                command.Parameters.AddWithValue("@key", key);
                command.Parameters.AddWithValue("@value", value);

                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _log($"Database error saving setting '{key}': {ex.Message}", AppLogLevel.Error);
            }
        }


    }
}
