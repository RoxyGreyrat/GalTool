using System.Security.Cryptography;
using System.Text;

namespace GalTool.Core.Models;

public record ArchiveFileInfo(string Name, string RelativePath, string FullPath, long SizeBytes, string Extension);

public sealed class GameItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string FolderPath { get; set; } = "";
    public string ExePath { get; set; } = "";
    public List<string> CandidateExes { get; set; } = [];
    public string Engine { get; set; } = "Unknown";
    public string EngineConfidence { get; set; } = "low";
    public List<string> EngineEvidence { get; set; } = [];
    public string UnpackerHint { get; set; } = "Manual";
    public List<ArchiveFileInfo> ArchiveFiles { get; set; } = [];
    public string? PeProductName { get; set; }
    public string? PeCompanyName { get; set; }
    public string? PeFileDescription { get; set; }
    public string? OriginalTitle { get; set; }
    public string? Developer { get; set; }
    public string? ReleaseDate { get; set; }
    public string? Description { get; set; }
    public string? VndbId { get; set; }
    public string? BangumiId { get; set; }
    public string? MetadataSource { get; set; }
    public string? SourceUrl { get; set; }
    public string? YmgalId { get; set; }
    public string? CngalId { get; set; }
    public double? VndbRating { get; set; }
    public int? VndbVotes { get; set; }
    public double? BangumiRating { get; set; }
    public int? BangumiVotes { get; set; }
    public List<CharacterEntry> Characters { get; set; } = [];
    public Dictionary<string, string> ManualCvMap { get; set; } = new();
    public string? ManualMatchSource { get; set; }
    public string? ManualMatchId { get; set; }
    public DateTimeOffset? MetadataUpdatedAt { get; set; }
    public bool TitleLocked { get; set; }
    public bool DeveloperLocked { get; set; }
    public bool CoverLocked { get; set; }
    public string? CoverUrl { get; set; }
    public string? CoverPath { get; set; }
    public string PlayStatus { get; set; } = "unplayed";
    public int Rating { get; set; }
    public List<string> Tags { get; set; } = [];
    public string Notes { get; set; } = "";
    public long PlaytimeSeconds { get; set; }
    public int LaunchCount { get; set; }
    public DateTimeOffset? LastPlayedAt { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;
    public string LaunchMode { get; set; } = "direct";
    public string LaunchArgs { get; set; } = "";
    public bool RunMagpie { get; set; }
    public bool RunTranslator { get; set; }
    public string? CustomSavePath { get; set; }
    public List<string> GuessedSavePaths { get; set; } = [];
    public bool IsRunning { get; set; }

    public static string IdForFolder(string folderPath)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath)).ToLowerInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)).AsSpan(0, 8));
    }
}

public sealed class GameUpdatePatch
{
    public string? Title { get; set; }
    public string? OriginalTitle { get; set; }
    public string? Developer { get; set; }
    public string? ReleaseDate { get; set; }
    public string? Description { get; set; }
    public string? VndbId { get; set; }
    public string? BangumiId { get; set; }
    public bool? TitleLocked { get; set; }
    public bool? DeveloperLocked { get; set; }
    public bool? CoverLocked { get; set; }
    public string? ExePath { get; set; }
    public string? PlayStatus { get; set; }
    public int? Rating { get; set; }
    public List<string>? Tags { get; set; }
    public string? Notes { get; set; }
    public string? LaunchMode { get; set; }
    public string? LaunchArgs { get; set; }
    public bool? RunMagpie { get; set; }
    public bool? RunTranslator { get; set; }

    // An explicit null clears a path. Omitting it leaves the existing path alone.
    private string? _customSavePath, _coverPath;
    internal bool HasCustomSavePath { get; private set; }
    internal bool HasCoverPath { get; private set; }
    public string? CustomSavePath
    {
        get => _customSavePath;
        set { _customSavePath = value; HasCustomSavePath = true; }
    }
    public string? CoverPath
    {
        get => _coverPath;
        set { _coverPath = value; HasCoverPath = true; }
    }
}

public sealed class AppSettings
{
    public string ProxyUrl { get; set; } = "";
    public string BangumiToken { get; set; } = "";
    public List<string> LibraryRoots { get; set; } = [];
    public string LocaleRemulatorPath { get; set; } = "";
    public string LocaleEmulatorPath { get; set; } = "";
    public string MagpiePath { get; set; } = "";
    public string TranslatorPath { get; set; } = "";
    public string UnpackOutputRoot { get; set; } = "";
    public string RulesDirectory { get; set; } = "";
}

public record ScanResult(int AddedCount, int UpdatedCount, int TotalCount, List<string> Errors);
public record MoeShelfImportResult(bool Ok, int AddedCount, int UpdatedCount, int SkippedMissingCount,
    int CoversImported, int PlaytimeImported, int TotalCount, List<string> Errors, string? Error = null);
public record RulePackStatus(string RulesDirectory, bool HasFormatsDat, long FormatsDatSize,
    DateTimeOffset? FormatsDatModified, List<string> HxNamesFiles);
public record LaunchResponse(bool Ok, int Pid, string? Error);
