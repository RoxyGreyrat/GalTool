namespace GalTool.Core.Models;

public sealed class CharacterEntry
{
    public string Name { get; set; } = "";
    public List<string> Aliases { get; set; } = [];
    public string? Cv { get; set; }
    public string? CvSource { get; set; }
    public string? Role { get; set; }
    public string? ImageUrl { get; set; }
}

public sealed class ScrapedGameData
{
    public string Source { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? CnTitle { get; set; }
    public string? OriginalTitle { get; set; }
    public string? CoverUrl { get; set; }
    public string? Released { get; set; }
    public List<string> Developers { get; set; } = [];
    public string? Description { get; set; }
    public string? CnDescription { get; set; }
    public List<string> Genres { get; set; } = [];
    // Source rating uses MoeShelf's 100-point scale. BgmRating is the native 10-point score.
    public double? Rating { get; set; }
    public int? Votecount { get; set; }
    public double? BgmRating { get; set; }
    public int? BgmVotes { get; set; }
    public string? VndbId { get; set; }
    public string? BangumiId { get; set; }
    public string? YmgalId { get; set; }
    public string? CngalId { get; set; }
    public string? SourceUrl { get; set; }
    public List<string> Aliases { get; set; } = [];
    internal List<string> AlternateTitles { get; set; } = [];
    public bool AliasHit { get; set; }

    internal SearchCandidate Candidate() => new(Source, SourceId, Title, OriginalTitle, CoverUrl,
        Released, Developers, Rating, Votecount, SourceUrl);
}

public sealed record SearchCandidate(string Source, string Id, string Title, string? OriginalTitle,
    string? CoverUrl, string? Released, List<string> Developers, double? Rating, int? Votecount, string? SourceUrl);
public sealed record SearchGroup(string Source, List<SearchCandidate> Candidates, string? Error = null);
public sealed record SearchResponse(bool Ok, string Source, bool ById, bool ProxyFallback,
    List<SearchCandidate> Candidates, List<SearchGroup> Results, string? Error = null);
public sealed record ScrapeGameResponse(bool Ok, GameItem? Game, string? Source, List<string> SourcesTried,
    bool ProxyFallback, string? Warning = null, string? Error = null);
public sealed record CharactersResponse(bool Ok, List<CharacterEntry> Characters, bool Incomplete, string? Error = null);
public sealed record CoverCandidate(string Url, string Source, string? Released = null, string? RelTitle = null,
    int? Width = null, int? Height = null, bool IsCurrent = false);
public sealed record BatchScrapeStatus
{
    public bool Running { get; init; }
    public int Total { get; init; }
    public int Completed { get; init; }
    public int Succeeded { get; init; }
    public int Failed { get; init; }
    public string? CurrentGameId { get; init; }
    public string? CurrentGameTitle { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];
}
public sealed record NetworkTestEndpointResult(string Name, bool Ok, long LatencyMs, string Detail);
public sealed record NetworkTestResult(bool Ok, bool ProxyConfigured, bool ProxyUsed, NetworkTestEndpointResult[] Endpoints);
