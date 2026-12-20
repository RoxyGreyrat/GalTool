using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameRes;
using Newtonsoft.Json.Linq;

namespace GalTool.UnpackWorker;

internal sealed class ArchiveSession : IDisposable
{
    public string Path { get; }
    public string? Scheme { get; }
    public string? SchemeUsed { get; }
    public ArcFile? Archive { get; }
    public bool IsDirectory { get; }
    public ICollection<Entry> Entries { get; }
    private readonly Dictionary<string, string>? _diskMap;
    private Dictionary<string, (int X, int Y)>? _lsfOffsets;

    public ArchiveSession(string path, string? scheme, ArcFile? archive, string? schemeUsed,
        bool isDirectory = false, ICollection<Entry>? entries = null, Dictionary<string, string>? diskMap = null)
    {
        Path = path;
        Scheme = scheme;
        SchemeUsed = schemeUsed;
        Archive = archive;
        IsDirectory = isDirectory;
        _diskMap = diskMap;
        Entries = entries ?? archive?.Dir ?? new[]
        {
            new Entry { Name = System.IO.Path.GetFileName(path), Type = "psb", Offset = 0 }
        };
    }

    public string? DiskPath(Entry entry)
    {
        if (Archive != null) return null;
        if (_diskMap != null && _diskMap.TryGetValue(entry.Name, out var full)) return full;
        return Path;
    }

    public long Size(Entry entry)
    {
        if (Archive != null) return entry.Size;
        var disk = DiskPath(entry);
        return disk != null && File.Exists(disk) ? new FileInfo(disk).Length : entry.Size;
    }

    public Stream Read(Entry entry) => Archive != null
        ? Archive.OpenEntry(entry)
        : File.OpenRead(DiskPath(entry) ?? Path);

    public IBinaryStream OpenBinary(Entry entry) => Archive != null
        ? Archive.OpenBinaryEntry(entry)
        : BinaryStream.FromFile(DiskPath(entry) ?? Path);

    public bool TryGetExternalOffset(Entry entry, out int offsetX, out int offsetY)
    {
        offsetX = 0;
        offsetY = 0;
        var map = GetLsfOffsets();
        if (map.Count == 0) return false;

        var norm = entry.Name.Replace('\\', '/');
        var dot = norm.LastIndexOf('.');
        var slash = norm.LastIndexOf('/');
        var noExt = dot > slash ? norm.Substring(0, dot) : norm;
        if (map.TryGetValue(noExt, out var pos))
        {
            offsetX = pos.X;
            offsetY = pos.Y;
            return true;
        }
        var stem = slash >= 0 ? noExt.Substring(slash + 1) : noExt;
        if (map.TryGetValue(stem, out pos))
        {
            offsetX = pos.X;
            offsetY = pos.Y;
            return true;
        }
        return false;
    }

    private Dictionary<string, (int X, int Y)> GetLsfOffsets()
    {
        if (_lsfOffsets != null) return _lsfOffsets;
        var map = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries)
        {
            if (!e.Name.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                byte[] data;
                using (var s = Read(e))
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    data = ms.ToArray();
                }
                if (data.Length < 28 || data[0] != 'L' || data[1] != 'S' || data[2] != 'F' || data[3] != 0)
                    continue;
                int count = BitConverter.ToUInt16(data, 10);
                var norm = e.Name.Replace('\\', '/');
                var slash = norm.LastIndexOf('/');
                var folder = slash >= 0 ? norm.Substring(0, slash + 1) : "";
                for (int i = 0; i < count; i++)
                {
                    int off = 28 + i * 164;
                    if (off + 144 > data.Length) break;
                    int nameLen = 0;
                    while (nameLen < 64 && data[off + nameLen] != 0) nameLen++;
                    if (nameLen == 0) continue;
                    var layerName = System.Text.Encoding.ASCII.GetString(data, off, nameLen).Trim();
                    int left = BitConverter.ToInt32(data, off + 128);
                    int top = BitConverter.ToInt32(data, off + 132);
                    if (left == 0 && top == 0) continue;
                    if (folder.Length > 0 && !map.ContainsKey(folder + layerName))
                        map[folder + layerName] = (left, top);
                    if (!map.ContainsKey(layerName))
                        map[layerName] = (left, top);
                }
            }
            catch { }
        }
        _lsfOffsets = map;
        return map;
    }

    public void Dispose() => Archive?.Dispose();
}

internal sealed class ArchiveSessionManager : IDisposable
{
    private readonly LinkedList<ArchiveSession> _sessions = new();
    private readonly SchemeResolver _resolver;
    private readonly PsbDecompiler _psb;
    private readonly SchemeAutoDetector _autoDetector = new();

    public ArchiveSessionManager(SchemeResolver resolver, PsbDecompiler psb)
    {
        _resolver = resolver;
        _psb = psb;
    }

    private static string Required(JObject p, string key) =>
        p.Value<string>(key) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Missing {key}.");

    private static string? DetectAutoCipher(ArcFile? archive)
    {
        if (archive == null) return null;
        var first = archive.Dir?.FirstOrDefault();
        if (first == null) return null;
        try
        {
            var cipher = first.GetType().GetProperty("Cipher")?.GetValue(first);
            var text = cipher?.ToString();
            if (!string.IsNullOrWhiteSpace(text) && !text!.Equals("NoCrypt", StringComparison.OrdinalIgnoreCase))
                return "自动识别 · " + text;
        }
        catch { }
        return null;
    }

    private static ArchiveSession OpenDirectorySession(string dirPath)
    {
        var entries = new List<Entry>();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rootInfo = new DirectoryInfo(dirPath);
        var rootFull = rootInfo.FullName.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
            + System.IO.Path.DirectorySeparatorChar;
        foreach (var file in rootInfo.EnumerateFiles("*", SearchOption.AllDirectories)
            .OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase))
        {
            long len;
            try { len = file.Length; }
            catch { continue; }
            var rel = file.FullName.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)
                ? file.FullName.Substring(rootFull.Length).Replace('\\', '/')
                : file.Name;
            var ext = file.Extension.ToLowerInvariant();
            var kind = EntryMedia.KindFromMeta(ext, null);
            var entry = new Entry
            {
                Name = rel,
                Type = kind == "other" ? "" : kind,
                Offset = 0,
                Size = len > uint.MaxValue ? uint.MaxValue : (uint)len
            };
            entries.Add(entry);
            map[rel] = file.FullName;
        }
        return new ArchiveSession(dirPath, null, null, "资源目录直读", isDirectory: true, entries: entries, diskMap: map);
    }

    private ArchiveSession Get(JObject p)
    {
        var path = Path.GetFullPath(Required(p, "archivePath"));
        var scheme = p.Value<string>("schemeName");
        if (string.IsNullOrWhiteSpace(scheme)) scheme = null;

        if (Directory.Exists(path))
        {
            var cachedDir = _sessions.FirstOrDefault(s => s.IsDirectory && s.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (cachedDir != null)
            {
                _sessions.Remove(cachedDir);
                _sessions.AddFirst(cachedDir);
                return cachedDir;
            }
            var dirSession = OpenDirectorySession(path);
            AddSession(dirSession);
            return dirSession;
        }

        var cached = _sessions.FirstOrDefault(s =>
            !s.IsDirectory && s.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && s.Scheme == scheme);
        if (cached != null)
        {
            _sessions.Remove(cached);
            _sessions.AddFirst(cached);
            return cached;
        }

        if (!File.Exists(path)) throw new FileNotFoundException("封包文件不存在", path);
        ArcFile? archive = null;
        string? autoLabel = null;
        if (Path.GetExtension(path).ToLowerInvariant() is not (".psb" or ".pimg"))
        {
            archive = ArcFile.TryOpen(path);
            if (archive == null && scheme == null && _resolver.SchemeRequiredButMissing
                && string.Equals(_resolver.RequestedFormatTag, "XP3", StringComparison.OrdinalIgnoreCase))
            {
                var prevTag = _resolver.RequestedFormatTag;
                var prevNotice = _resolver.RequestedNotice;
                var prevSchemes = _resolver.AvailableSchemes;
                if (_autoDetector.TryDetectXp3(path, _resolver, out var detectedKey, out var detectedLabel))
                {
                    _resolver.Begin(detectedKey);
                    archive = ArcFile.TryOpen(path);
                    if (archive != null) autoLabel = detectedLabel;
                }
                if (archive == null)
                    _resolver.RestoreRequired(prevTag, prevNotice, prevSchemes);
            }
            if (archive == null)
                throw new InvalidDataException(FormatCatalog.Instance.LastError?.Message ?? "无法识别或打开该封包格式");
        }
        var used = autoLabel ?? _resolver.SchemeUsed ?? DetectAutoCipher(archive);
        var session = new ArchiveSession(path, scheme, archive, used);
        AddSession(session);
        return session;
    }

    private void AddSession(ArchiveSession session)
    {
        _sessions.AddFirst(session);
        if (_sessions.Count > 4)
        {
            var oldest = _sessions.Last.Value;
            _sessions.RemoveLast();
            oldest.Dispose();
        }
    }

    public object Open(JObject p)
    {
        try
        {
            var session = Get(p);
            var list = session.Entries.ToList();
            int sampleCount = Math.Min(list.Count, 20);
            int extensionless = 0;
            for (int i = 0; i < sampleCount; i++)
                if (EntryMedia.Extension(list[i]).Length == 0) extensionless++;
            int sniffBudget = (!session.IsDirectory && sampleCount > 0 && extensionless * 2 >= sampleCount)
                ? (list.Count <= 800 ? list.Count : 400)
                : 0;

            var entries = new object[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                var entry = list[i];
                var ext = EntryMedia.Extension(entry);
                var kind = EntryMedia.KindFromMeta(ext, entry.Type);
                if (kind == "other" && ext.Length == 0 && i < sniffBudget)
                {
                    (kind, ext) = EntryMedia.Detect(session, entry);
                }
                entries[i] = new
                {
                    index = i,
                    name = entry.Name,
                    type = string.IsNullOrEmpty(entry.Type) ? kind : entry.Type,
                    size = session.Size(entry),
                    offset = entry.Offset,
                    extension = ext,
                    kind
                };
            }

            return new
            {
                ok = true,
                archivePath = session.Path,
                formatTag = session.IsDirectory ? "DIR" : (session.Archive?.Tag ?? "PSB"),
                description = session.IsDirectory ? "游戏资源目录" : (session.Archive?.Description ?? "FreeMote PSB/PIMG"),
                schemeUsed = session.SchemeUsed, needsScheme = false, notice = (string?)null,
                availableSchemes = Array.Empty<string>(), error = (string?)null,
                entries
            };
        }
        catch (Exception ex)
        {
            var needsScheme = _resolver.SchemeRequiredButMissing;
            return new
            {
                ok = false, archivePath = p.Value<string>("archivePath"), formatTag = _resolver.RequestedFormatTag ?? "",
                description = "", schemeUsed = (string?)null, needsScheme, notice = _resolver.RequestedNotice,
                availableSchemes = _resolver.AvailableSchemes, entries = Array.Empty<object>(),
                error = needsScheme ? "该封包已加密，请选择对应的游戏解密方案" : ex.Message
            };
        }
    }

    public object Preview(JObject p)
    {
        var entryName = Required(p, "entryName");
        try
        {
            var session = Get(p);
            var entry = session.Entries.FirstOrDefault(e => e.Name == entryName)
                ?? throw new FileNotFoundException("找不到该条目");
            var directory = Directory.CreateDirectory(Required(p, "tempDir")).FullName;
            var stem = Path.Combine(directory, Guid.NewGuid().ToString("N"));
            return EntryMedia.Preview(session, entry, stem, _psb);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return new { ok = false, entryName, error = ex.Message };
        }
    }

    public object Extract(JObject p)
    {
        var session = Get(p);
        var outputDir = Directory.CreateDirectory(Required(p, "outputDir")).FullName;
        var selection = new HashSet<string>((p["entryNames"] as JArray)?.Values<string>().OfType<string>() ?? Array.Empty<string>());
        var errors = new List<string>();
        int extractedCount = 0, failedCount = 0;
        foreach (var entry in session.Entries)
        {
            if (selection.Count > 0 && !selection.Contains(entry.Name)) continue;
            try
            {
                var (kind, detectedExt) = EntryMedia.Detect(session, entry);
                var exportName = entry.Name;
                if (EntryMedia.Extension(entry).Length == 0 && detectedExt.Length > 0)
                    exportName += detectedExt;
                var target = OutputFiles.Resolve(outputDir, exportName);
                if (!(kind == "image" && p.Value<bool>("convertImages") && EntryMedia.TryImage(session, entry, target))
                    && !(kind == "audio" && p.Value<bool>("convertAudio") && EntryMedia.TryAudio(session, entry, target, detectedExt)))
                    EntryMedia.Copy(session, entry, target);
                if (kind == "psb" && p.Value<bool>("decompilePsb") && _psb.Ready)
                    _psb.Extract(target);
                extractedCount++;
            }
            catch (Exception ex)
            {
                failedCount++;
                if (errors.Count < 50) errors.Add($"{entry.Name}: {ex.Message}");
            }
        }
        return new { ok = true, extractedCount, failedCount, outputDir, errors };
    }

    public object CloseAll()
    {
        Clear();
        return new { ok = true };
    }

    public void Dispose() => Clear();

    private void Clear()
    {
        foreach (var session in _sessions) session.Dispose();
        _sessions.Clear();
    }
}
