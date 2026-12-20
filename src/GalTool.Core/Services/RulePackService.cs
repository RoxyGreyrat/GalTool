using GalTool.Core.Data;
using GalTool.Core.Models;

namespace GalTool.Core.Services;

public sealed class RulePackService(GalToolDb db)
{
    private DirectoryInfo DirectoryForRules() => Directory.CreateDirectory(db.GetSettings().RulesDirectory);

    public RulePackStatus GetStatus()
    {
        var directory = DirectoryForRules();
        var formats = new FileInfo(Path.Combine(directory.FullName, "Formats.dat"));
        var files = directory.EnumerateFiles("*.lst").Select(file => file.Name)
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        return new(directory.FullName, formats.Exists, formats.Exists ? formats.Length : 0,
            formats.Exists ? formats.LastWriteTimeUtc : null, files);
    }

    public RulePackStatus ImportRuleFile(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var source = new FileInfo(sourcePath);
        if (source.Extension.ToLowerInvariant() is not (".dat" or ".lst") || source.Name.Contains(':'))
            throw new ArgumentException("Select a .dat or .lst file.");
        if (!source.Exists) throw new FileNotFoundException("Rule file not found.", source.FullName);

        var directory = DirectoryForRules();
        var destination = Path.Combine(directory.FullName, source.Name);
        if (!source.FullName.Equals(destination, StringComparison.OrdinalIgnoreCase))
        {
            // Replace the directory entry only after the complete file is available.
            var staging = Path.Combine(directory.FullName, Path.GetRandomFileName());
            try
            {
                source.CopyTo(staging);
                File.Move(staging, destination, overwrite: true);
            }
            finally { File.Delete(staging); }
        }
        return GetStatus();
    }
}
