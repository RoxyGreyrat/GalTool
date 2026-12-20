using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace GalTool.UnpackWorker;

internal static class OutputFiles
{
    public static string Resolve(string root, string name)
    {
        var path = root;
        var invalid = Path.GetInvalidFileNameChars();
        var parts = Regex.Replace(name, @"^[A-Za-z]:", "").Split('/', '\\')
            .Select(part => new string(part.Where(c => !invalid.Contains(c)).ToArray()).TrimEnd(' ', '.'))
            .Where(part => part.Length != 0).ToArray();
        if (parts.Length == 0) throw new InvalidDataException("Empty output name.");
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (Regex.IsMatch(part, @"^(CON(IN\$|OUT\$)?|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) part = "_" + part;
            path = Path.GetFullPath(Path.Combine(path, part));
            if (!path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid output path.");
            if (i == parts.Length - 1) break;
            Directory.CreateDirectory(path);
            RejectLink(path);
        }
        return path;
    }

    public static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Refusing to follow a filesystem link.");
    }

    // Publish completed files only. Never truncate an existing hard link or write through a symlink.
    public static void Write(string path, Action<Stream> write)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path), Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) write(stream);
            if (File.Exists(path))
            {
                RejectLink(path);
                File.Replace(temp, path, null);
            }
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }
}
