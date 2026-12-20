using GalTool.Core.Services.Metadata;
using System.Diagnostics;
using GalTool.Core.Data;
using GalTool.Core.Models;
using GalTool.Core.Services;

namespace GalTool.Desktop;

internal static class ApiEndpoints
{
    private record AddFolderRequest(string FolderPath);
    private record ImportRequest(string FilePath);
    private record ImportMoeShelfRequest(string DataDir);
    private record OutputRequest(string Path);
    private record CoverTokenRequest(string Token);
    private record CoverDataRequest(string DataUrl);
    private record SavePngRequest(string DataUrl, string? DefaultFileName);

    private record ScrapeRequest(bool Force = false);
    private record MatchRequest(string Source, string Id);
    private record ManualCvRequest(string CharacterName, string Cv);
    private record CoverUrlRequest(string Url);
    private record BatchRequest(bool OnlyMissing = true, string[]? GameIds = null);
    private record NetworkRequest(string? ProxyUrl, string? BangumiToken);

    private static void MapMetadata(RouteGroupBuilder api)
    {
        var games = api.MapGroup("/games/{id}");
        games.MapPost("/scrape", (string id, ScrapeRequest? request, MetadataService service, CancellationToken ct) =>
            service.ScrapeGameAsync(id, request?.Force ?? false, ct)).Accepts<ScrapeRequest>(true, "*/*");
        games.MapPost("/match", (string id, MatchRequest request, MetadataService service, CancellationToken ct) =>
            service.ApplyMatchAsync(id, request.Source ?? "", request.Id ?? "", ct));
        games.MapGet("/characters", (string id, string? force, MetadataService service, CancellationToken ct) =>
            service.FetchCharactersAsync(id, force is "1" or "true", ct));
        games.MapPut("/characters/cv", (string id, ManualCvRequest request, GalToolDb db) =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(request.CharacterName);
            var game = db.SetManualCv(id, request.CharacterName, request.Cv);
            return game == null ? Results.NotFound() : Results.Ok(new CharactersResponse(true, game.Characters, false));
        });
        games.MapGet("/covers", async (string id, MetadataService service, CancellationToken ct) =>
            new { ok = true, covers = await service.GetCoverCandidatesAsync(id, ct) });
        games.MapPost("/set-cover-from-url", async (string id, CoverUrlRequest request, MetadataService service,
            ProcessTreeTracker tracker, CancellationToken ct) =>
        {
            try { return GameResponse(await service.SetCoverFromUrlAsync(id, request.Url, ct), tracker); }
            catch (Exception e) when (ImageFailure(e, ct)) { return ImageError(); }
        });

        var metadata = api.MapGroup("/metadata");
        metadata.MapGet("/search", (string q, string? source, MetadataService service, CancellationToken ct) =>
            service.SearchCandidatesAsync(q, source ?? "all", ct));
        metadata.MapPost("/batch-scrape", (BatchRequest? request, MetadataService service) =>
            service.StartBatchScrape(request?.OnlyMissing ?? true, request?.GameIds)).Accepts<BatchRequest>(true, "*/*");
        metadata.MapGet("/batch-scrape/status", (MetadataService service) => service.GetBatchScrapeStatus());
        metadata.MapPost("/batch-scrape/cancel", (MetadataService service) => service.CancelBatchScrape());
        metadata.MapPost("/test-network", (NetworkRequest? request, MetadataService service, CancellationToken ct) =>
            service.TestNetworkAsync(request?.ProxyUrl, request?.BangumiToken, ct)).Accepts<NetworkRequest>(true, "*/*");
        metadata.MapGet("/image-proxy", async (string url, GalToolDb db, MetadataHttpClient http, CancellationToken ct) =>
        {
            try
            {
                var (bytes, contentType) = await http.GetOrCacheRemoteImageAsync(url, db.DataDirectory, ct);
                return Results.Bytes(bytes, contentType);
            }
            catch (Exception e) when (ImageFailure(e, ct)) { return ImageError(); }
        });
    }

    private static bool ImageFailure(Exception e, CancellationToken ct) => !ct.IsCancellationRequested &&
        e is ArgumentException or InvalidDataException or HttpRequestException or OperationCanceledException or FormatException;
    private static IResult ImageError() => Results.BadRequest(new { ok = false, error = "图片地址无效或下载失败" });

    public static void MapGalToolApi(this WebApplication app, MainForm form, string mode)
    {
        var api = app.MapGroup("/api");
        MapMetadata(api);
        api.MapGet("/health", () => new { ok = true, version = "0.2.0", mode });
        api.MapGet("/games", (GalToolDb db, ProcessTreeTracker tracker) =>
        {
            var games = db.GetAllGames();
            var running = tracker.GetRunningGameIds();
            foreach (var game in games) game.IsRunning = running.Contains(game.Id);
            return games;
        });
        api.MapGet("/games/{id}", (string id, GalToolDb db, ProcessTreeTracker tracker) =>
            GameResponse(db.GetGame(id), tracker));
        api.MapPatch("/games/{id}", (string id, GameUpdatePatch patch, GalToolDb db, ProcessTreeTracker tracker) =>
            GameResponse(db.UpdateGame(id, patch), tracker));
        api.MapDelete("/games/{id}", (string id, GalToolDb db) =>
            db.DeleteGame(id) ? Results.Ok(new { ok = true }) : Results.NotFound());
        api.MapPost("/games/add-folder", (AddFolderRequest request, LibraryScanner scanner, ProcessTreeTracker tracker) =>
            GameResponse(scanner.AddSingleFolder(request.FolderPath), tracker));
        api.MapPost("/scan", (LibraryScanner scanner) => scanner.ScanAllRoots());
        api.MapPost("/import/moeshelf", (ImportMoeShelfRequest request, MoeShelfImporter importer) =>
            Task.Run(() => importer.Import(request.DataDir)));
        api.MapPost("/games/{id}/launch", (string id, GalToolDb db, GameLauncher launcher) =>
            db.GetGame(id) is { } game ? Results.Ok(launcher.Launch(game)) : Results.NotFound());
        api.MapPost("/games/{id}/open-folder", (string id, GalToolDb db) =>
        {
            if (db.GetGame(id) is not { } game || !Directory.Exists(game.FolderPath)) return Results.NotFound();
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { game.FolderPath } });
            return Results.Ok(new { ok = true });
        });
        api.MapGet("/games/{id}/icon", (string id, GalToolDb db, GameImages images, HttpResponse response) =>
            db.GetGame(id) is { } game ? images.Get(game, response) : Results.NotFound());
        api.MapPost("/games/{id}/set-cover-from-token", (string id, CoverTokenRequest request, GalToolDb db, ProcessTreeTracker tracker, UnpackService unpack) =>
        {
            unpack.SaveCoverFromToken(id, request.Token);
            return GameResponse(db.GetGame(id), tracker);
        });
        api.MapPost("/games/{id}/set-cover-from-dataurl", (string id, CoverDataRequest request, GalToolDb db, ProcessTreeTracker tracker, UnpackService unpack) =>
        {
            unpack.SaveCoverFromDataUrl(id, request.DataUrl);
            return GameResponse(db.GetGame(id), tracker);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(36 * 1024 * 1024));
        api.MapGet("/games/{id}/archives", (string id, GalToolDb db, EngineDetector detector) =>
        {
            if (db.GetGame(id) is not { } game) return Results.NotFound();
            var archives = Directory.Exists(game.FolderPath)
                ? detector.DiscoverResources(game.FolderPath)
                : game.ArchiveFiles;
            return Results.Ok(new
            {
                gameId = game.Id, game.Engine, game.EngineConfidence, game.EngineEvidence,
                game.UnpackerHint, archives
            });
        });

        api.MapGet("/settings", (GalToolDb db) => db.GetSettings());
        api.MapPut("/settings", (AppSettings settings, GalToolDb db) =>
        {
            db.SaveSettings(settings);
            return settings;
        });
        api.MapGet("/rules", (RulePackService rules) => rules.GetStatus());
        api.MapPost("/rules/import", async (ImportRequest request, RulePackService rules, UnpackService unpack) =>
        {
            var result = rules.ImportRuleFile(request.FilePath);
            await unpack.ReloadAsync();
            return result;
        });
        var archives = api.MapGroup("/unpack");
        archives.MapGet("/status", (UnpackService unpack) => unpack.GetStatusAsync());
        archives.MapGet("/schemes", async (string? formatTag, string? query, UnpackService unpack) =>
            new { schemes = await unpack.ListSchemesAsync(formatTag, query) });
        archives.MapPost("/open", (OpenArchiveRequest request, UnpackService unpack) =>
            unpack.OpenArchiveAsync(request.ArchivePath, request.SchemeName));
        archives.MapPost("/preview", (PreviewEntryRequest request, UnpackService unpack) =>
            unpack.PreviewEntryAsync(request.ArchivePath, request.EntryName, request.SchemeName));
        archives.MapGet("/file/{token}", (string token, UnpackService unpack) =>
            unpack.TryResolveFileToken(token, out var filePath, out var mimeType)
                ? Results.File(filePath, mimeType, enableRangeProcessing: true)
                : Results.NotFound());
        archives.MapPost("/extract", (ExtractEntriesRequest request, UnpackService unpack) =>
            unpack.ExtractEntriesAsync(request));
        archives.MapPost("/recover-names", (RecoverNamesRequest request, UnpackService unpack) =>
            unpack.RecoverNamesAsync(request.ArchivePath));
        archives.MapPost("/open-output", (OutputRequest request) =>
        {
            if (!Directory.Exists(request.Path)) return Results.NotFound();
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe")
            {
                ArgumentList = { Path.GetFullPath(request.Path) }
            });
            return Results.Ok(new { ok = true });
        });
        archives.MapPost("/save-png", (SavePngRequest request, GalToolDb db) =>
        {
            const string prefix = "data:image/png;base64,";
            if (string.IsNullOrWhiteSpace(request.DataUrl) || !request.DataUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "无效的 PNG 数据" });
            var bytes = Convert.FromBase64String(request.DataUrl[prefix.Length..]);
            var safeName = string.Concat((request.DefaultFileName ?? "composed.png")
                .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            if (!safeName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) safeName += ".png";
            var initialDir = db.GetSettings().UnpackOutputRoot;
            var picked = form.PickSaveFile("导出合成 PNG", safeName, "PNG 图片 (*.png)|*.png|所有文件 (*.*)|*.*", initialDir);
            if (picked.Cancelled || string.IsNullOrWhiteSpace(picked.Path))
                return Results.Ok(new { ok = true, cancelled = true, savedPath = (string?)null });
            var dir = Path.GetDirectoryName(picked.Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(picked.Path, bytes);
            return Results.Ok(new { ok = true, cancelled = false, savedPath = picked.Path });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(36 * 1024 * 1024));
        api.MapPost("/dialog/pick-folder", (DialogOptions? options) => form.PickFolder(options));
        api.MapPost("/dialog/pick-file", (DialogOptions? options) => form.PickFile(options));
    }

    private static IResult GameResponse(GameItem? game, ProcessTreeTracker tracker)
    {
        if (game is null) return Results.NotFound();
        game.IsRunning = tracker.IsRunning(game.Id);
        return Results.Ok(game);
    }
}
