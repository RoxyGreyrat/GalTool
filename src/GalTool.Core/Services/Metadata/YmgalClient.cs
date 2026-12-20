using System.Net;
using System.Text.Json;
using GalTool.Core.Models;
using static GalTool.Core.Services.Metadata.MetadataJson;

namespace GalTool.Core.Services.Metadata;

public sealed class YmgalClient(MetadataHttpClient http)
{
    private const string Site = "https://www.ymgal.games";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _expires;

    private static string? ClientId => Environment.GetEnvironmentVariable("GALTOOL_YMGAL_CLIENT_ID");
    private static string? ClientSecret => Environment.GetEnvironmentVariable("GALTOOL_YMGAL_CLIENT_SECRET");
    internal static bool Configured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    internal Task<JsonElement> RequestTokenAsync(CancellationToken ct)
    {
        if (!Configured) throw new InvalidDataException("YMGal credentials are not configured.");
        return http.JsonAsync(Site + "/oauth/token", ct, form: new()
        {
            ["grant_type"] = "client_credentials", ["client_id"] = ClientId!,
            ["client_secret"] = ClientSecret!, ["scope"] = "public"
        });
    }

    private async Task<string> TokenAsync(string? rejected, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_token != null && _token != rejected && _expires > DateTimeOffset.UtcNow) return _token;
            var json = await RequestTokenAsync(ct);
            _token = json.Text("access_token") ?? throw new InvalidDataException("Missing YMGal token.");
            _expires = DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, (json.Int("expires_in") ?? 2400) - 60));
            return _token;
        }
        finally { _gate.Release(); }
    }

    private async Task<JsonElement> Fetch(string path, CancellationToken ct)
    {
        var url = Site + "/open/archive" + path;
        var token = await TokenAsync(null, ct);
        try { return (await http.JsonAsync(url, ct, bearer: token, version: true)).Field("data"); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            return (await http.JsonAsync(url, ct, bearer: await TokenAsync(token, ct), version: true)).Field("data");
        }
    }

    private static ScrapedGameData Map(JsonElement game)
    {
        var id = game.Text("gid", "id")!;
        var title = game.Text("chineseName", "name")!;
        var org = game.Text("orgName") ?? game.Rows("releases").Select(r => r.Text("orgName")).OfType<string>().FirstOrDefault();
        return new()
        {
            Source = "ymgal", SourceId = id, YmgalId = id, SourceUrl = Site + "/archive/" + id,
            Title = title, CnTitle = game.Text("chineseName"), OriginalTitle = game.Text("name") == title ? null : game.Text("name"),
            Released = game.Text("releaseDate"), CoverUrl = game.Text("mainImg"), Developers = org == null ? [] : [org],
            Rating = game.Number("score") * 10, Description = game.Text("introduction"), CnDescription = game.Text("introduction")
        };
    }

    private async Task<List<ScrapedGameData>> Search(string keyword, CancellationToken ct)
    {
        var data = await Fetch("/search-game?keyword=" + Uri.EscapeDataString(keyword) + "&pageNum=1&pageSize=10&mode=list", ct);
        return data.Rows("result").Where(g => g.Text("gid", "id") != null && g.Text("name", "chineseName") != null).Select(Map).ToList();
    }

    public async Task<List<SearchCandidate>> SearchAsync(string query, CancellationToken ct = default) =>
        (await Search(query, ct)).Select(g => g.Candidate()).ToList();

    private async Task<ScrapedGameData?> Pick(string name, double threshold, CancellationToken ct) =>
        (await Search(name, ct)).Select(d => (Game: d, Score: BangumiClient.MatchScore(d, name)))
            .Where(x => x.Score >= threshold).OrderByDescending(x => x.Score).Select(x => x.Game).FirstOrDefault();

    public async Task<string?> FindIdByNameAsync(string name, CancellationToken ct = default) =>
        (await Pick(name, .3, ct))?.SourceId;

    public async Task<ScrapedGameData?> ScrapeByNameAsync(string name, CancellationToken ct = default)
    {
        var item = await Pick(name, .4, ct);
        if (item == null) return null;
        try
        {
            if (await GetByIdAsync(item.SourceId, ct) is { } detail)
            {
                item.CnDescription = item.Description = detail.Description;
                item.CoverUrl ??= detail.CoverUrl;
                item.CnTitle ??= detail.CnTitle;
                if (item.Developers.Count == 0) item.Developers = detail.Developers;
            }
        }
        catch (Exception e) when (IsRequestFailure(e, ct)) { }
        return item;
    }

    public async Task<ScrapedGameData?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        var game = (await Fetch("?gid=" + NumericId(id), ct)).Field("game");
        return game.Text("gid") == id && game.Text("name", "chineseName") != null ? Map(game) : null;
    }

    public async Task<List<CharacterEntry>> GetCharactersAsync(string id, CancellationToken ct = default)
    {
        var data = await Fetch("?gid=" + NumericId(id), ct);
        var map = data.Field("cidMapping");
        var rows = data.Field("game").Rows("characters").Select(c =>
            (Character: c, Id: c.Text("cid"), Info: map.Field(c.Text("cid") ?? "")))
            .Where(r => r.Id != null && r.Info.Text("name") != null).Take(4);
        var entries = await Task.WhenAll(rows.Select(async row =>
        {
            var cv = row.Character.Text("cv", "cvName") ?? row.Info.Text("cv");
            var entry = new CharacterEntry
            {
                Name = row.Info.Text("name")!, Role = row.Character.Int("characterPosition") == 1 ? "主角" : "配角",
                ImageUrl = row.Info.Text("mainImg"), Aliases = row.Info.Strings("aliases")
            };
            try
            {
                var detail = (await Fetch("?cid=" + NumericId(row.Id!), ct)).Field("character");
                entry.ImageUrl ??= detail.Text("mainImg");
                cv ??= detail.Text("cv", "cvName");
            }
            catch (Exception e) when (IsRequestFailure(e, ct)) { }
            if (!TitleSimilarity.IsPlaceholderCv(cv)) { entry.Cv = cv; entry.CvSource = "ymgal"; }
            return entry;
        }));
        return entries.ToList();
    }
}
