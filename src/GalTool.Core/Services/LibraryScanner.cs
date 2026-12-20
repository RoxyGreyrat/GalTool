using GalTool.Core.Data;
using GalTool.Core.Models;

namespace GalTool.Core.Services;

public sealed class LibraryScanner(GalToolDb db, EngineDetector detector)
{
    public GameItem AddSingleFolder(string folderPath) => db.UpsertScannedGame(detector.Detect(folderPath));

    public ScanResult ScanAllRoots()
    {
        int added = 0, updated = 0;
        List<string> errors = [];
        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
        foreach (var root in db.GetSettings().LibraryRoots)
        {
            try
            {
                foreach (var folder in new DirectoryInfo(root).EnumerateDirectories())
                {
                    try
                    {
                        if ((folder.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0
                            || folder.Name.StartsWith('.') || folder.Name.ToLowerInvariant() is "$recycle.bin" or "system volume information"
                            || !visited.Add(folder.FullName)) continue;
                        db.UpsertScannedGame(detector.Detect(folder.FullName), out var inserted);
                        if (inserted) added++;
                        else updated++;
                    }
                    catch (Exception ex) when (IsPathError(ex)) { errors.Add($"{folder.FullName}: {ex.Message}"); }
                }
            }
            catch (Exception ex) when (IsPathError(ex)) { errors.Add($"{root}: {ex.Message}"); }
        }
        return new(added, updated, db.CountGames(), errors);
    }

    private static bool IsPathError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
