using System.Text.Json;
using System.Text.RegularExpressions;
using GalTool.Core.Models;
using static GalTool.Core.Services.Metadata.TitleSimilarity;
using static GalTool.Core.Services.Metadata.MetadataJson;

namespace GalTool.Core.Services.Metadata;

public sealed class CngalClient(MetadataHttpClient http)
{
    private const string Api = "https://api.cngal.org/api/";
    private Task<JsonElement> Entry(string id, CancellationToken ct) =>
        http.JsonAsync(Api + "entries/GetEntryView/" + NumericId(id), ct);

    private static ScrapedGameData Map(JsonElement entry)
    {
        var id = entry.Text("id")!;
        var name = entry.Text("name")!;
        var date = entry.Rows("releases").Select(r => r.Text("time")).OfType<string>().FirstOrDefault();
        return new()
        {
            Source = "cngal", SourceId = id, CngalId = id, SourceUrl = "https://www.cngal.org/entries/index/" + id,
            Title = name, CnTitle = Regex.IsMatch(name, @"[\u4e00-\u9fff]") ? name : null,
            Released = date is { Length: > 10 } ? date[..10] : date, CoverUrl = entry.Text("mainPicture", "mainImage"),
            Developers = entry.Rows("productionGroups").Select(g => g.Text("displayName", "name")).OfType<string>().ToList(),
            Description = entry.Text("briefIntroduction"), CnDescription = entry.Text("briefIntroduction")
        };
    }

    public async Task<List<SearchCandidate>> SearchAsync(string query, CancellationToken ct = default)
    {
        var json = await http.JsonAsync(Api + "home/Search?Types=Game&Text=" + Uri.EscapeDataString(query), ct);
        return json.Field("pagedResultDto").Rows("data").Select(r => r.Field("entry"))
            .Where(e => e.Text("id") != null && e.Text("name") != null).Select(e => Map(e).Candidate()).ToList();
    }

    public async Task<string?> FindIdByNameAsync(string name, CancellationToken ct = default, double threshold = .32)
    {
        var list = await SearchAsync(name, ct);
        return PickBest(name, list.Where(c => !VndbClient.SeriesNumberMismatch(name, c.Title)), c => c.Title, threshold)?.Id;
    }

    public async Task<ScrapedGameData?> ScrapeByNameAsync(string name, CancellationToken ct = default) =>
        await FindIdByNameAsync(name, ct, .45) is { } id ? await GetByIdAsync(id, ct) : null;

    public async Task<ScrapedGameData?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        var entry = await Entry(id, ct);
        return entry.Text("name") != null && entry.Text("id") == id ? Map(entry) : null;
    }

    public async Task<List<CharacterEntry>> GetCharactersAsync(string id, CancellationToken ct = default) =>
        (await Entry(id, ct)).Rows("roles").Where(r => r.Text("name") != null).Take(12).Select(r =>
        {
            var cv = r.Text("cv");
            return new CharacterEntry
            {
                Name = r.Text("name")!, Role = r.Text("roleIdentity"), ImageUrl = r.Text("mainImage"),
                Aliases = r.Strings("aliases"), Cv = IsPlaceholderCv(cv) ? null : cv,
                CvSource = IsPlaceholderCv(cv) ? null : "cngal"
            };
        }).ToList();
}
