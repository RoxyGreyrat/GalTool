using System.Text.Json;
using System.Text.RegularExpressions;
using GalTool.Core.Models;
using static GalTool.Core.Services.Metadata.TitleSimilarity;

namespace GalTool.Core.Services.Metadata;

public sealed class VndbClient(MetadataHttpClient http)
{
    private const string Api = "https://api.vndb.org/kana/";
    private const string Fields = "id,title,alttitle,aliases,titles{lang,title,official,main},image.url,released," +
        "developers.name,description,rating,votecount,tags{name,category,rating,spoiler}";

    private async Task<List<JsonElement>> Query(string endpoint, object body, CancellationToken ct) =>
        (await http.JsonAsync(Api + endpoint, ct, body)).Rows("results").ToList();

    private static ScrapedGameData Map(JsonElement vn)
    {
        var titles = vn.Rows("titles").ToArray();
        var zh = titles.Where(t => t.Text("lang")?.StartsWith("zh") == true && t.Text("title") != null)
            .OrderByDescending(t => t.Text("lang")!.Contains("hans", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(t => t.Field("official").ValueKind == JsonValueKind.True).FirstOrDefault();
        var id = vn.Text("id")!;
        return new()
        {
            Source = "vndb", SourceId = id, VndbId = id, SourceUrl = "https://vndb.org/" + id,
            Title = vn.Text("title")!, OriginalTitle = vn.Text("alttitle"), CnTitle = zh.Text("title"),
            CoverUrl = vn.Field("image").Text("url"), Released = vn.Text("released"),
            Description = vn.Text("description"), Rating = vn.Number("rating"), Votecount = vn.Int("votecount"),
            Developers = vn.Rows("developers").Select(d => d.Text("name")).OfType<string>().ToList(),
            Aliases = vn.Strings("aliases"),
            AlternateTitles = titles.Select(t => t.Text("title")).OfType<string>().Distinct().ToList(),
            Genres = vn.Rows("tags").Where(t => t.Text("category") == "cont" && (t.Number("spoiler") ?? 0) == 0 && t.Number("rating") >= 1.5)
                .OrderByDescending(t => t.Number("rating")).Select(t => t.Text("name")).OfType<string>().Distinct().Take(8).ToList()
        };
    }

    private static string Norm(string s) => Regex.Replace(s.Trim().ToLowerInvariant(), @"\s+", " ");
    public static string Compact(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff]+", "");
    public static bool SeriesNumberMismatch(string query, string name)
    {
        const string pattern = @"(?<!\d)[0-9]{1,2}$";
        var number = Regex.Match(query, pattern);
        return number.Success && number.Value != Regex.Match(name, pattern).Value;
    }

    private static IEnumerable<string> Names(ScrapedGameData item) =>
        new[] { item.Title, item.OriginalTitle, item.CnTitle }.OfType<string>().Concat(item.Aliases).Concat(item.AlternateTitles)
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(Norm).Distinct();

    public static (int Score, bool Verified) ScoreVndbCandidate(ScrapedGameData item, string query)
    {
        var q = Norm(query);
        if (q.Length == 0) return (0, false);
        var qc = Compact(q);
        static bool Ratio(string a, string b) => Math.Min(a.Length, b.Length) >= Math.Max(4, Math.Max(a.Length, b.Length) * .6);
        static bool Covers(string a, string b) => b.Length >= Math.Max(4, a.Length * .8);
        static bool Prefix(string a, string b) => a.StartsWith(b, StringComparison.Ordinal) && Covers(a, b);
        int score = 0;
        foreach (var n in Names(item))
        {
            if (SeriesNumberMismatch(q, n)) continue;
            var nc = Compact(n);
            if (n == q || (qc.Length >= 4 && nc == qc)) { score = 100; break; }
            var min = Math.Min(q.Length, n.Length);
            var compactMin = Math.Min(qc.Length, nc.Length);
            if (min >= 3 && (Prefix(q, n) || Prefix(qc, nc) || n.StartsWith(q, StringComparison.Ordinal) ||
                (qc.Length > 0 && nc.Length >= 4 && nc.StartsWith(qc, StringComparison.Ordinal))))
                score = Math.Max(score, 70);
            else if ((min >= 3 && (n.Contains(q) ? Ratio(q, n) : q.Contains(n) && Covers(q, n))) ||
                (compactMin >= 4 && Ratio(qc, nc) && (nc.Contains(qc) || qc.Contains(nc))))
                score = Math.Max(score, 45);
            else if (min >= 3 && Covers(q, n))
            {
                var normal = SimilarityOf(q, n);
                var compact = compactMin >= 4 ? SimilarityOf(qc, nc) : 0;
                var sim = Math.Max(normal, compact);
                if (sim >= .62 && (compact > normal ? Ratio(qc, nc) : Ratio(q, n)))
                    score = Math.Max(score, (int)Math.Round(sim * 40, MidpointRounding.AwayFromZero));
            }
        }
        bool verified = score != 0;
        if (Regex.Match(q, @"(?:19|20)\d{2}") is { Success: true } year && item.Released?.StartsWith(year.Value) == true)
            score += 10;
        return (score + (item.CoverUrl != null ? 1 : 0), verified);
    }

    public static List<string> QueryVariants(string name)
    {
        static string Clean(string value)
        {
            var cleaned = Regex.Replace(value, @"\b(remake|remaster(ed)?|full ?voice|hd|dlc|season|director'?s cut|(?:19|20)\d{2})\b|高清|重置版|重制版|完整版|汉化版|官方中文|合集|收藏版|限定版|导演剪辑版|终极版|豪华版", " ", RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
            return cleaned.Length == 0 ? value.Trim() : cleaned;
        }
        var camel = Regex.Replace(Regex.Replace(name, "([a-z0-9])([A-Z])", "$1 $2"), "([A-Z]+)([A-Z][a-z])", "$1 $2");
        string[] variants = [Clean(name), Clean(camel)];
        return variants.Concat(variants.Select(v => Regex.Replace(v, @"[\s_-]*(fhd|full ?hd|hd|plus|remaster(ed)?|ex|extra\d?|rb|r18)$",
            "", RegexOptions.IgnoreCase).Trim())).Where(v => v.Length >= 2).Distinct().ToList();
    }

    public async Task<string?> ResolveVndbVnIdAsync(string id, CancellationToken ct = default)
    {
        var raw = id.Trim().ToLowerInvariant();
        if (Regex.IsMatch(raw, "^[0-9]+$")) raw = "v" + raw;
        if (Regex.IsMatch(raw, "^v[0-9]{1,10}$")) return raw;
        if (!Regex.IsMatch(raw, "^r[0-9]{1,10}$")) return null;
        var result = await Query("release", new { filters = new[] { "id", "=", raw }, fields = "id,vns{id}", results = 1 }, ct);
        return result.FirstOrDefault().Rows("vns").FirstOrDefault().Text("id");
    }

    public async Task<ScrapedGameData?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        if (await ResolveVndbVnIdAsync(id, ct) is not { } vn) return null;
        var rows = await Query("vn", new { filters = new[] { "id", "=", vn }, fields = Fields, results = 1 }, ct);
        return rows.Where(v => v.Text("id") == vn && v.Text("title") != null).Select(Map).FirstOrDefault();
    }

    private async Task<List<ScrapedGameData>> Search(string query, int results, CancellationToken ct) =>
        (await Query("vn", new { filters = new[] { "search", "=", query }, fields = Fields, results, sort = "searchrank" }, ct))
            .Where(v => v.Text("id") != null && v.Text("title") != null).Select(Map).ToList();

    public async Task<List<SearchCandidate>> SearchListAsync(string query, CancellationToken ct = default) =>
        (await Search(query, 12, ct)).Select(v => v.Candidate()).ToList();

    public async Task<ScrapedGameData?> ScrapeByNamesAsync(IEnumerable<string> names, CancellationToken ct = default)
    {
        var lists = SearchableNames(names).Select(QueryVariants).ToList();
        var queries = lists.SelectMany(v => v.Take(1)).Concat(lists.SelectMany(v => v.Skip(1))).Distinct().Take(4);
        ScrapedGameData? best = null;
        int high = 0;
        foreach (var q in queries)
        {
            List<ScrapedGameData> results;
            try { results = await Search(q, 10, ct); }
            catch (Exception e) when (best != null && MetadataJson.IsRequestFailure(e, ct)) { break; }
            foreach (var item in results.OrderByDescending(i => i.CnTitle != null).ThenByDescending(i => i.Votecount).ThenByDescending(i => i.Rating))
            {
                var (score, verified) = ScoreVndbCandidate(item, q);
                var normalized = Norm(q);
                var possible = Names(item).Where(n => !SeriesNumberMismatch(normalized, n)).ToList();
                if (possible.Count == 0 || (normalized.Length <= 6 && !possible.Any(n => n.StartsWith(normalized, StringComparison.Ordinal)))) continue;
                if (results.Count == 1 && q.Length >= 6) score = Math.Max(score, 55);
                else if (!verified) continue;
                if (score > high) (best, high) = (item, score);
            }
            if (high >= 100) break;
        }
        return best;
    }

    private static object[] ByVn(string id) => ["vn", "=", new[] { "id", "=", id }];
    public async Task<List<CharacterEntry>> GetCharactersAsync(string id, CancellationToken ct = default)
    {
        if (await ResolveVndbVnIdAsync(id, ct) is not { } vn) return [];
        var rows = await Query("character", new
        {
            filters = ByVn(vn), fields = "id,name,original,aliases,image.url,vns{id,role}", sort = "id", results = 100
        }, ct);
        List<CharacterEntry> list = [];
        foreach (var c in rows)
        {
            var games = c.Rows("vns").ToList();
            var role = games.FirstOrDefault(v => v.Text("id") == vn).Text("role");
            if (role == null || (role == "appears" && games.Any(v => v.Text("id") != vn)) ||
                c.Text("original", "name") is not { } name) continue;
            list.Add(new()
            {
                Name = name, ImageUrl = c.Field("image").Text("url"),
                Aliases = c.Strings("aliases").Append(c.Text("name")).OfType<string>().Where(a => a != name).Distinct().ToList(),
                Role = role switch { "main" => "主角", "primary" => "主要人物", "side" => "次要人物", "appears" => "仅出现", _ => role }
            });
        }
        return list;
    }

    public async Task<List<CoverCandidate>> GetCoversAsync(string id, CancellationToken ct = default)
    {
        if (await ResolveVndbVnIdAsync(id, ct) is not { } vn) return [];
        var rows = await Query("release", new
        {
            filters = ByVn(vn), fields = "id,title,released,images.url,images.dims", sort = "released", reverse = true, results = 100
        }, ct);
        List<CoverCandidate> covers = [];
        HashSet<string> seen = [];
        foreach (var release in rows)
        foreach (var image in release.Rows("images"))
        {
            if (image.Text("url") is not { } url || !seen.Add(url)) continue;
            var dims = image.Rows("dims").Select(d => int.TryParse(d.ToString(), out int n) ? n : (int?)null).ToArray();
            covers.Add(new(url, "vndb", release.Text("released"), release.Text("title"), dims.ElementAtOrDefault(0), dims.ElementAtOrDefault(1)));
        }
        return covers;
    }
}
