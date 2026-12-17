using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using ShowStasher.Viewer.Helpers;
using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.Services
{
    public sealed class LegacyMetadata
    {
        public string? Title { get; set; }
        public int? Year { get; set; }
        public string? Synopsis { get; set; }
        public string? Cast { get; set; }
        public int? Rating { get; set; }
        public string? Pg { get; set; }
        public string? PosterUrl { get; set; }
    }

    public sealed class MetadataMatchRecord
    {
        public string LookupKey { get; set; } = string.Empty;
        public string MediaType { get; set; } = string.Empty; // lower-case organiser vocabulary
        public int ProviderId { get; set; }
        public string? Title { get; set; }
        public int? Year { get; set; }
    }

    /// <summary>
    /// Viewer-owned match keyed by the exact library FOLDER (plus its
    /// discriminated IdentityKey: title+type+folder year+format hint). The
    /// shared MetadataMatches table is keyed by title+type only, so two
    /// same-name folders (different years, or animated vs live-action) clobber
    /// each other's row there; this table is the Viewer's authoritative record.
    /// </summary>
    public sealed class ViewerMatchRecord
    {
        public string FolderPath { get; set; } = string.Empty;
        public string IdentityKey { get; set; } = string.Empty;
        public string LookupKey { get; set; } = string.Empty;
        public string MediaType { get; set; } = string.Empty; // lower-case organiser vocabulary
        public int ProviderId { get; set; }
        public string? Title { get; set; }
        public int? Year { get; set; }
        public string? FormatHint { get; set; }
    }

    /// <summary>One cached API payload (person credits, watch providers, What's Hot snapshot).</summary>
    public sealed class ApiCacheEntry
    {
        public string Key { get; set; } = string.Empty;
        public string Json { get; set; } = string.Empty;
        public DateTime FetchedAt { get; set; }
    }

    /// <summary>
    /// Opens the SAME %APPDATA%\ShowStasher\ShowStasher.db as the organiser app.
    /// Reuses MediaMetadataCache / Settings / MetadataMatches reads, and adds
    /// DetailCache, LibraryIndex and PlaybackHistory (CREATE IF NOT EXISTS only).
    /// See /SCHEMA.md §4. Never drops or alters organiser tables.
    /// </summary>
    public class ViewerDbService
    {
        private static readonly string AppDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShowStasher");
        // "Database.db" is blocked at this exact path by some security products
        // (Bitdefender ATD flags the SQLite sidecar names), so use a distinct name.
        private static readonly string DbFile = Path.Combine(AppDataFolder, "ShowStasher.db");
        private static readonly string LegacyDbFile = Path.Combine(AppDataFolder, "Database.db");
        private static readonly TimeSpan DetailCacheTtl = TimeSpan.FromDays(30);

        private readonly string _connectionString;
        private readonly Action<string, string> _log;

        /// <summary>
        /// Copies an existing "Database.db" (and its WAL, if any) to the new
        /// file name the first time the Viewer runs after the rename.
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

                _log($"Migrated existing database to {Path.GetFileName(DbFile)}", "INFO");
            }
            catch (Exception ex)
            {
                _log($"Database migration skipped: {ex.Message}", "WARN");
            }
        }

        /// <summary>
        /// Enables WAL mode and verifies the connection is still usable. Returns
        /// false when a security filter leaves the WAL files unusable.
        /// </summary>
        private static bool TryEnableWal(SqliteConnection connection)
        {
            try
            {
                using var pragma = connection.CreateCommand();
                pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
                pragma.ExecuteNonQuery();

                using var probe = connection.CreateCommand();
                probe.CommandText = "SELECT count(*) FROM sqlite_master;";
                probe.ExecuteScalar();
                return true;
            }
            catch (SqliteException)
            {
                return false;
            }
        }

        public ViewerDbService(Action<string, string> log)
        {
            _log = log;
            Directory.CreateDirectory(AppDataFolder);
            MigrateLegacyDatabase();
            _connectionString = $"Data Source={DbFile}";

            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            // Prefer WAL. A security product can accept the pragma yet leave the
            // WAL unusable, so probe the connection and fall back to rollback
            // journal mode on a fresh connection if it is broken.
            if (!TryEnableWal(connection))
            {
                connection.Close();
                connection.Open();
                try
                {
                    using var fallback = connection.CreateCommand();
                    fallback.CommandText = "PRAGMA journal_mode=DELETE; PRAGMA busy_timeout=5000;";
                    fallback.ExecuteNonQuery();
                    _log("WAL unavailable; using rollback journal mode.", "WARN");
                }
                catch (SqliteException ex)
                {
                    _log($"Rollback journal mode unavailable: {ex.Message}", "WARN");
                }
            }

            var cmd = connection.CreateCommand();
            cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS MediaMetadataCache (
                Id INTEGER PRIMARY KEY AUTOINCREMENT, LookupKey TEXT, Title TEXT NOT NULL,
                Type TEXT NOT NULL, Year INTEGER, Synopsis TEXT, Cast TEXT, Rating INTEGER,
                PG TEXT, PosterUrl TEXT, Season INTEGER, Episode INTEGER, EpisodeTitle TEXT,
                UNIQUE(LookupKey, Type, Season, Episode));
            CREATE TABLE IF NOT EXISTS History (
                Id INTEGER PRIMARY KEY AUTOINCREMENT, OriginalFileName TEXT NOT NULL,
                NewFileName TEXT NOT NULL, SourcePath TEXT NOT NULL, DestinationPath TEXT NOT NULL,
                MovedAt TEXT NOT NULL, LookupKey TEXT, Type TEXT, Season INTEGER, Episode INTEGER);
            CREATE TABLE IF NOT EXISTS Settings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS MetadataMatches (
                LookupKey TEXT NOT NULL, MediaType TEXT NOT NULL, ProviderId INTEGER NOT NULL,
                Title TEXT, Year INTEGER, UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (LookupKey, MediaType));
            CREATE TABLE IF NOT EXISTS ViewerMetadataMatches (
                FolderPath TEXT PRIMARY KEY, IdentityKey TEXT NOT NULL, LookupKey TEXT,
                MediaType TEXT NOT NULL, ProviderId INTEGER NOT NULL,
                Title TEXT, Year INTEGER, FormatHint TEXT, UpdatedAt TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_ViewerMetadataMatches_IdentityKey
                ON ViewerMetadataMatches (IdentityKey);

            CREATE TABLE IF NOT EXISTS DetailCache (
                TmdbId INTEGER NOT NULL, MediaType TEXT NOT NULL, Json TEXT NOT NULL,
                FetchedAt TEXT NOT NULL, PRIMARY KEY (TmdbId, MediaType));
            CREATE TABLE IF NOT EXISTS LibraryIndex (
                FolderPath TEXT PRIMARY KEY, RootPath TEXT, LookupKey TEXT, Type TEXT,
                Title TEXT, Year INTEGER, ScannedAt TEXT);
            CREATE TABLE IF NOT EXISTS PlaybackHistory (
                Id INTEGER PRIMARY KEY AUTOINCREMENT, FolderPath TEXT NOT NULL,
                FilePath TEXT NOT NULL, PlayedAt TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS WatchLater (
                Key TEXT PRIMARY KEY, FolderPath TEXT, TmdbId INTEGER, MediaType TEXT,
                Title TEXT, Year INTEGER, Type TEXT, PosterUrl TEXT, AddedAt TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS WatchedHistory (
                FilePath TEXT PRIMARY KEY, FolderPath TEXT, TmdbId INTEGER, MediaType TEXT,
                Title TEXT, Type TEXT, Season INTEGER, Episode INTEGER,
                FinishedAt TEXT NOT NULL, DurationSeconds INTEGER, WatchedSeconds INTEGER);
            CREATE TABLE IF NOT EXISTS ApiCache (
                Key TEXT PRIMARY KEY, Json TEXT NOT NULL, FetchedAt TEXT NOT NULL);
            ";
            cmd.ExecuteNonQuery();

            // Migrations: later LibraryIndex columns (4K labelling, format hint)
            // on existing DBs.
            var inspect = connection.CreateCommand();
            inspect.CommandText = "PRAGMA table_info(LibraryIndex);";
            var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cols = inspect.ExecuteReader())
            {
                while (cols.Read())
                    existingColumns.Add(cols.GetString(1));
            }
            if (!existingColumns.Contains("Resolution"))
            {
                var alter = connection.CreateCommand();
                alter.CommandText = "ALTER TABLE LibraryIndex ADD COLUMN Resolution TEXT;";
                alter.ExecuteNonQuery();
            }
            if (!existingColumns.Contains("FormatHint"))
            {
                var alter = connection.CreateCommand();
                alter.CommandText = "ALTER TABLE LibraryIndex ADD COLUMN FormatHint TEXT;";
                alter.ExecuteNonQuery();
            }
        }

        private SqliteConnection OpenConnection()
        {
            var connection = new SqliteConnection(_connectionString);
            connection.Open();
            // Background enrichment writes constantly; wait briefly for the lock
            // instead of failing instantly (also keeps the window-placement save
            // on close from erroring out).
            using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA busy_timeout=5000;";
            pragma.ExecuteNonQuery();
            return connection;
        }

        /// <summary>Writes all five window-placement keys in one transaction (used on close).</summary>
        public void SaveWindowPlacementSync(double left, double top, double width, double height, bool maximized)
        {
            try
            {
                using var connection = OpenConnection();
                using var tx = connection.BeginTransaction();
                var values = new Dictionary<string, string>
                {
                    ["ViewerWindowLeft"] = left.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    ["ViewerWindowTop"] = top.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    ["ViewerWindowWidth"] = width.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    ["ViewerWindowHeight"] = height.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    ["ViewerWindowMaximized"] = maximized ? "true" : "false",
                };
                foreach (var (key, value) in values)
                {
                    var command = connection.CreateCommand();
                    command.Transaction = tx;
                    command.CommandText = @"
                        INSERT INTO Settings (Key, Value) VALUES (@key, @value)
                        ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;";
                    command.Parameters.AddWithValue("@key", key);
                    command.Parameters.AddWithValue("@value", value);
                    command.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch (Exception ex) { _log($"DB window placement save failed: {ex.Message}", "ERROR"); }
        }

        // ---------------- Settings (shared table) ----------------
        public async Task<string?> GetSettingAsync(string key)
        {
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "SELECT Value FROM Settings WHERE Key = @key";
                command.Parameters.AddWithValue("@key", key);
                var result = await command.ExecuteScalarAsync();
                return result?.ToString();
            }
            catch (Exception ex) { _log($"DB read setting '{key}' failed: {ex.Message}", "ERROR"); return null; }
        }

        /// <summary>Synchronous setting read for window placement restore during startup (before the async init finishes).</summary>
        public string? GetSettingSync(string key)
        {
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "SELECT Value FROM Settings WHERE Key = @key";
                command.Parameters.AddWithValue("@key", key);
                return command.ExecuteScalar()?.ToString();
            }
            catch (Exception ex) { _log($"DB read setting '{key}' failed: {ex.Message}", "ERROR"); return null; }
        }

        public void SaveSettingSync(string key, string value)
        {
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    INSERT INTO Settings (Key, Value) VALUES (@key, @value)
                    ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;";
                command.Parameters.AddWithValue("@key", key);
                command.Parameters.AddWithValue("@value", value);
                command.ExecuteNonQuery();
            }
            catch (Exception ex) { _log($"DB save setting '{key}' failed: {ex.Message}", "ERROR"); }
        }

        public async Task SaveSettingAsync(string key, string value)
        {
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    INSERT INTO Settings (Key, Value) VALUES (@key, @value)
                    ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;";
                command.Parameters.AddWithValue("@key", key);
                command.Parameters.AddWithValue("@value", value);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB save setting '{key}' failed: {ex.Message}", "ERROR"); }
        }

        // ---------------- Legacy organiser cache (read-only reuse) ----------------
        public async Task<LegacyMetadata?> GetLegacyMetadataAsync(string lookupKey, string type)
        {
            try
            {
                string key = TitleNormalizer.Normalize(lookupKey);
                string t = (type ?? string.Empty).Trim().ToLowerInvariant();
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    SELECT Title, Year, Synopsis, [Cast], Rating, PG, PosterUrl
                    FROM MediaMetadataCache
                    WHERE LookupKey = @key AND Type = @type
                    ORDER BY (PosterUrl IS NOT NULL AND PosterUrl <> '') DESC, Id DESC
                    LIMIT 1";
                command.Parameters.AddWithValue("@key", key);
                command.Parameters.AddWithValue("@type", t);
                using var reader = await command.ExecuteReaderAsync();
                if (!await reader.ReadAsync()) return null;
                return new LegacyMetadata
                {
                    Title = reader.IsDBNull(0) ? null : reader.GetString(0),
                    Year = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                    Synopsis = reader.IsDBNull(2) ? null : reader.GetString(2),
                    Cast = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Rating = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    Pg = reader.IsDBNull(5) ? null : reader.GetString(5),
                    PosterUrl = reader.IsDBNull(6) ? null : reader.GetString(6),
                };
            }
            catch (Exception ex) { _log($"DB legacy lookup failed for '{lookupKey}': {ex.Message}", "WARN"); return null; }
        }

        // ---------------- MetadataMatches (shared with organiser) ----------------
        public async Task<MetadataMatchRecord?> GetMetadataMatchAsync(string lookupKey, string mediaType)
        {
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    SELECT LookupKey, MediaType, ProviderId, Title, Year
                    FROM MetadataMatches WHERE LookupKey = @key AND MediaType = @type";
                command.Parameters.AddWithValue("@key", TitleNormalizer.Normalize(lookupKey));
                command.Parameters.AddWithValue("@type", (mediaType ?? string.Empty).Trim().ToLowerInvariant());
                using var reader = await command.ExecuteReaderAsync();
                if (!await reader.ReadAsync()) return null;
                return new MetadataMatchRecord
                {
                    LookupKey = reader.GetString(0),
                    MediaType = reader.GetString(1),
                    ProviderId = reader.GetInt32(2),
                    Title = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Year = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                };
            }
            catch (Exception ex) { _log($"DB match lookup failed: {ex.Message}", "WARN"); return null; }
        }

        public async Task SaveMetadataMatchAsync(string lookupKey, string mediaType, int providerId, string? title, int? year)
        {
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    INSERT INTO MetadataMatches (LookupKey, MediaType, ProviderId, Title, Year, UpdatedAt)
                    VALUES (@key, @type, @id, @title, @year, @updated)
                    ON CONFLICT(LookupKey, MediaType) DO UPDATE SET
                        ProviderId = excluded.ProviderId, Title = excluded.Title,
                        Year = excluded.Year, UpdatedAt = excluded.UpdatedAt;";
                command.Parameters.AddWithValue("@key", TitleNormalizer.Normalize(lookupKey));
                command.Parameters.AddWithValue("@type", (mediaType ?? string.Empty).Trim().ToLowerInvariant());
                command.Parameters.AddWithValue("@id", providerId);
                command.Parameters.AddWithValue("@title", title ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@year", year ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@updated", DateTime.UtcNow.ToString("o"));
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB save match failed: {ex.Message}", "WARN"); }
        }

        // ---------------- ViewerMetadataMatches (folder-exact, discriminated) ----------------
        /// <summary>All folder-specific matches (one bulk read for startup cache painting).</summary>
        public async Task<List<ViewerMatchRecord>> GetAllViewerMatchesAsync()
        {
            var results = new List<ViewerMatchRecord>();
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    SELECT FolderPath, IdentityKey, LookupKey, MediaType, ProviderId, Title, Year, FormatHint
                    FROM ViewerMetadataMatches";
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    results.Add(new ViewerMatchRecord
                    {
                        FolderPath = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                        IdentityKey = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        LookupKey = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        MediaType = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                        ProviderId = reader.GetInt32(4),
                        Title = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Year = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                        FormatHint = reader.IsDBNull(7) ? null : reader.GetString(7),
                    });
                }
            }
            catch (Exception ex) { _log($"DB viewer matches load failed: {ex.Message}", "WARN"); }
            return results;
        }

        /// <summary>Exact-folder match first, then the discriminated IdentityKey (survives a folder move to another root).</summary>
        public async Task<ViewerMatchRecord?> GetViewerMatchAsync(string folderPath, string identityKey)
        {
            try
            {
                using var connection = OpenConnection();
                const string sql = @"
                    SELECT FolderPath, IdentityKey, LookupKey, MediaType, ProviderId, Title, Year, FormatHint
                    FROM ViewerMetadataMatches WHERE FolderPath = @folder OR IdentityKey = @identity
                    ORDER BY (FolderPath = @folder) DESC LIMIT 1";
                var command = connection.CreateCommand();
                command.CommandText = sql;
                command.Parameters.AddWithValue("@folder", folderPath ?? string.Empty);
                command.Parameters.AddWithValue("@identity", identityKey ?? string.Empty);
                using var reader = await command.ExecuteReaderAsync();
                if (!await reader.ReadAsync()) return null;
                return new ViewerMatchRecord
                {
                    FolderPath = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                    IdentityKey = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    LookupKey = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    MediaType = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    ProviderId = reader.GetInt32(4),
                    Title = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Year = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    FormatHint = reader.IsDBNull(7) ? null : reader.GetString(7),
                };
            }
            catch (Exception ex) { _log($"DB viewer match lookup failed: {ex.Message}", "WARN"); return null; }
        }

        public async Task SaveViewerMatchAsync(string folderPath, string identityKey, string lookupKey,
            string mediaType, int providerId, string? title, int? year, string? formatHint)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) return;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    INSERT INTO ViewerMetadataMatches
                        (FolderPath, IdentityKey, LookupKey, MediaType, ProviderId, Title, Year, FormatHint, UpdatedAt)
                    VALUES (@folder, @identity, @key, @type, @id, @title, @year, @hint, @updated)
                    ON CONFLICT(FolderPath) DO UPDATE SET
                        IdentityKey = excluded.IdentityKey, LookupKey = excluded.LookupKey,
                        MediaType = excluded.MediaType, ProviderId = excluded.ProviderId,
                        Title = excluded.Title, Year = excluded.Year,
                        FormatHint = excluded.FormatHint, UpdatedAt = excluded.UpdatedAt;";
                command.Parameters.AddWithValue("@folder", folderPath);
                command.Parameters.AddWithValue("@identity", identityKey ?? string.Empty);
                command.Parameters.AddWithValue("@key", TitleNormalizer.Normalize(lookupKey));
                command.Parameters.AddWithValue("@type", (mediaType ?? string.Empty).Trim().ToLowerInvariant());
                command.Parameters.AddWithValue("@id", providerId);
                command.Parameters.AddWithValue("@title", title ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@year", year ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@hint", string.IsNullOrWhiteSpace(formatHint) ? (object)DBNull.Value : formatHint);
                command.Parameters.AddWithValue("@updated", DateTime.UtcNow.ToString("o"));
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB viewer match save failed: {ex.Message}", "WARN"); }
        }

        // ---------------- ApiCache (person credits / watch providers / What's Hot) ----------------
        public async Task<ApiCacheEntry?> GetApiCacheAsync(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "SELECT Key, Json, FetchedAt FROM ApiCache WHERE Key = @key";
                command.Parameters.AddWithValue("@key", key);
                using var reader = await command.ExecuteReaderAsync();
                if (!await reader.ReadAsync()) return null;
                DateTime fetched = DateTime.MinValue;
                string raw = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                if (DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var parsed))
                    fetched = parsed.ToUniversalTime();
                return new ApiCacheEntry
                {
                    Key = reader.GetString(0),
                    Json = reader.GetString(1),
                    FetchedAt = fetched,
                };
            }
            catch (Exception ex)
            {
                _log($"DB api cache read failed for '{key}': {ex.Message}", "WARN");
                return null;
            }
        }

        public async Task SaveApiCacheAsync(string key, string json)
        {
            if (string.IsNullOrWhiteSpace(key) || json == null) return;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    INSERT INTO ApiCache (Key, Json, FetchedAt) VALUES (@key, @json, @now)
                    ON CONFLICT(Key) DO UPDATE SET Json = excluded.Json, FetchedAt = excluded.FetchedAt;";
                command.Parameters.AddWithValue("@key", key);
                command.Parameters.AddWithValue("@json", json);
                command.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("o"));
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB api cache save failed for '{key}': {ex.Message}", "WARN"); }
        }

        // ---------------- DetailCache ----------------
        public async Task<TmdbDetail?> GetDetailCacheAsync(int tmdbId, string mediaType, bool allowStaleSchema = false)
        {
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "SELECT Json, FetchedAt FROM DetailCache WHERE TmdbId = @id AND MediaType = @type";
                command.Parameters.AddWithValue("@id", tmdbId);
                command.Parameters.AddWithValue("@type", mediaType);
                using var reader = await command.ExecuteReaderAsync();
                if (!await reader.ReadAsync()) return null;
                string fetched = reader.GetString(1);
                if (DateTime.TryParse(fetched, out var when) && DateTime.UtcNow - when.ToUniversalTime() > DetailCacheTtl)
                    return null;
                var detail = JsonConvert.DeserializeObject<TmdbDetail>(reader.GetString(0));
                // Schema v1 rows lack language/countries/keywords (anime + language
                // filtering needs them): treat as stale and refetch once - unless
                // the caller explicitly allows stale rows for instant startup paint
                // (genres/poster still apply; background enrichment upgrades them).
                if (detail != null && detail.SchemaVersion < 2 && !allowStaleSchema)
                    return null;
                return detail;
            }
            catch (Exception ex) { _log($"DB detail cache read failed: {ex.Message}", "WARN"); return null; }
        }

        public async Task SaveDetailCacheAsync(TmdbDetail detail)
        {
            if (detail == null || detail.TmdbId == 0) return;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    INSERT INTO DetailCache (TmdbId, MediaType, Json, FetchedAt)
                    VALUES (@id, @type, @json, @now)
                    ON CONFLICT(TmdbId, MediaType) DO UPDATE SET Json = excluded.Json, FetchedAt = excluded.FetchedAt;";
                command.Parameters.AddWithValue("@id", detail.TmdbId);
                command.Parameters.AddWithValue("@type", detail.MediaType);
                command.Parameters.AddWithValue("@json", JsonConvert.SerializeObject(detail));
                command.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("o"));
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB detail cache save failed: {ex.Message}", "WARN"); }
        }

        // ---------------- LibraryIndex ----------------
        public async Task SaveLibraryIndexAsync(IReadOnlyList<LibraryTitle> titles)
        {
            try
            {
                using var connection = OpenConnection();
                using var tx = connection.BeginTransaction();
                var roots = titles.Select(t => t.RootPath).Distinct().ToList();
                foreach (string root in roots)
                {
                    var del = connection.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM LibraryIndex WHERE RootPath = @root";
                    del.Parameters.AddWithValue("@root", root);
                    del.ExecuteNonQuery();
                }
                string now = DateTime.UtcNow.ToString("o");
                foreach (var t in titles)
                {
                    var cmd = connection.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        INSERT OR REPLACE INTO LibraryIndex
                        (FolderPath, RootPath, LookupKey, Type, Title, Year, ScannedAt, Resolution, FormatHint)
                        VALUES (@folder, @root, @key, @type, @title, @year, @now, @res, @format)";
                    cmd.Parameters.AddWithValue("@folder", t.FolderPath);
                    cmd.Parameters.AddWithValue("@root", t.RootPath);
                    cmd.Parameters.AddWithValue("@key", t.LookupKey);
                    cmd.Parameters.AddWithValue("@type", t.Type);
                    cmd.Parameters.AddWithValue("@title", t.ParsedTitleOrFolder());
                    cmd.Parameters.AddWithValue("@year", t.ParsedYear ?? t.Year ?? (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@res", string.IsNullOrWhiteSpace(t.ResolutionLabel) ? (object)DBNull.Value : t.ResolutionLabel);
                    cmd.Parameters.AddWithValue("@format", string.IsNullOrWhiteSpace(t.FormatHint) ? (object)DBNull.Value : t.FormatHint);
                    cmd.Parameters.AddWithValue("@now", now);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch (Exception ex) { _log($"DB library index save failed: {ex.Message}", "WARN"); }
        }

        public async Task<List<LibraryTitle>> LoadLibraryIndexAsync()
        {
            var results = new List<LibraryTitle>();
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "SELECT FolderPath, RootPath, LookupKey, Type, Title, Year, Resolution, FormatHint FROM LibraryIndex ORDER BY Title";
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string folder = reader.GetString(0);
                    if (!Directory.Exists(folder)) continue;
                    string storedTitle = reader.IsDBNull(4) ? Path.GetFileName(folder) : reader.GetString(4);
                    string folderName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    string formatHint = reader.IsDBNull(7) ? string.Empty : reader.GetString(7);
                    var title = new LibraryTitle
                    {
                        FolderPath = folder,
                        RootPath = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        LookupKey = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        Type = reader.IsDBNull(3) ? "Movie" : reader.GetString(3),
                        FolderTitle = string.IsNullOrWhiteSpace(folderName) ? storedTitle : folderName,
                        Title = storedTitle,
                        ParsedTitle = storedTitle,
                        Year = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                        ResolutionLabel = reader.FieldCount > 6 && !reader.IsDBNull(6) ? reader.GetString(6) : string.Empty,
                        FormatHint = formatHint,
                    };
                    title.ParsedYear = title.Year;
                    results.Add(title);
                }
            }
            catch (Exception ex) { _log($"DB library index load failed: {ex.Message}", "WARN"); }
            return results;
        }

        // ---------------- Watched history (MPC-HC tracking) ----------------
        public async Task<List<WatchedItem>> GetWatchedAsync()
        {
            var results = new List<WatchedItem>();
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    SELECT FilePath, FolderPath, TmdbId, MediaType, Title, Type, Season, Episode,
                           FinishedAt, DurationSeconds, WatchedSeconds
                    FROM WatchedHistory ORDER BY FinishedAt DESC";
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    results.Add(new WatchedItem
                    {
                        FilePath = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                        FolderPath = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        TmdbId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                        MediaType = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                        Title = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                        Type = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                        Season = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                        Episode = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                        FinishedAt = reader.IsDBNull(8) || !DateTime.TryParse(reader.GetString(8), out var fin) ? DateTime.MinValue : fin,
                        DurationSeconds = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                        WatchedSeconds = reader.IsDBNull(10) ? null : reader.GetInt32(10),
                    });
                }
            }
            catch (Exception ex) { _log($"DB watched load failed: {ex.Message}", "WARN"); }
            return results;
        }

        public async Task RecordWatchedAsync(WatchedItem item)
        {
            if (string.IsNullOrWhiteSpace(item.FilePath)) return;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    INSERT OR REPLACE INTO WatchedHistory
                    (FilePath, FolderPath, TmdbId, MediaType, Title, Type, Season, Episode,
                     FinishedAt, DurationSeconds, WatchedSeconds)
                    VALUES (@file, @folder, @tmdb, @mt, @title, @type, @season, @ep,
                            @finished, @duration, @watched)";
                command.Parameters.AddWithValue("@file", item.FilePath);
                command.Parameters.AddWithValue("@folder", string.IsNullOrEmpty(item.FolderPath) ? (object)DBNull.Value : item.FolderPath);
                command.Parameters.AddWithValue("@tmdb", item.TmdbId ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@mt", string.IsNullOrEmpty(item.MediaType) ? (object)DBNull.Value : item.MediaType);
                command.Parameters.AddWithValue("@title", item.Title ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@type", string.IsNullOrEmpty(item.Type) ? (object)DBNull.Value : item.Type);
                command.Parameters.AddWithValue("@season", item.Season ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@ep", item.Episode ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@finished", (item.FinishedAt == DateTime.MinValue ? DateTime.UtcNow : item.FinishedAt).ToString("o"));
                command.Parameters.AddWithValue("@duration", item.DurationSeconds ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@watched", item.WatchedSeconds ?? (object)DBNull.Value);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB watched record failed: {ex.Message}", "WARN"); }
        }

        /// <summary>Removes Play-button history rows for a file (called when a watch finishes).</summary>
        public async Task DeletePlaybackHistoryAsync(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM PlaybackHistory WHERE FilePath = @file";
                command.Parameters.AddWithValue("@file", filePath);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB playback-history delete failed: {ex.Message}", "WARN"); }
        }

        public async Task DeleteWatchedAsync(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM WatchedHistory WHERE FilePath = @file";
                command.Parameters.AddWithValue("@file", filePath);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB watched delete failed: {ex.Message}", "WARN"); }
        }

        public async Task DeleteWatchedByFolderAsync(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) return;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM WatchedHistory WHERE FolderPath = @folder";
                command.Parameters.AddWithValue("@folder", folderPath);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB watched-folder delete failed: {ex.Message}", "WARN"); }
        }

        // ---------------- Playback history ----------------
        public async Task RecordPlaybackAsync(string folderPath, string filePath)
        {
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "INSERT INTO PlaybackHistory (FolderPath, FilePath, PlayedAt) VALUES (@f, @p, @now)";
                command.Parameters.AddWithValue("@f", folderPath);
                command.Parameters.AddWithValue("@p", filePath);
                command.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("o"));
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB playback record failed: {ex.Message}", "WARN"); }
        }

        // ---------------- Watch Later ----------------
        public async Task<List<WatchLaterItem>> GetWatchLaterAsync()
        {
            var results = new List<WatchLaterItem>();
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    SELECT Key, FolderPath, TmdbId, MediaType, Title, Year, Type, PosterUrl, AddedAt
                    FROM WatchLater ORDER BY AddedAt DESC";
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    results.Add(new WatchLaterItem
                    {
                        Key = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                        FolderPath = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        TmdbId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                        MediaType = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                        Title = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                        Year = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                        Type = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                        PosterUrl = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                        AddedAt = reader.IsDBNull(8) || !DateTime.TryParse(reader.GetString(8), out var added) ? DateTime.MinValue : added,
                    });
                }
            }
            catch (Exception ex) { _log($"DB watch-later load failed: {ex.Message}", "WARN"); }
            return results;
        }

        public async Task<bool> IsInWatchLaterAsync(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM WatchLater WHERE Key = @key";
                command.Parameters.AddWithValue("@key", key);
                var result = await command.ExecuteScalarAsync();
                return Convert.ToInt32(result) > 0;
            }
            catch (Exception ex) { _log($"DB watch-later check failed: {ex.Message}", "WARN"); return false; }
        }

        public async Task AddWatchLaterAsync(WatchLaterItem item)
        {
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    INSERT OR REPLACE INTO WatchLater
                    (Key, FolderPath, TmdbId, MediaType, Title, Year, Type, PosterUrl, AddedAt)
                    VALUES (@key, @folder, @tmdb, @mt, @title, @year, @type, @poster, @added)";
                command.Parameters.AddWithValue("@key", item.Key);
                command.Parameters.AddWithValue("@folder", string.IsNullOrEmpty(item.FolderPath) ? (object)DBNull.Value : item.FolderPath);
                command.Parameters.AddWithValue("@tmdb", item.TmdbId ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@mt", string.IsNullOrEmpty(item.MediaType) ? (object)DBNull.Value : item.MediaType);
                command.Parameters.AddWithValue("@title", item.Title ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@year", item.Year ?? (object)DBNull.Value);
                command.Parameters.AddWithValue("@type", string.IsNullOrEmpty(item.Type) ? (object)DBNull.Value : item.Type);
                command.Parameters.AddWithValue("@poster", string.IsNullOrEmpty(item.PosterUrl) ? (object)DBNull.Value : item.PosterUrl);
                command.Parameters.AddWithValue("@added", (item.AddedAt == DateTime.MinValue ? DateTime.UtcNow : item.AddedAt).ToString("o"));
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB watch-later add failed: {ex.Message}", "WARN"); }
        }

        public async Task RemoveWatchLaterAsync(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM WatchLater WHERE Key = @key";
                command.Parameters.AddWithValue("@key", key);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception ex) { _log($"DB watch-later remove failed: {ex.Message}", "WARN"); }
        }

        public async Task<List<string>> GetContinueWatchingFoldersAsync(int take = 24)
        {
            var folders = new List<string>();
            try
            {
                using var connection = OpenConnection();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    SELECT FolderPath FROM PlaybackHistory
                    GROUP BY FolderPath ORDER BY MAX(PlayedAt) DESC LIMIT @take";
                command.Parameters.AddWithValue("@take", take);
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    folders.Add(reader.GetString(0));
            }
            catch (Exception ex) { _log($"DB continue-watching failed: {ex.Message}", "WARN"); }
            return folders;
        }
    }
}
