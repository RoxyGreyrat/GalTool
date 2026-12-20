using GalTool.Core.Services.Metadata;
using System.Text.Json;
using GalTool.Core.Data;
using GalTool.Core.Models;
using Microsoft.Data.Sqlite;

namespace GalTool.Core.Services;

public sealed class MoeShelfImporter(GalToolDb db, EngineDetector detector)
{
    private sealed record MoeGameRow(
        string PathHash,
        string FolderName,
        string FolderPath,
        string? RootPath,
        bool Completed,
        string? AddedAt,
        string? FirstSeenAt,
        string? Title,
        string? TitleCn,
        string? Developer,
        string? CoverUrl);

    private sealed record MoePlaytimeRow(double Minutes, int Sessions, string? LastPlayed);

    public MoeShelfImportResult Import(string moeShelfDataDir)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(moeShelfDataDir))
            return new MoeShelfImportResult(false, 0, 0, 0, 0, 0, db.CountGames(), errors, "请选择 MoeShelf 的 data 目录");

        var dataDir = Path.GetFullPath(moeShelfDataDir);
        var dbPath = Path.Combine(dataDir, "moeshelf.db");
        if (!File.Exists(dbPath))
        {
            var nested = Path.Combine(dataDir, "data", "moeshelf.db");
            if (File.Exists(nested))
            {
                dataDir = Path.Combine(dataDir, "data");
                dbPath = nested;
            }
            else
            {
                return new MoeShelfImportResult(false, 0, 0, 0, 0, 0, db.CountGames(), errors,
                    $"在目录中未找到 moeshelf.db：{dataDir}");
            }
        }

        // 1. Read MoeShelf settings.json overrides (exeMap, coverMap, titleMap, devMap)
        var exeMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var coverMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var titleMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var devMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cvs = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        string? proxy = null, token = null;
        var discoveredRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var settingsPath = Path.Combine(dataDir, "settings.json");
        if (File.Exists(settingsPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                ReadStringMap(doc.RootElement, "exeMap", exeMap);
                ReadStringMap(doc.RootElement, "coverMap", coverMap);
                ReadStringMap(doc.RootElement, "titleMap", titleMap);
                ReadStringMap(doc.RootElement, "devMap", devMap);
                proxy = GetString(doc.RootElement, "proxy")?.Trim();
                token = GetString(doc.RootElement, "bangumiToken")?.Trim();
                if (doc.RootElement.TryGetProperty("cvMap", out var map) && map.ValueKind == JsonValueKind.Object)
                {
                    foreach (var row in map.EnumerateObject())
                    {
                        if (row.Value.ValueKind != JsonValueKind.Object) continue;
                        var names = cvs[row.Name] = new();
                        foreach (var prop in row.Value.EnumerateObject())
                            if (prop.Value.ValueKind == JsonValueKind.String && FirstNonEmpty(prop.Value.GetString()) is { } value)
                                names[TitleSimilarity.NormalizeCharName(prop.Name)] = value;
                    }
                }
            }
            catch (Exception) { errors.Add("读取 settings.json 失败"); }
        }

        // 2. Read moeshelf.db (read-only!)
        var moeGames = new List<MoeGameRow>();
        var playtimes = new Dictionary<string, MoePlaytimeRow>(StringComparer.OrdinalIgnoreCase);
        var cacheByKey = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var cacheByPath = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var cacheDocs = new List<JsonDocument>();

        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly
        };

        try
        {
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT path_hash, folder_name, folder_path, root_path, completed,
                           added_at, first_seen_at, title, title_cn, developer, cover_url
                    FROM games
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    moeGames.Add(new MoeGameRow(
                        PathHash: r.IsDBNull(0) ? "" : r.GetString(0),
                        FolderName: r.IsDBNull(1) ? "" : r.GetString(1),
                        FolderPath: r.IsDBNull(2) ? "" : r.GetString(2),
                        RootPath: r.IsDBNull(3) ? null : r.GetString(3),
                        Completed: !r.IsDBNull(4) && r.GetInt32(4) != 0,
                        AddedAt: r.IsDBNull(5) ? null : r.GetString(5),
                        FirstSeenAt: r.IsDBNull(6) ? null : r.GetString(6),
                        Title: r.IsDBNull(7) ? null : r.GetString(7),
                        TitleCn: r.IsDBNull(8) ? null : r.GetString(8),
                        Developer: r.IsDBNull(9) ? null : r.GetString(9),
                        CoverUrl: r.IsDBNull(10) ? null : r.GetString(10)));
                }
            }

            if (TableExists(conn, "playtime"))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT game_hash, minutes, sessions, last_played FROM playtime";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var hash = r.IsDBNull(0) ? "" : r.GetString(0);
                    if (string.IsNullOrEmpty(hash)) continue;
                    double mins = r.IsDBNull(1) ? 0 : r.GetDouble(1);
                    int sess = r.IsDBNull(2) ? 0 : r.GetInt32(2);
                    string? last = r.IsDBNull(3) ? null : r.GetString(3);
                    playtimes[hash] = new MoePlaytimeRow(mins, sess, last);
                }
            }

            if (TableExists(conn, "scrape_cache"))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT cache_key, folder_path, data_json FROM scrape_cache WHERE success = 1";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var key = r.IsDBNull(0) ? "" : r.GetString(0);
                    var fp = r.IsDBNull(1) ? null : r.GetString(1);
                    var json = r.IsDBNull(2) ? null : r.GetString(2);
                    if (string.IsNullOrWhiteSpace(json)) continue;
                    try
                    {
                        var doc = JsonDocument.Parse(json);
                        cacheDocs.Add(doc);
                        if (!string.IsNullOrEmpty(key)) cacheByKey[key] = doc.RootElement;
                        if (!string.IsNullOrWhiteSpace(fp))
                            cacheByPath[NormalizePath(fp)] = doc.RootElement;
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex)
        {
            foreach (var d in cacheDocs) d.Dispose();
            return new MoeShelfImportResult(false, 0, 0, 0, 0, 0, db.CountGames(), errors,
                $"读取 moeshelf.db 失败: {ex.Message}");
        }

        // 3. Import games into GalToolDb
        var imageCacheDir = Path.Combine(dataDir, "cache", "images");
        var coversOutDir = Directory.CreateDirectory(Path.Combine(db.DataDirectory, "covers")).FullName;
        int added = 0, updated = 0, skippedMissing = 0, coversImported = 0, playtimeImported = 0;

        try
        {
            foreach (var mg in moeGames)
            {
                if (string.IsNullOrWhiteSpace(mg.FolderPath) || !Directory.Exists(mg.FolderPath))
                {
                    skippedMissing++;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(mg.RootPath) && Directory.Exists(mg.RootPath))
                    discoveredRoots.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mg.RootPath)));

                try
                {
                    var game = detector.Detect(mg.FolderPath);

                    // Match scrape_cache
                    JsonElement? scraped = null;
                    var cacheKey = $"{mg.FolderName}::{mg.PathHash}";
                    if (cacheByKey.TryGetValue(cacheKey, out var el1)) scraped = el1;
                    else if (cacheByPath.TryGetValue(NormalizePath(mg.FolderPath), out var el2)) scraped = el2;

                    // Exe override from MoeShelf settings.json
                    if (exeMap.TryGetValue(mg.PathHash, out var customExe) && File.Exists(customExe))
                        game.ExePath = customExe;

                    // Title priority: titleMap -> title_cn -> officialCnTitle -> cnTitle -> games.title -> scraped.title -> folder
                    var title = FirstNonEmpty(
                        titleMap.GetValueOrDefault(mg.PathHash),
                        mg.TitleCn,
                        GetString(scraped, "officialCnTitle"),
                        GetString(scraped, "cnTitle"),
                        mg.Title,
                        GetString(scraped, "title"),
                        game.Title);
                    if (!string.IsNullOrWhiteSpace(title)) game.Title = title;

                    game.OriginalTitle = FirstNonEmpty(GetString(scraped, "originalTitle"), GetString(scraped, "title"));
                    game.Developer = FirstNonEmpty(
                        devMap.GetValueOrDefault(mg.PathHash),
                        mg.Developer,
                        GetFirstStringInArray(scraped, "developers"));
                    game.ReleaseDate = GetString(scraped, "released");
                    game.Description = FirstNonEmpty(
                        GetString(scraped, "cnDescription"),
                        GetString(scraped, "description"));
                    game.VndbId = GetString(scraped, "vndbId");
                    game.BangumiId = GetStringOrNumber(scraped, "bgmSubjectId");

                    // Tags from genres
                    var genres = GetStringList(scraped, "genres");
                    if (genres.Count > 0) game.Tags = genres.Take(12).ToList();

                    game.TitleLocked = titleMap.ContainsKey(mg.PathHash);
                    game.DeveloperLocked = devMap.ContainsKey(mg.PathHash);
                    game.ManualCvMap = cvs.GetValueOrDefault(mg.PathHash) ?? new();
                    ImportMetadata(game, scraped);

                    // Playtime & play status
                    if (playtimes.TryGetValue(mg.PathHash, out var pt))
                    {
                        long sec = (long)Math.Round(Math.Max(0, pt.Minutes) * 60.0);
                        if (sec > 0 || pt.Sessions > 0)
                        {
                            game.PlaytimeSeconds = sec;
                            game.LaunchCount = Math.Max(pt.Sessions, sec > 0 ? 1 : 0);
                            if (DateTimeOffset.TryParse(pt.LastPlayed, out var lp))
                                game.LastPlayedAt = lp;
                            playtimeImported++;
                        }
                    }

                    game.PlayStatus = mg.Completed
                        ? "finished"
                        : game.PlaytimeSeconds > 0 ? "playing" : "unplayed";

                    if (DateTimeOffset.TryParse(FirstNonEmpty(mg.FirstSeenAt, mg.AddedAt), out var addedTime))
                        game.AddedAt = addedTime;

                    // Cover resolution: coverMap -> games.cover_url -> scraped.coverUrl -> cache/images/<djb2>.bin
                    var coverSource = FirstNonEmpty(
                        coverMap.GetValueOrDefault(mg.PathHash),
                        mg.CoverUrl,
                        GetString(scraped, "coverUrl"));
                    var existing = db.GetGame(game.Id);
                    var importedCover = existing?.CoverLocked == true || File.Exists(existing?.CoverPath)
                        ? null : TryImportCover(coverSource, game.Id, imageCacheDir, coversOutDir);
                    if (importedCover != null)
                    {
                        game.CoverPath = importedCover;
                        game.CoverLocked = coverMap.ContainsKey(mg.PathHash);
                        if (Uri.TryCreate(coverSource, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                            game.CoverUrl = coverSource;
                        coversImported++;
                    }

                    db.UpsertImportedGame(game, out bool isNew);
                    if (isNew) added++; else updated++;
                }
                catch (Exception ex)
                {
                    if (errors.Count < 30) errors.Add($"{mg.FolderName}: {ex.Message}");
                }
            }

            // 4. Add discovered library roots to GalTool settings if not already present
            if (discoveredRoots.Count > 0 || proxy != null || token != null)
            {
                var settings = db.GetSettings();
                bool changed = false;
                if (string.IsNullOrWhiteSpace(settings.ProxyUrl) && !string.IsNullOrEmpty(proxy))
                {
                    settings.ProxyUrl = proxy;
                    changed = true;
                }
                if (string.IsNullOrWhiteSpace(settings.BangumiToken) && !string.IsNullOrEmpty(token))
                {
                    settings.BangumiToken = token;
                    changed = true;
                }
                foreach (var root in discoveredRoots)
                {
                    if (!settings.LibraryRoots.Any(r => NormalizePath(r) == NormalizePath(root)))
                    {
                        settings.LibraryRoots.Add(root);
                        changed = true;
                    }
                }
                if (changed) db.SaveSettings(settings);
            }
        }
        finally
        {
            foreach (var d in cacheDocs) d.Dispose();
        }

        return new MoeShelfImportResult(
            Ok: true,
            AddedCount: added,
            UpdatedCount: updated,
            SkippedMissingCount: skippedMissing,
            CoversImported: coversImported,
            PlaytimeImported: playtimeImported,
            TotalCount: db.CountGames(),
            Errors: errors);
    }

    private static void ImportMetadata(GameItem game, JsonElement? scraped)
    {
        if (scraped is not { ValueKind: JsonValueKind.Object } data) return;
        double? Number(string key) => TryGetDouble(data, key, out var n) ? n : null;
        int? Count(string key) => Number(key) is double n && n is >= 0 and <= int.MaxValue ? (int)n : null;
        game.MetadataSource = GetString(data, "source")?.ToLowerInvariant();
        game.SourceUrl = GetString(data, "sourceUrl") ?? GetString(data, "vndbUrl");
        game.YmgalId = GetStringOrNumber(data, "ymgalId");
        game.CngalId = GetStringOrNumber(data, "cngalId");
        var ratingSource = GetString(data, "ratingSource") ?? game.MetadataSource;
        game.VndbRating = GalToolDb.CommunityScore(Number("vndbRating") ??
            (ratingSource == "vndb" ? Number("rating") : null), true);
        game.VndbVotes = Count("vndbVotes") ?? (ratingSource == "vndb" ? Count("votecount") : null);
        game.BangumiRating = GalToolDb.CommunityScore(Number("bgmRating") ??
            (ratingSource == "bangumi" ? Number("rating") : null));
        game.BangumiVotes = Count("bgmVotes") ?? (ratingSource == "bangumi" ? Count("votecount") : null);

        if (!data.TryGetProperty("characters", out var chars) || chars.ValueKind != JsonValueKind.Array) return;
        foreach (var row in chars.EnumerateArray())
        {
            if (FirstNonEmpty(GetString(row, "name")) is not { } name) continue;
            var c = new CharacterEntry
            {
                Name = name, Aliases = GetStringList(row, "aliases"), Role = GetString(row, "role"),
                Cv = GetString(row, "cv"), CvSource = GetString(row, "cvSource"), ImageUrl = GetString(row, "image")
            };
            if (c.CvSource == "manual" && !string.IsNullOrWhiteSpace(c.Cv))
                game.ManualCvMap.TryAdd(TitleSimilarity.NormalizeCharName(name), c.Cv.Trim());
            game.Characters.Add(c);
        }
        TitleSimilarity.ApplyManualCv(game);
    }

    private static string? TryImportCover(string? coverSource, string gameId, string imageCacheDir, string coversOutDir)
    {
        if (string.IsNullOrWhiteSpace(coverSource)) return null;

        // Case 1: local file path (e.g. from coverMap)
        if (File.Exists(coverSource))
        {
            var ext = NormalizeImageExt(Path.GetExtension(coverSource), File.ReadAllBytes(coverSource));
            if (ext == null) return null;
            var dest = Path.Combine(coversOutDir, gameId + ext);
            File.Copy(coverSource, dest, overwrite: true);
            return dest;
        }

        // Case 2: HTTP/HTTPS URL -> look up MoeShelf cache/images/<djb2(url)>.bin
        if (coverSource.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || coverSource.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var hash = Djb2Hex(coverSource);
            var binPath = Path.Combine(imageCacheDir, hash + ".bin");
            if (!File.Exists(binPath)) return null;

            string? mimeExt = null;
            var metaPath = Path.Combine(imageCacheDir, hash + ".json");
            if (File.Exists(metaPath))
            {
                try
                {
                    using var meta = JsonDocument.Parse(File.ReadAllText(metaPath));
                    var ct = GetString(meta.RootElement, "contentType")?.ToLowerInvariant() ?? "";
                    if (ct.Contains("png")) mimeExt = ".png";
                    else if (ct.Contains("webp")) mimeExt = ".webp";
                    else if (ct.Contains("jpeg") || ct.Contains("jpg")) mimeExt = ".jpg";
                    else if (ct.Contains("gif")) mimeExt = ".gif";
                }
                catch { }
            }

            var bytes = File.ReadAllBytes(binPath);
            var ext = NormalizeImageExt(mimeExt, bytes);
            if (ext == null) return null;

            var dest = Path.Combine(coversOutDir, gameId + ext);
            File.WriteAllBytes(dest, bytes);
            return dest;
        }

        return null;
    }

    private static string? NormalizeImageExt(string? hintExt, byte[] bytes)
    {
        if (bytes.Length < 12) return null;
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return ".png";
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return ".jpg";
        if (bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F'
            && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P') return ".webp";
        if (bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8') return ".gif";
        if (bytes[0] == 'B' && bytes[1] == 'M') return ".bmp";
        return hintExt is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp" ? hintExt : null;
    }

    /// <summary>Matches MoeShelf core.ts pathHashOf (djb2 seed 5381).</summary>
    private static string Djb2Hex(string value)
    {
        uint hash = 5381;
        foreach (char c in value)
            hash = unchecked((hash << 5) + hash + c);
        return hash.ToString("x8");
    }

    private static bool TableExists(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() != null;
    }

    private static void ReadStringMap(JsonElement root, string propName, Dictionary<string, string> target)
    {
        if (!root.TryGetProperty(propName, out var obj) || obj.ValueKind != JsonValueKind.Object) return;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                var v = prop.Value.GetString();
                if (!string.IsNullOrWhiteSpace(v)) target[prop.Name] = v;
            }
        }
    }

    private static string NormalizePath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToLowerInvariant();

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string? GetString(JsonElement? el, string prop) =>
        el.HasValue && el.Value.ValueKind == JsonValueKind.Object
        && el.Value.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static string? GetStringOrNumber(JsonElement? el, string prop)
    {
        if (!el.HasValue || el.Value.ValueKind != JsonValueKind.Object || !el.Value.TryGetProperty(prop, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null
        };
    }

    private static string? GetFirstStringInArray(JsonElement? el, string prop)
    {
        if (!el.HasValue || el.Value.ValueKind != JsonValueKind.Object || !el.Value.TryGetProperty(prop, out var arr)
            || arr.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                return item.GetString();
        }
        return null;
    }

    private static List<string> GetStringList(JsonElement? el, string prop)
    {
        var list = new List<string>();
        if (!el.HasValue || el.Value.ValueKind != JsonValueKind.Object || !el.Value.TryGetProperty(prop, out var arr)
            || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
            }
        }
        return list;
    }

    private static bool TryGetDouble(JsonElement? el, string prop, out double value)
    {
        value = 0;
        if (!el.HasValue || el.Value.ValueKind != JsonValueKind.Object || !el.Value.TryGetProperty(prop, out var v))
            return false;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out value)) return true;
        return false;
    }
}
