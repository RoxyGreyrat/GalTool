namespace GalTool.Core.Models;

public record UnpackEngineStatus(bool Ready, string WorkerPath, bool GarbroReady,
    int ArcFormatCount, int ImageFormatCount, int AudioFormatCount,
    int SchemeCount, string FormatsDatPath, bool FreeMoteReady, string? Error = null);

public record SchemeItem(string FormatTag, string Name);
public record OpenArchiveRequest(string ArchivePath, string? SchemeName = null);
public record UnpackEntry(int Index, string Name, string Type, long Size, long Offset, string Extension, string Kind);
public record OpenArchiveResponse(bool Ok, string ArchivePath, string FormatTag, string Description,
    string? SchemeUsed, bool NeedsScheme, string? Notice, List<string> AvailableSchemes,
    List<UnpackEntry> Entries, string? Error);

public record PreviewEntryRequest(string ArchivePath, string EntryName, string? SchemeName = null);
public record PsbLayerInfo(int Id, string Name, int? GroupId, int LayerType, int Left, int Top,
    int Width, int Height, int Opacity, bool Visible, string? ImageToken, string? ImageUrl);
public record PsbPreviewData(int Width, int Height, string SourceType, List<PsbLayerInfo> Layers);
public record PreviewEntryResponse(bool Ok, string EntryName, string? Kind, string? MimeType,
    string? FileToken, string? FileUrl, int? Width, int? Height, int? Bpp, string? FormatTag,
    string? Encoding, string? Text, long? Size, string? HexPreview, PsbPreviewData? Psb, string? Error,
    int? OffsetX = null, int? OffsetY = null);

public record ExtractEntriesRequest(string ArchivePath, List<string>? EntryNames = null, string? OutputDir = null,
    string? SchemeName = null, bool ConvertImages = false, bool ConvertAudio = false, bool DecompilePsb = false);
public record ExtractResponse(bool Ok, int ExtractedCount, int FailedCount, string OutputDir, List<string> Errors);
public record RecoverNamesRequest(string ArchivePath);
public record RecoverNamesResponse(bool Ok, string? RulesFile, int ArchivesScanned, int ScriptsMined,
    int TotalEntries, int RecoveredNames, int RecoveredPaths, int UniqueNamesMatched, int UniquePathsMatched,
    string? Error);
