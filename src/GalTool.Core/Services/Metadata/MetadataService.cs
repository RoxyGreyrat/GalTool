using System.Text.RegularExpressions;
using GalTool.Core.Data;
using GalTool.Core.Models;
using static GalTool.Core.Services.Metadata.MetadataJson;
using static GalTool.Core.Services.Metadata.TitleSimilarity;

namespace GalTool.Core.Services.Metadata;

public sealed partial class MetadataService(GalToolDb db, MetadataHttpClient http, VndbClient vndb,
    BangumiClient bangumi, YmgalClient ymgal, CngalClient cngal) : IAsyncDisposable
{
    private static readonly string[] Sources = ["vndb", "bangumi", "ymgal", "cngal"];

    private static (string Source, string Id)? IdFromQuery(string source, string q)
    {
        if (source != "all" && Regex.IsMatch(q, @"^[0-9]{1,10}$"))
            return (source, source == "vndb" ? "v" + q : q);
        if (source is "all" or "vndb" && Regex.IsMatch(q, @"^[vr][0-9]{1,9}$", RegexOptions.IgnoreCase))
            return ("vndb", q.ToLowerInvariant());
        (string Source, string Pattern)[] patterns =
        [
            ("vndb", @"vndb\.org/([vr][0-9]{1,9})"),
            ("bangumi", @"(?:bgm\.tv|bangumi\.tv|chii\.in)/subject/([0-9]{1,9})"),
            ("ymgal", @"ymgal\.games/\S*?([0-9]{3,9})"),
            ("cngal", @"cngal\.org/\S*?([0-9]{3,9})")
        ];
        foreach (var (site, pattern) in patterns)
        {
            if (source != "all" && source != site) continue;
            var m = Regex.Match(q, @"(?:^|[./])" + pattern + @"(?![0-9])", RegexOptions.IgnoreCase);
            if (m.Success) return (site, m.Groups[1].Value.ToLowerInvariant());
        }
        return null;
    }

    private Task<ScrapedGameData?> ById(string source, string id, CancellationToken ct) => source switch
    {
        "vndb" => vndb.GetByIdAsync(id, ct),
        "bangumi" => bangumi.GetByIdAsync(id, ct),
        "ymgal" => ymgal.GetByIdAsync(id, ct),
        "cngal" => cngal.GetByIdAsync(id, ct),
        _ => throw new ArgumentException("Invalid source.")
    };

    private Task<List<SearchCandidate>> Search(string source, string q, CancellationToken ct) => source switch
    {
        "vndb" => vndb.SearchListAsync(q, ct),
        "bangumi" => bangumi.SearchListAsync(q, ct),
        "ymgal" => ymgal.SearchAsync(q, ct),
        "cngal" => cngal.SearchAsync(q, ct),
        _ => throw new ArgumentException("Invalid source.")
    };

    public async Task<SearchResponse> SearchCandidatesAsync(string query, string source = "all", CancellationToken ct = default)
    {
        http.BeginOperation();
        query = query.Trim();
        source = source.Trim().ToLowerInvariant();
        if (query.Length is 0 or > 512 || (source != "all" && !Sources.Contains(source)))
            return new(false, source, false, false, [], [], "无效的搜索词或数据源");
        var exact = IdFromQuery(source, query);
        string[] targets = exact.HasValue ? [exact.Value.Source] : source == "all"
            ? Sources.Where(s => s != "ymgal" || YmgalClient.Configured).ToArray() : [source];
        async Task<SearchGroup> Run(string site)
        {
            if (site == "ymgal" && !YmgalClient.Configured)
                return new(site, [], "请按 README 配置 YMGal 环境变量并重启");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                if (exact.HasValue)
                {
                    var one = await ById(site, exact.Value.Id, timeout.Token);
                    return new(site, one == null ? [] : [one.Candidate()]);
                }
                return new(site, await Search(site, query, timeout.Token));
            }
            catch (Exception e) when (IsRequestFailure(e, ct)) { return new(site, [], Failure(e)); }
        }
        var groups = await Task.WhenAll(targets.Select(Run));
        var ok = groups.Any(g => g.Error == null);
        return new(ok, source, exact.HasValue, http.ProxyFallback, groups.SelectMany(g => g.Candidates).ToList(),
            groups.ToList(), ok ? null : groups[0].Error);
    }

    internal static string Failure(Exception e) => e switch
    {
        HttpRequestException { StatusCode: { } code } => $"HTTP {(int)code}",
        OperationCanceledException => "请求超时",
        ArgumentException or FormatException => "无效的请求参数或网络配置",
        _ => "请求失败，请检查网络或代理设置"
    };

    private static async Task<T?> Optional<T>(Func<CancellationToken, Task<T?>> run, CancellationToken ct, int seconds = 15)
        where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try { return await run(timeout.Token); }
        catch (Exception e) when (IsRequestFailure(e, ct)) { return null; }
    }

    private static List<string> LocalNames(GameItem game)
    {
        var hints = ReadLocalHints(game.FolderPath);
        var names = FilterCandidateNames([Path.GetFileName(Path.TrimEndingDirectorySeparator(game.FolderPath)),
            .. hints.Titles, game.PeProductName, StripFileExtension(Path.GetFileName(game.ExePath))]);
        return SearchableNames(names).OrderBy(LooksLikeCodeName).ToList();
    }

    private static bool LatinCoverageMiss(string query, ScrapedGameData hit)
    {
        static bool Latin(string s) => Regex.IsMatch(s, "[A-Za-z]") && !Regex.IsMatch(s, @"[\u3040-\u30ff\u3400-\u9fff]");
        static IEnumerable<string> Tokens(string s) => Regex.Matches(s.ToLowerInvariant(), "[a-z0-9]+")
            .Select(m => m.Value).Where(t => t.Length > 1 && !t.All(char.IsDigit) &&
                !Regex.IsMatch(t, "^(r18|adult|chs|cht|cn|sc|tc|zh|jp|ja|en|repack|crack|cracked|steam|dmm|dlsite|getchu|fanza|nsp|iso|pc|win|windows)$"));
        var titles = new[] { hit.Title, hit.OriginalTitle, hit.CnTitle }.OfType<string>().ToArray();
        if (!Latin(query) || !titles.Any(Latin)) return false;
        var have = titles.SelectMany(Tokens).ToHashSet();
        var words = Tokens(query).ToList();
        return words.Count > 0 && words.Count(w => !have.Contains(w)) * 2 >= words.Count;
    }

    private async Task<ScrapedGameData?> FindByNames(string site, IEnumerable<string> names, CancellationToken ct,
        HashSet<string>? aliases = null)
    {
        ScrapedGameData? best = null;
        double high = 0;
        foreach (var name in names)
        {
            ScrapedGameData? hit;
            try
            {
                hit = await (site switch
                {
                    "bangumi" => bangumi.SearchBestAsync(name, aliases?.Contains(name) == true, ct),
                    "ymgal" => ymgal.ScrapeByNameAsync(name, ct),
                    "cngal" => cngal.ScrapeByNameAsync(name, ct),
                    _ => throw new ArgumentException("Invalid source.")
                });
            }
            catch (Exception e) when (IsRequestFailure(e, ct) || (best != null && e is OperationCanceledException))
            {
                // A failed host should not consume the budget again for every spelling.
                break;
            }
            if (hit == null) continue;
            var score = hit.AliasHit ? 1 : BangumiClient.MatchScore(hit, name);
            if (aliases == null)
            {
                if (!LatinCoverageMiss(name, hit)) return hit;
                continue;
            }
            // Only attach extra IDs, descriptions and scores to a verified title.
            if (score >= .75 && score > high) (best, high) = (hit, score);
            if (high >= .95) break;
        }
        return best;
    }

    private async Task Enrich(ScrapedGameData data, List<string> tried, CancellationToken ct)
    {
        var canonical = new[] { data.OriginalTitle, data.Title, data.CnTitle }.OfType<string>().Distinct().ToArray();
        var aliases = data.Aliases.Except(canonical, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = canonical.Concat(aliases).Concat(data.AlternateTitles).Distinct().Where(n => n.Length is >= 2 and <= 200).Take(6).ToArray();
        Task<ScrapedGameData?> Lookup(string site)
        {
            if (site == data.Source) return Task.FromResult<ScrapedGameData?>(data);
            if (site == "ymgal" && !YmgalClient.Configured) return Task.FromResult<ScrapedGameData?>(null);
            if (!tried.Contains(site)) tried.Add(site);
            return Optional(token => FindByNames(site, names, token, aliases), ct, 12);
        }
        var results = await Task.WhenAll(Lookup("bangumi"), Lookup("ymgal"), Lookup("cngal"));
        var bgm = results[0];
        var ym = results[1];
        var cn = results[2];
        data.BangumiId ??= bgm?.BangumiId;
        data.YmgalId ??= ym?.YmgalId;
        data.CngalId ??= cn?.CngalId;
        data.BgmRating ??= bgm?.BgmRating;
        data.BgmVotes ??= bgm?.BgmVotes;
        if (bgm?.Genres.Count > 0) data.Genres = bgm.Genres;
        data.CnTitle ??= ym?.CnTitle ?? cn?.CnTitle ?? bgm?.CnTitle;
        data.CnDescription ??= ym?.CnDescription ?? cn?.CnDescription ?? bgm?.CnDescription;
        data.CoverUrl ??= bgm?.CoverUrl ?? ym?.CoverUrl ?? cn?.CoverUrl;
        if (data.Developers.Count == 0)
            data.Developers = results.OfType<ScrapedGameData>().FirstOrDefault(d => d.Developers.Count > 0)?.Developers ?? [];
    }

    public Task<ScrapeGameResponse> ScrapeGameAsync(string gameId, bool force = false, CancellationToken ct = default) =>
        Scrape(gameId, null, null, force, ct);

    public Task<ScrapeGameResponse> ApplyMatchAsync(string gameId, string source, string sourceId, CancellationToken ct = default) =>
        Scrape(gameId, source.Trim().ToLowerInvariant(), sourceId.Trim(), true, ct);

    private async Task<ScrapeGameResponse> Scrape(string id, string? pinSource, string? pinId, bool force, CancellationToken ct)
    {
        http.BeginOperation();
        var game = db.GetGame(id);
        List<string> tried = [];
        ScrapeGameResponse Fail(string message) => new(false, game, null, tried, http.ProxyFallback, Error: message);
        if (game == null) return Fail("游戏不存在");
        bool manual = pinSource != null;
        var source = pinSource ?? game.ManualMatchSource;
        var key = pinId ?? game.ManualMatchId;
        ScrapedGameData? data = null;
        if (manual || (!string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(key)))
        {
            if (source == null || key == null || !Sources.Contains(source) || IdFromQuery(source, key) is not { } exact)
                return Fail("无效的数据源或编号");
            tried.Add(source);
            try { data = await ById(source, exact.Id, ct); }
            catch (Exception e) when (IsRequestFailure(e, ct)) { return Fail(Failure(e)); }
            if (manual) pinId = exact.Id;
        }
        else
        {
            var names = LocalNames(game);
            if (names.Count == 0) return Fail("没有可用的游戏名称");
            tried.Add("vndb");
            data = await Optional(token => vndb.ScrapeByNamesAsync(names, token), ct, 30);
            foreach (var site in Sources.Skip(1))
            {
                if (data != null) break;
                if (site == "ymgal" && !YmgalClient.Configured) continue;
                tried.Add(site);
                data = await Optional(token => FindByNames(site, names.Take(3), token), ct, 10);
            }
        }
        if (data == null) return Fail("未找到匹配的游戏，请检查网络或手动匹配");
        await Enrich(data, tried, ct);
        byte[]? bytes = null;
        string? warning = null;
        if ((manual || !game.CoverLocked) && data.CoverUrl is { } url &&
            (force || game.CoverUrl != url || !File.Exists(game.CoverPath)))
        {
            try { bytes = (await http.DownloadImageAsync(url, ct)).bytes; }
            catch (Exception e) when (IsRequestFailure(e, ct)) { warning = "封面下载失败，已保留原封面"; }
        }
        ct.ThrowIfCancellationRequested();
        string? Publish() => bytes == null ? null : PublishCover(id, bytes);
        var saved = db.CommitMetadata(id, data, Publish, manual, pinSource, pinId, manual ? null : game);
        return saved == null ? Fail("游戏已移除或匹配已更改") : new(true, saved, data.Source, tried, http.ProxyFallback, warning);
    }

    private string PublishCover(string gameId, byte[] bytes) =>
        MetadataHttpClient.PublishImage(bytes, Path.Combine(db.DataDirectory, "covers"), gameId);
}
