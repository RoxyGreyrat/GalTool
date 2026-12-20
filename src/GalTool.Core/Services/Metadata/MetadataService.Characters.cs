using GalTool.Core.Models;
using static GalTool.Core.Services.Metadata.TitleSimilarity;

namespace GalTool.Core.Services.Metadata;

public sealed partial class MetadataService
{
    public async Task<CharactersResponse> FetchCharactersAsync(string gameId, bool force = false, CancellationToken ct = default)
    {
        var game = db.GetGame(gameId);
        if (game == null) return new(false, [], false, "游戏不存在");
        ApplyManualCv(game);
        if (!force && game.Characters.Count > 0) return new(true, game.Characters, false);
        var names = new[] { game.OriginalTitle, game.Title, Path.GetFileName(game.FolderPath) }
            .OfType<string>().Where(n => n.Length >= 2).Distinct().ToArray();

        async Task<List<CharacterEntry>?> Extra(string? id, Func<string, CancellationToken, Task<string?>> find,
            Func<string, CancellationToken, Task<List<CharacterEntry>>> fetch, CancellationToken token)
        {
            if (!string.IsNullOrWhiteSpace(id)) return await fetch(id, token);
            foreach (var name in names)
            {
                if (await find(name, token) is not { } key) continue;
                var list = await fetch(key, token);
                if (list.Count > 0) return list;
            }
            return [];
        }

        var vn = string.IsNullOrWhiteSpace(game.VndbId) ? Task.FromResult<List<CharacterEntry>?>([]) :
            Optional<List<CharacterEntry>>(async token => await vndb.GetCharactersAsync(game.VndbId, token), ct);
        var bgm = string.IsNullOrWhiteSpace(game.BangumiId) ? Task.FromResult<List<CharacterEntry>?>([]) :
            Optional(token => bangumi.GetCharactersAsync(game.BangumiId, token), ct);
        var cn = Optional(token => Extra(game.CngalId, (n, t) => cngal.FindIdByNameAsync(n, t),
            cngal.GetCharactersAsync, token), ct);
        var ym = !YmgalClient.Configured ? Task.FromResult<List<CharacterEntry>?>([]) :
            Optional(token => Extra(game.YmgalId, ymgal.FindIdByNameAsync, ymgal.GetCharactersAsync, token), ct);
        var lists = await Task.WhenAll(vn, bgm, cn, ym);
        ct.ThrowIfCancellationRequested();
        bool incomplete = lists[0] == null || lists[1] == null ||
            (!string.IsNullOrWhiteSpace(game.VndbId) && lists[0]?.Count == 0) ||
            (lists[2] == null && game.CngalId != null) || (lists[3] == null && game.YmgalId != null);
        var chosen = lists.FirstOrDefault(l => l?.Count > 0) ?? [];
        if (chosen.Count == 0 && lists.Contains(null)) incomplete = true;
        if (incomplete && chosen.Count == 0) return new(true, game.Characters, true);
        var merged = MergeCharacters(chosen, lists.Skip(1).OfType<List<CharacterEntry>>().SelectMany(l => l));
        var saved = db.CommitCharacters(gameId, merged, game);
        return saved == null ? new(false, [], incomplete, "游戏已移除或匹配已更改") : new(true, saved.Characters, incomplete);
    }

    internal static List<CharacterEntry> MergeCharacters(List<CharacterEntry> chosen, IEnumerable<CharacterEntry> sources)
    {
        static IEnumerable<string> Keys(CharacterEntry c) =>
            c.Aliases.Prepend(c.Name).Select(NormalizeCharName).Where(n => n.Length > 0).Distinct();

        var index = sources.Where(c => !IsPlaceholderCv(c.Cv))
            .SelectMany(c => Keys(c).Select(key => (Key: key, Actor: c))).ToList();
        foreach (var character in chosen.Where(c => IsPlaceholderCv(c.Cv)))
        {
            var names = Keys(character).ToList();
            var match = index.FirstOrDefault(e => names.Contains(e.Key)).Actor;
            if (match == null)
            {
                double best = 0;
                foreach (var name in names.Where(n => n.Length >= 2))
                foreach (var (key, actor) in index)
                {
                    if (key.Length < 2) continue;
                    double score = SimilarityOf(name, key);
                    if (score >= .70 && score > best) (match, best) = (actor, score);
                }
            }
            character.Cv = match?.Cv;
            character.CvSource = match?.CvSource;
        }
        var portraits = chosen.Where(c => !string.IsNullOrWhiteSpace(c.ImageUrl)).ToList();
        return portraits.Count > 0 ? portraits : chosen;
    }

    public async Task<List<CoverCandidate>> GetCoverCandidatesAsync(string gameId, CancellationToken ct = default)
    {
        var game = db.GetGame(gameId) ?? throw new FileNotFoundException("游戏不存在");
        var vn = string.IsNullOrWhiteSpace(game.VndbId) ? Task.FromResult<List<CoverCandidate>?>([]) :
            Optional<List<CoverCandidate>>(async t => await vndb.GetCoversAsync(game.VndbId, t), ct);
        var bgm = string.IsNullOrWhiteSpace(game.BangumiId) ? null :
            await Optional(t => bangumi.GetByIdAsync(game.BangumiId, t), ct);
        var covers = await vn ?? [];
        if (bgm?.CoverUrl is { } url && !covers.Any(c => c.Url == url))
            covers.Add(new(url, "bangumi", bgm.Released, bgm.Title));
        if (File.Exists(game.CoverPath))
        {
            var current = game.CoverUrl ?? $"/api/games/{game.Id}/icon";
            int i = covers.FindIndex(c => c.Url == current);
            if (i >= 0) covers[i] = covers[i] with { IsCurrent = true };
            else covers.Insert(0, new(current, "current", IsCurrent: true));
        }
        return covers;
    }

    public async Task<GameItem?> SetCoverFromUrlAsync(string gameId, string url, CancellationToken ct = default)
    {
        if (db.GetGame(gameId) == null) return null;
        var (bytes, _) = await http.DownloadImageAsync(url, ct);
        ct.ThrowIfCancellationRequested();
        return db.CommitCover(gameId, () => PublishCover(gameId, bytes), url, true);
    }
}
