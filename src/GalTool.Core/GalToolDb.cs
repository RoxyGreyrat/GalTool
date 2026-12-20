using GalTool.Core.Services.Metadata;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using GalTool.Core.Models;
using Microsoft.Data.Sqlite;

namespace GalTool.Core.Data;

public sealed class GalToolDb
{
    private readonly string _connectionString;
    private readonly string _defaultRules;
    public string DataDirectory { get; }
    private static readonly JsonSerializerOptions Storage = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver().WithAddedModifier(info =>
        {
            if (info.Type == typeof(GameItem))
                info.Properties.Remove(info.Properties.Single(p => p.Name == nameof(GameItem.IsRunning)));
        })
    };

    public GalToolDb(string dataDir)
    {
        var directory = Directory.CreateDirectory(dataDir).FullName;
        DataDirectory = directory;
        _defaultRules = Path.Combine(directory, "rules");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "galtool.db"), ForeignKeys = true
        }.ToString();

        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS games (id TEXT PRIMARY KEY, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS settings (id INTEGER PRIMARY KEY, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS archive_schemes (
                archive_path TEXT PRIMARY KEY COLLATE NOCASE,
                scheme_name TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS play_sessions (
                id INTEGER PRIMARY KEY,
                game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
                started_at TEXT NOT NULL,
                seconds INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS sessions_by_game ON play_sessions(game_id, id);
            """;
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        return db;
    }

    public List<GameItem> GetAllGames()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT payload FROM games";
        using var reader = command.ExecuteReader();
        List<GameItem> games = [];
        while (reader.Read())
            games.Add(JsonSerializer.Deserialize<GameItem>(reader.GetString(0), Storage)!);
        return games.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public int CountGames()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM games";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public GameItem? GetGame(string id)
    {
        using var db = Open();
        return ReadGame(db, id);
    }

    private static GameItem? ReadGame(SqliteConnection db, string id, SqliteTransaction? transaction = null)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT payload FROM games WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<GameItem>(json, Storage) : null;
    }

    // Acquire SQLite's write lock before reading, so scans, edits and timer ticks cannot lose updates.
    private GameItem? Modify(string id, Func<GameItem?, SqliteTransaction, GameItem?> change)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        var game = change(ReadGame(db, id, transaction), transaction);
        if (game is null) return null;

        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO games(id, payload) VALUES($id, $json)
            ON CONFLICT(id) DO UPDATE SET payload = excluded.payload
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(game, Storage));
        command.ExecuteNonQuery();
        transaction.Commit();
        return game;
    }

    public GameItem UpsertScannedGame(GameItem scanned) => UpsertScannedGame(scanned, out _);

    public GameItem UpsertScannedGame(GameItem scanned, out bool added)
    {
        scanned.Id = GameItem.IdForFolder(scanned.FolderPath);
        bool inserted = false;
        var result = Modify(scanned.Id, (game, _) =>
        {
            if (game is null)
            {
                inserted = true;
                return scanned;
            }

            if (!File.Exists(game.ExePath)) game.ExePath = scanned.ExePath;
            game.CandidateExes = scanned.CandidateExes;
            game.Engine = scanned.Engine;
            game.EngineConfidence = scanned.EngineConfidence;
            game.EngineEvidence = scanned.EngineEvidence;
            game.UnpackerHint = scanned.UnpackerHint;
            game.ArchiveFiles = scanned.ArchiveFiles;
            game.PeProductName = scanned.PeProductName;
            game.PeCompanyName = scanned.PeCompanyName;
            game.PeFileDescription = scanned.PeFileDescription;
            game.GuessedSavePaths = scanned.GuessedSavePaths;
            return game;
        });
        added = inserted;
        return result!;
    }

    public GameItem UpsertImportedGame(GameItem imported, out bool added)
    {
        imported.Id = GameItem.IdForFolder(imported.FolderPath);
        bool inserted = false;
        var result = Modify(imported.Id, (game, _) =>
        {
            if (game is null)
            {
                inserted = true;
                TitleSimilarity.ApplyManualCv(imported);
                return imported;
            }

            // Preserve GalTool's scanned exe if imported didn't specify a valid one
            if (File.Exists(imported.ExePath)) game.ExePath = imported.ExePath;
            else if (!File.Exists(game.ExePath)) game.ExePath = imported.ExePath;

            if (!game.TitleLocked && !string.IsNullOrWhiteSpace(imported.Title))
            {
                game.Title = imported.Title;
                game.TitleLocked = imported.TitleLocked;
            }
            if (!string.IsNullOrWhiteSpace(imported.OriginalTitle)) game.OriginalTitle = imported.OriginalTitle;
            if (!game.DeveloperLocked && !string.IsNullOrWhiteSpace(imported.Developer))
            {
                game.Developer = imported.Developer;
                game.DeveloperLocked = imported.DeveloperLocked;
            }
            if (!string.IsNullOrWhiteSpace(imported.ReleaseDate)) game.ReleaseDate = imported.ReleaseDate;
            if (!string.IsNullOrWhiteSpace(imported.Description)) game.Description = imported.Description;
            if (string.IsNullOrWhiteSpace(game.VndbId)) game.VndbId = imported.VndbId;
            if (string.IsNullOrWhiteSpace(game.BangumiId)) game.BangumiId = imported.BangumiId;
            if (!game.CoverLocked && File.Exists(imported.CoverPath) && !File.Exists(game.CoverPath))
            {
                game.CoverPath = imported.CoverPath;
                game.CoverUrl = imported.CoverUrl;
                game.CoverLocked = imported.CoverLocked;
            }
            game.MetadataSource ??= imported.MetadataSource;
            game.SourceUrl ??= imported.SourceUrl;
            game.YmgalId ??= imported.YmgalId;
            game.CngalId ??= imported.CngalId;
            game.VndbRating ??= imported.VndbRating;
            game.VndbVotes ??= imported.VndbVotes;
            game.BangumiRating ??= imported.BangumiRating;
            game.BangumiVotes ??= imported.BangumiVotes;
            foreach (var (name, cv) in imported.ManualCvMap)
                game.ManualCvMap.TryAdd(TitleSimilarity.NormalizeCharName(name), cv);
            game.Characters = game.Characters.Concat(imported.Characters)
                .DistinctBy(c => TitleSimilarity.NormalizeCharName(c.Name)).ToList();
            TitleSimilarity.ApplyManualCv(game);

            if (imported.PlayStatus == "finished" || (game.PlayStatus == "unplayed" && imported.PlayStatus != "unplayed"))
                game.PlayStatus = imported.PlayStatus;
            if (game.Rating == 0 && imported.Rating > 0) game.Rating = imported.Rating;
            if (imported.Tags.Count > 0)
                game.Tags = game.Tags.Concat(imported.Tags).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            if (imported.PlaytimeSeconds > game.PlaytimeSeconds)
                game.PlaytimeSeconds = imported.PlaytimeSeconds;
            if (imported.LaunchCount > game.LaunchCount)
                game.LaunchCount = imported.LaunchCount;
            if (imported.LastPlayedAt.HasValue && (!game.LastPlayedAt.HasValue || imported.LastPlayedAt > game.LastPlayedAt))
                game.LastPlayedAt = imported.LastPlayedAt;
            if (imported.AddedAt < game.AddedAt)
                game.AddedAt = imported.AddedAt;

            game.CandidateExes = imported.CandidateExes;
            game.Engine = imported.Engine;
            game.EngineConfidence = imported.EngineConfidence;
            game.EngineEvidence = imported.EngineEvidence;
            game.UnpackerHint = imported.UnpackerHint;
            game.ArchiveFiles = imported.ArchiveFiles;
            game.PeProductName = imported.PeProductName;
            game.PeCompanyName = imported.PeCompanyName;
            game.PeFileDescription = imported.PeFileDescription;
            game.GuessedSavePaths = imported.GuessedSavePaths;
            return game;
        });
        added = inserted;
        return result!;
    }

    public GameItem? UpdateGame(string id, GameUpdatePatch patch) => Modify(id, (game, _) =>
    {
        if (game is null) return null;
        if (patch.Rating is < 0 or > 10) throw new ArgumentException("Rating must be between 0 and 10.");
        if (patch.PlayStatus is not (null or "unplayed" or "playing" or "finished" or "shelved"))
            throw new ArgumentException("Invalid play status.");
        if (patch.LaunchMode is not (null or "direct" or "locale_remulator" or "locale_emulator"))
            throw new ArgumentException("Invalid launch mode.");

        game.TitleLocked = patch.TitleLocked ?? (patch.Title != null || game.TitleLocked);
        game.DeveloperLocked = patch.DeveloperLocked ?? (patch.Developer != null || game.DeveloperLocked);
        game.CoverLocked = patch.CoverLocked ?? (patch.HasCoverPath || game.CoverLocked);
        if (patch.HasCoverPath) game.CoverUrl = null;
        game.Title = patch.Title ?? game.Title;
        game.OriginalTitle = patch.OriginalTitle ?? game.OriginalTitle;
        game.Developer = patch.Developer ?? game.Developer;
        game.ReleaseDate = patch.ReleaseDate ?? game.ReleaseDate;
        game.Description = patch.Description ?? game.Description;
        if (patch.VndbId != null && game.VndbId != patch.VndbId)
        {
            game.VndbId = patch.VndbId.Trim();
            game.VndbRating = game.VndbVotes = null;
            game.Characters.Clear();
        }
        if (patch.BangumiId != null && game.BangumiId != patch.BangumiId)
        {
            game.BangumiId = patch.BangumiId.Trim();
            game.BangumiRating = game.BangumiVotes = null;
            game.Characters.Clear();
        }
        game.ExePath = patch.ExePath ?? game.ExePath;
        game.PlayStatus = patch.PlayStatus ?? game.PlayStatus;
        game.Rating = patch.Rating ?? game.Rating;
        game.Tags = patch.Tags ?? game.Tags;
        game.Notes = patch.Notes ?? game.Notes;
        game.LaunchMode = patch.LaunchMode ?? game.LaunchMode;
        game.LaunchArgs = patch.LaunchArgs ?? game.LaunchArgs;
        game.RunMagpie = patch.RunMagpie ?? game.RunMagpie;
        game.RunTranslator = patch.RunTranslator ?? game.RunTranslator;
        if (patch.HasCustomSavePath) game.CustomSavePath = patch.CustomSavePath;
        if (patch.HasCoverPath) game.CoverPath = patch.CoverPath;
        return game;
    });

    internal static double? CommunityScore(double? score, bool hundred = false) =>
        score is >= 0 and <= 100
            ? Math.Round(hundred || score > 10 ? score.Value / 10 : score.Value, 1, MidpointRounding.AwayFromZero)
            : null;

    public GameItem? ApplyScrapedMetadata(string gameId, ScrapedGameData data, string? downloadedCoverPath,
        bool overwriteLocked = false, string? pinSource = null, string? pinId = null) =>
        CommitMetadata(gameId, data, () => downloadedCoverPath, overwriteLocked, pinSource, pinId);

    // Publish a staged cover only after rechecking the latest lock under the SQLite write lock.
    internal GameItem? CommitMetadata(string gameId, ScrapedGameData data, Func<string?> publishCover,
        bool overwriteLocked, string? pinSource, string? pinId, GameItem? expected = null) => Modify(gameId, (game, _) =>
    {
        if (game == null || !SameMatch(game, expected)) return null;
        static string? First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
        if (overwriteLocked || !game.TitleLocked)
            game.Title = First(data.CnTitle, data.Title) ?? game.Title;
        if (overwriteLocked || !game.DeveloperLocked)
            game.Developer = First(data.Developers.FirstOrDefault()) ?? game.Developer;
        game.OriginalTitle = First(data.OriginalTitle, data.Title) ?? game.OriginalTitle;
        game.ReleaseDate = First(data.Released) ?? game.ReleaseDate;
        game.Description = First(data.CnDescription, data.Description) ?? game.Description;
        bool pin = First(pinSource) != null && First(pinId) != null;
        bool rematch = pin && (game.ManualMatchSource != pinSource || game.ManualMatchId != pinId);
        if (pin)
        {
            game.ManualMatchSource = pinSource;
            game.ManualMatchId = pinId;
        }

        bool vnChanged = data.VndbId != null && data.VndbId != game.VndbId;
        bool bgmChanged = data.BangumiId != null && data.BangumiId != game.BangumiId;
        if (rematch || vnChanged || bgmChanged ||
            (data.CngalId != null && data.CngalId != game.CngalId) ||
            (data.YmgalId != null && data.YmgalId != game.YmgalId))
            game.Characters.Clear();
        if (rematch || vnChanged) game.VndbRating = game.VndbVotes = null;
        if (rematch || bgmChanged) game.BangumiRating = game.BangumiVotes = null;
        game.VndbId = data.VndbId ?? (rematch ? null : game.VndbId);
        game.BangumiId = data.BangumiId ?? (rematch ? null : game.BangumiId);
        game.YmgalId = data.YmgalId ?? (rematch ? null : game.YmgalId);
        game.CngalId = data.CngalId ?? (rematch ? null : game.CngalId);
        game.MetadataSource = data.Source;
        game.SourceUrl = data.SourceUrl;
        game.MetadataUpdatedAt = DateTimeOffset.UtcNow;
        if (data.Source == "vndb")
        {
            game.VndbRating = CommunityScore(data.Rating, true) ?? game.VndbRating;
            game.VndbVotes = data.Votecount ?? game.VndbVotes;
        }
        game.BangumiRating = CommunityScore(data.BgmRating ?? (data.Source == "bangumi" ? data.Rating : null))
            ?? game.BangumiRating;
        game.BangumiVotes = data.BgmVotes ?? (data.Source == "bangumi" ? data.Votecount : null) ?? game.BangumiVotes;
        if (overwriteLocked || game.Tags.Count == 0)
            game.Tags = game.Tags.Concat(data.Genres).Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
        if ((overwriteLocked || !game.CoverLocked) && publishCover() is { } path && File.Exists(path))
        {
            game.CoverPath = path;
            game.CoverUrl = data.CoverUrl;
        }
        return game;
    });

    // A background scrape or cast request may have started before the user selected another match.
    private static bool SameMatch(GameItem current, GameItem? expected) => expected == null ||
        (current.ManualMatchSource == expected.ManualMatchSource && current.ManualMatchId == expected.ManualMatchId &&
         current.VndbId == expected.VndbId && current.BangumiId == expected.BangumiId &&
         current.YmgalId == expected.YmgalId && current.CngalId == expected.CngalId);

    public GameItem? UpdateGameCharacters(string gameId, List<CharacterEntry> characters) =>
        CommitCharacters(gameId, characters, null);

    internal GameItem? CommitCharacters(string gameId, List<CharacterEntry> characters, GameItem? expected) =>
        Modify(gameId, (game, _) =>
        {
            if (game == null || !SameMatch(game, expected)) return null;
            game.Characters = characters;
            TitleSimilarity.ApplyManualCv(game);
            return game;
        });

    public GameItem? SetManualCv(string gameId, string characterName, string cv) => Modify(gameId, (game, _) =>
    {
        if (game == null) return null;
        var key = TitleSimilarity.NormalizeCharName(characterName);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (string.IsNullOrWhiteSpace(cv))
        {
            game.ManualCvMap.Remove(key);
            foreach (var c in game.Characters.Where(c => TitleSimilarity.NormalizeCharName(c.Name) == key && c.CvSource == "manual"))
                c.Cv = c.CvSource = null;
        }
        else game.ManualCvMap[key] = cv.Trim();
        TitleSimilarity.ApplyManualCv(game);
        return game;
    });

    public GameItem? SetGameCover(string gameId, string coverPath, bool lockCover = true) =>
        CommitCover(gameId, () => coverPath, null, lockCover);

    internal GameItem? CommitCover(string gameId, Func<string> publish, string? url, bool lockCover) =>
        Modify(gameId, (game, _) =>
        {
            if (game == null) return null;
            var path = publish();
            if (!File.Exists(path)) throw new FileNotFoundException("Cover file not found.");
            game.CoverPath = path;
            game.CoverUrl = url;
            game.CoverLocked = lockCover;
            return game;
        });

    public bool DeleteGame(string id)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "DELETE FROM games WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() != 0;
    }

    public void AddPlaytime(string gameId, long deltaSeconds, bool incrementLaunchCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(deltaSeconds);
        Modify(gameId, (game, transaction) =>
        {
            if (game is null) return null;
            game.PlaytimeSeconds += deltaSeconds;
            game.LastPlayedAt = DateTimeOffset.UtcNow;
            using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            if (incrementLaunchCount)
            {
                game.LaunchCount++;
                command.CommandText = "INSERT INTO play_sessions(game_id, started_at, seconds) VALUES($id, $at, $delta)";
                command.Parameters.AddWithValue("$at", game.LastPlayedAt.Value);
            }
            else
            {
                command.CommandText = """
                    UPDATE play_sessions SET seconds = seconds + $delta
                    WHERE id = (SELECT MAX(id) FROM play_sessions WHERE game_id = $id)
                    """;
            }
            command.Parameters.AddWithValue("$id", gameId);
            command.Parameters.AddWithValue("$delta", deltaSeconds);
            command.ExecuteNonQuery();
            return game;
        });
    }

    public string? GetArchiveScheme(string archivePath)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT scheme_name FROM archive_schemes WHERE archive_path = $path";
        command.Parameters.AddWithValue("$path", Path.GetFullPath(archivePath));
        return command.ExecuteScalar() as string;
    }

    public void SaveArchiveScheme(string archivePath, string schemeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schemeName);
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO archive_schemes(archive_path, scheme_name, updated_at)
            VALUES ($path, $name, $updated)
            """;
        command.Parameters.AddWithValue("$path", Path.GetFullPath(archivePath));
        command.Parameters.AddWithValue("$name", schemeName);
        command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    public string? GetFolderScheme(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return null;
        var prefix = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT scheme_name FROM archive_schemes WHERE lower(archive_path) LIKE $prefix ORDER BY updated_at DESC LIMIT 1";
        command.Parameters.AddWithValue("$prefix", prefix.ToLowerInvariant() + "%");
        return command.ExecuteScalar() as string;
    }

    public AppSettings GetSettings()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT payload FROM settings WHERE id = 1";
        return command.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<AppSettings>(json)!
            : new AppSettings { RulesDirectory = _defaultRules };
    }

    public void SaveSettings(AppSettings settings)
    {
        if (settings.LibraryRoots is null || settings.LibraryRoots.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Library roots must be non-empty paths.");
        if (string.IsNullOrWhiteSpace(settings.RulesDirectory)) settings.RulesDirectory = _defaultRules;
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO settings(id, payload) VALUES(1, $json)";
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(settings));
        command.ExecuteNonQuery();
    }
}
