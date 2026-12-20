using System.Text.Json;
using System.Text.RegularExpressions;
using GalTool.Core.Data;
using GalTool.Core.Models;
using static GalTool.Core.Services.Metadata.TitleSimilarity;
using static GalTool.Core.Services.Metadata.MetadataJson;

namespace GalTool.Core.Services.Metadata;

public sealed class BangumiClient(MetadataHttpClient http, GalToolDb db)
{
    private const string Api = "https://api.bgm.tv";
    private const string TagNoise = @"^(pc|windows|ps[0-9]?|psp|psv|switch|ns|wii|wiiu|xbox|android|ios|web|游戏|galgame|eroge|18x|r18|r-18|全年龄|一般向|日本|汉化|汉化版|合集|系列|已完结|(?:19|20)\d{2})$";

    private Task<JsonElement> Fetch(string path, CancellationToken ct) =>
        http.JsonAsync(Api + path, ct, bearer: db.GetSettings().BangumiToken);

    private static IEnumerable<string> Developers(JsonElement json)
    {
        foreach (var item in json.Rows("infobox"))
        {
            var key = item.Text("key")?.ToLowerInvariant() ?? "";
            if (Regex.IsMatch(key, "日期|时间|date|year") ||
                !Regex.IsMatch(key, "开发|制作|发行|出品|品牌|会社|producer|publisher|developer|brand|studio")) continue;
            var value = item.Field("value");
            foreach (var v in value.ValueKind == JsonValueKind.Array ? value.Items() : [value])
            {
                var s = v.ValueKind == JsonValueKind.String ? v.ToString().Trim() : v.Text("v", "value");
                if (!string.IsNullOrWhiteSpace(s) && !Regex.IsMatch(s, @"\d{4}\s*[年\-/.]\s*\d{1,2}|\d{1,2}\s*月\s*\d{1,2}\s*日|^(19|20)\d{2}$"))
                    yield return s;
            }
        }
    }

    private static ScrapedGameData Map(JsonElement json)
    {
        var devs = Developers(json).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var id = json.Text("id")!;
        var title = json.Text("name_cn", "name")!;
        var rating = json.Field("rating");
        return new()
        {
            Source = "bangumi", SourceId = id, BangumiId = id, SourceUrl = "https://bgm.tv/subject/" + id,
            Title = title, CnTitle = json.Text("name_cn"), OriginalTitle = json.Text("name") == title ? null : json.Text("name"),
            CoverUrl = json.Field("images").Text("large", "common"), Released = json.Text("date", "air_date"),
            Developers = devs, Description = json.Text("summary"), CnDescription = json.Text("summary"),
            Rating = rating.Number("score") * 10, BgmRating = rating.Number("score"),
            Votecount = rating.Int("total"), BgmVotes = rating.Int("total"),
            Genres = json.Rows("tags").Where(t => t.Int("count") >= 2).OrderByDescending(t => t.Int("count"))
                .Select(t => t.Text("name")).OfType<string>().Where(t => !Regex.IsMatch(t, TagNoise, RegexOptions.IgnoreCase)
                    && !devs.Contains(t, StringComparer.OrdinalIgnoreCase)).Distinct().Take(8).ToList()
        };
    }

    public async Task<ScrapedGameData?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        var json = await Fetch("/v0/subjects/" + NumericId(id), ct);
        return json.Text("name") == null || json.Text("id") != id ? null : Map(json);
    }

    private async Task<List<ScrapedGameData>> Search(string query, CancellationToken ct)
    {
        var json = await Fetch("/search/subject/" + Uri.EscapeDataString(query) + "?type=4", ct);
        return json.Rows("list").Where(i => i.Text("id") != null && i.Text("name_cn", "name") != null).Select(Map).ToList();
    }

    public async Task<List<SearchCandidate>> SearchListAsync(string query, CancellationToken ct = default) =>
        (await Search(query, ct)).Select(d => d.Candidate()).ToList();

    internal static double MatchScore(ScrapedGameData data, string query) =>
        new[] { data.Title, data.CnTitle, data.OriginalTitle }.OfType<string>()
            .Where(t => !VndbClient.SeriesNumberMismatch(query, t))
            .Select(t => SimilarityOf(query, t)).DefaultIfEmpty().Max();

    public static bool TitleMatchesQuery(ScrapedGameData data, string query) => MatchScore(data, query) >= .75;

    public async Task<ScrapedGameData?> SearchBestAsync(string query, bool aliasQuery = false, CancellationToken ct = default)
    {
        var cleaned = Regex.Replace(Regex.Replace(query, "[-–—~〜～!！?？:：/、,，。.·]+", " "), @"\s+", " ").Trim();
        foreach (var keyword in new[] { query, cleaned }.Where(q => q.Length > 0).Distinct())
        {
            List<ScrapedGameData> list;
            try { list = await Search(keyword, ct); }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { continue; }
            if (list.Count == 0) continue;
            bool singleton = aliasQuery && list.Count == 1;
            var pick = list.MaxBy(d => MatchScore(d, keyword))!;
            if (!singleton && MatchScore(pick, keyword) < .4) continue;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (await GetByIdAsync(pick.SourceId, ct) is { } detail) { pick = detail; break; }
                }
                catch (Exception e) when (IsRequestFailure(e, ct)) { }
            }
            if (!singleton && !TitleMatchesQuery(pick, query) && !TitleMatchesQuery(pick, keyword)) continue;
            pick.AliasHit = singleton;
            return pick;
        }
        return null;
    }

    public async Task<List<CharacterEntry>?> GetCharactersAsync(string id, CancellationToken ct = default)
    {
        try
        {
            var json = await Fetch("/v0/subjects/" + NumericId(id) + "/characters", ct);
            if (json.ValueKind != JsonValueKind.Array) return null;
            return json.Items().Where(c => c.Text("name") != null).OrderBy(c => c.Int("type") ?? 9).Take(10).Select(c =>
            {
                var cv = c.Rows("actors").Select(a => a.Text("name")).FirstOrDefault(n => !IsPlaceholderCv(n));
                return new CharacterEntry
                {
                    Name = c.Text("name")!, Aliases = c.Strings("aliases"), Cv = cv, CvSource = cv == null ? null : "bangumi",
                    ImageUrl = c.Field("images").Text("grid", "large", "medium"), Role = c.Text("relation")
                };
            }).ToList();
        }
        catch (Exception e) when (IsRequestFailure(e, ct)) { return null; }
    }
}
