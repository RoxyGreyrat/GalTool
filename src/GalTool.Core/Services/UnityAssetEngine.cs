using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using Fmod5Sharp;
using GalTool.Core.Models;

namespace GalTool.Core.Services;

public sealed class UnityAssetEngine : IDisposable
{
    private const int ClassTexture2D = 28;
    private const int ClassTextAsset = 49;
    private const int ClassAudioClip = 83;
    private const int ClassAssetBundle = 142;
    private const int ClassVideoClip = 329;

    private sealed record UnityEntryRef(
        int FileIndex,
        long PathId,
        int ClassId,
        string DisplayName,
        string Kind,
        string Extension,
        long EstimatedSize);

    private sealed class UnitySession : IDisposable
    {
        public string ArchivePath { get; }
        public AssetsManager Manager { get; }
        public BundleFileInstance? Bundle { get; }
        public List<AssetsFileInstance> AssetFiles { get; } = [];
        public string UnityVersion { get; }
        public List<UnpackEntry> Entries { get; } = [];
        public Dictionary<string, UnityEntryRef> EntryMap { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? TempUnpackFile { get; }
        public Stream? TempUnpackStream { get; }

        public UnitySession(string archivePath, AssetsManager manager, BundleFileInstance? bundle,
            string unityVersion, string? tempUnpackFile, Stream? tempUnpackStream)
        {
            ArchivePath = archivePath;
            Manager = manager;
            Bundle = bundle;
            UnityVersion = unityVersion;
            TempUnpackFile = tempUnpackFile;
            TempUnpackStream = tempUnpackStream;
        }

        public void Dispose()
        {
            try { Manager.UnloadAll(true); } catch { }
            try { TempUnpackStream?.Dispose(); } catch { }
            if (!string.IsNullOrEmpty(TempUnpackFile))
            {
                try { File.Delete(TempUnpackFile); } catch { }
            }
        }
    }

    private readonly object _lock = new();
    private readonly LinkedList<UnitySession> _sessions = new();
    private const int MaxSessions = 3;

    public static bool IsUnityArchive(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Directory.Exists(path) || !File.Exists(path))
            return false;

        var ext = Path.GetExtension(path);
        if (ext.Equals(".bundle", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ab", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".unity3d", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".assetbundle", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".assets", StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            Span<byte> header = stackalloc byte[8];
            using var fs = File.OpenRead(path);
            if (fs.Read(header) >= 7)
            {
                if (header.StartsWith("UnityFS"u8) || header.StartsWith("UnityWeb"u8) || header.StartsWith("UnityRaw"u8))
                    return true;
            }
        }
        catch { }

        return false;
    }

    private static bool HasBundleMagic(string path)
    {
        try
        {
            Span<byte> header = stackalloc byte[8];
            using var fs = File.OpenRead(path);
            return fs.Read(header) >= 7
                && (header.StartsWith("UnityFS"u8) || header.StartsWith("UnityWeb"u8) || header.StartsWith("UnityRaw"u8));
        }
        catch { return false; }
    }

    private static string? LocateClassPackage()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "tools", "unity", "classdata.tpk"),
            Path.Combine(baseDir, "classdata.tpk"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "vendor", "Unity", "classdata.tpk")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "vendor", "Unity", "classdata.tpk")),
            Path.Combine(Directory.GetCurrentDirectory(), "vendor", "Unity", "classdata.tpk")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private UnitySession GetOrOpen(string archivePath)
    {
        archivePath = Path.GetFullPath(archivePath);
        for (var node = _sessions.First; node != null; node = node.Next)
        {
            if (node.Value.ArchivePath.Equals(archivePath, StringComparison.OrdinalIgnoreCase))
            {
                _sessions.Remove(node);
                _sessions.AddFirst(node);
                return node.Value;
            }
        }

        var session = LoadSession(archivePath);
        _sessions.AddFirst(session);
        while (_sessions.Count > MaxSessions)
        {
            var last = _sessions.Last!;
            _sessions.RemoveLast();
            last.Value.Dispose();
        }
        return session;
    }

    private static UnitySession LoadSession(string archivePath)
    {
        var manager = new AssetsManager
        {
            UseQuickLookup = true,
            UseTemplateFieldCache = true
        };

        var tpkPath = LocateClassPackage();
        if (tpkPath != null)
        {
            try { manager.LoadClassPackage(tpkPath); } catch { }
        }

        BundleFileInstance? bundleInst = null;
        string? tempUnpackPath = null;
        FileStream? tempUnpackStream = null;
        var assetFiles = new List<AssetsFileInstance>();
        string unityVersion = "";

        try
        {
            bool isBundle = HasBundleMagic(archivePath)
                || Path.GetExtension(archivePath).Equals(".bundle", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(archivePath).Equals(".unity3d", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(archivePath).Equals(".ab", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(archivePath).Equals(".assetbundle", StringComparison.OrdinalIgnoreCase);

            if (isBundle)
            {
                bundleInst = manager.LoadBundleFile(archivePath, unpackIfPacked: false);
                if (bundleInst.file.DataIsCompressed)
                {
                    var comp = bundleInst.file.GetCompressionType();
                    if (comp == AssetBundleCompressionType.LZMA)
                    {
                        tempUnpackPath = Path.Combine(Path.GetTempPath(), $"galtool_unity_{Guid.NewGuid():N}.bundle");
                        tempUnpackStream = new FileStream(tempUnpackPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
                        bundleInst.file = BundleHelper.UnpackBundleToStream(bundleInst.file, tempUnpackStream);
                    }
                    else
                    {
                        bundleInst.file = BundleHelper.UnpackBundle(bundleInst.file);
                    }
                }

                var dirInfos = bundleInst.file.BlockAndDirInfo.DirectoryInfos;
                for (int i = 0; i < dirInfos.Count; i++)
                {
                    if (!bundleInst.file.IsAssetsFile(i)) continue;
                    try
                    {
                        var af = manager.LoadAssetsFileFromBundle(bundleInst, i, loadDeps: false);
                        if (af != null)
                        {
                            assetFiles.Add(af);
                            if (string.IsNullOrEmpty(unityVersion) && !string.IsNullOrEmpty(af.file.Metadata.UnityVersion))
                                unityVersion = af.file.Metadata.UnityVersion;
                        }
                    }
                    catch { }
                }
            }
            else
            {
                var af = manager.LoadAssetsFile(archivePath, loadDeps: false);
                assetFiles.Add(af);
                unityVersion = af.file.Metadata.UnityVersion ?? "";
            }

            if (manager.ClassPackage != null && !string.IsNullOrEmpty(unityVersion))
            {
                try { manager.LoadClassDatabaseFromPackage(unityVersion); } catch { }
            }

            var session = new UnitySession(archivePath, manager, bundleInst, unityVersion, tempUnpackPath, tempUnpackStream);
            session.AssetFiles.AddRange(assetFiles);
            IndexSession(session);
            return session;
        }
        catch
        {
            try { manager.UnloadAll(true); } catch { }
            try { tempUnpackStream?.Dispose(); } catch { }
            if (!string.IsNullOrEmpty(tempUnpackPath))
            {
                try { File.Delete(tempUnpackPath); } catch { }
            }
            throw;
        }
    }

    private static void IndexSession(UnitySession session)
    {
        // 1. Collect AssetBundle m_Container path mappings (if present in the bundle)
        var containerPaths = new Dictionary<(int FileIndex, long PathId), string>();
        for (int fIdx = 0; fIdx < session.AssetFiles.Count; fIdx++)
        {
            var af = session.AssetFiles[fIdx];
            foreach (var info in af.file.GetAssetsOfType(ClassAssetBundle))
            {
                try
                {
                    var bf = session.Manager.GetBaseField(af, info);
                    var container = bf["m_Container.Array"];
                    if (container.IsDummy) continue;
                    foreach (var pair in container.Children)
                    {
                        var key = pair["first"].AsString;
                        var assetPtr = pair["second"]["asset"];
                        if (string.IsNullOrWhiteSpace(key) || assetPtr.IsDummy) continue;
                        int ptrFileId = assetPtr["m_FileID"].AsInt;
                        long ptrPathId = assetPtr["m_PathID"].AsLong;
                        if (ptrFileId == 0 && ptrPathId != 0)
                        {
                            containerPaths.TryAdd((fIdx, ptrPathId), NormalizeContainerPath(key));
                        }
                    }
                }
                catch { }
            }
        }

        // 2. Enumerate supported extractable asset types
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var supportedClasses = new[] { ClassTexture2D, ClassAudioClip, ClassTextAsset, ClassVideoClip };

        for (int fIdx = 0; fIdx < session.AssetFiles.Count; fIdx++)
        {
            var af = session.AssetFiles[fIdx];
            foreach (int classId in supportedClasses)
            {
                var infos = af.file.GetAssetsOfType(classId);
                foreach (var info in infos)
                {
                    try
                    {
                        var bf = session.Manager.GetBaseField(af, info);
                        string rawName = bf["m_Name"].IsDummy ? "" : bf["m_Name"].AsString;
                        containerPaths.TryGetValue((fIdx, info.PathId), out var containerPath);

                        string kind;
                        string defaultExt;
                        long estSize = info.ByteSize;

                        switch (classId)
                        {
                            case ClassTexture2D:
                                kind = "image";
                                defaultExt = ".png";
                                var texStreamSize = bf["m_StreamData"]["size"].IsDummy ? 0L : bf["m_StreamData"]["size"].AsLong;
                                var completeSize = bf["m_CompleteImageSize"].IsDummy ? 0L : bf["m_CompleteImageSize"].AsLong;
                                if (texStreamSize > 0) estSize = texStreamSize;
                                else if (completeSize > 0) estSize = completeSize;
                                break;

                            case ClassAudioClip:
                                kind = "audio";
                                defaultExt = ".ogg";
                                var resSize = bf["m_Resource"]["m_Size"].IsDummy ? 0L : bf["m_Resource"]["m_Size"].AsLong;
                                if (resSize > 0) estSize = resSize;
                                break;

                            case ClassTextAsset:
                                kind = "text";
                                defaultExt = ".txt";
                                var scriptField = bf["m_Script"];
                                if (!scriptField.IsDummy && scriptField.Value?.AsByteArray is { Length: > 0 } scriptBytes)
                                    estSize = scriptBytes.Length;
                                break;

                            case ClassVideoClip:
                                kind = "video";
                                defaultExt = ".mp4";
                                var origPath = bf["m_OriginalPath"].IsDummy ? "" : bf["m_OriginalPath"].AsString;
                                var origExt = Path.GetExtension(origPath);
                                if (!string.IsNullOrEmpty(origExt)) defaultExt = origExt.ToLowerInvariant();
                                var vidSize = bf["m_ExternalResources"]["m_Size"].IsDummy ? 0L : bf["m_ExternalResources"]["m_Size"].AsLong;
                                if (vidSize > 0) estSize = vidSize;
                                break;

                            default:
                                continue;
                        }

                        string displayName = BuildDisplayName(containerPath, rawName, info.PathId, classId, defaultExt);
                        displayName = DeduplicateName(displayName, info.PathId, usedNames);
                        string ext = Path.GetExtension(displayName).ToLowerInvariant();

                        var entryRef = new UnityEntryRef(fIdx, info.PathId, classId, displayName, kind, ext, estSize);
                        session.EntryMap[displayName] = entryRef;
                        session.Entries.Add(new UnpackEntry(
                            session.Entries.Count,
                            displayName,
                            kind,
                            estSize,
                            info.ByteOffset,
                            ext,
                            kind));
                    }
                    catch { }
                }
            }
        }

        session.Entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        for (int i = 0; i < session.Entries.Count; i++)
            session.Entries[i] = session.Entries[i] with { Index = i };
    }

    private static string NormalizeContainerPath(string path)
    {
        var p = path.Replace('\\', '/').Trim().TrimStart('/');
        if (p.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
            p = p[7..];
        return p;
    }

    private static string BuildDisplayName(string? containerPath, string rawName, long pathId, int classId, string defaultExt)
    {
        string baseName = !string.IsNullOrWhiteSpace(containerPath)
            ? containerPath
            : !string.IsNullOrWhiteSpace(rawName)
                ? rawName.Replace('\\', '/').Trim('/')
                : $"{ClassPrefix(classId)}_{pathId}";

        if (classId == ClassTexture2D)
        {
            var ext = Path.GetExtension(baseName);
            if (!ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
                baseName = (string.IsNullOrEmpty(ext) ? baseName : baseName[..^ext.Length]) + ".png";
        }
        else if (classId == ClassAudioClip)
        {
            var ext = Path.GetExtension(baseName);
            if (string.IsNullOrEmpty(ext) || !ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".wav", StringComparison.OrdinalIgnoreCase))
                baseName = (string.IsNullOrEmpty(ext) ? baseName : baseName[..^ext.Length]) + defaultExt;
        }
        else if (string.IsNullOrEmpty(Path.GetExtension(baseName)))
        {
            baseName += defaultExt;
        }

        return baseName;
    }

    private static string ClassPrefix(int classId) => classId switch
    {
        ClassTexture2D => "Texture2D",
        ClassAudioClip => "AudioClip",
        ClassTextAsset => "TextAsset",
        ClassVideoClip => "VideoClip",
        _ => "Asset"
    };

    private static string DeduplicateName(string name, long pathId, HashSet<string> used)
    {
        if (used.Add(name)) return name;
        var ext = Path.GetExtension(name);
        var stem = string.IsNullOrEmpty(ext) ? name : name[..^ext.Length];
        var candidate = $"{stem}_{pathId}{ext}";
        if (used.Add(candidate)) return candidate;
        int n = 2;
        while (!used.Add($"{stem}_{pathId}_{n}{ext}")) n++;
        return $"{stem}_{pathId}_{n}{ext}";
    }

    public OpenArchiveResponse Open(string archivePath)
    {
        lock (_lock)
        {
            try
            {
                var session = GetOrOpen(archivePath);
                var ver = string.IsNullOrWhiteSpace(session.UnityVersion) ? "Unity" : $"Unity {session.UnityVersion}";
                var notice = session.Entries.Count == 0
                    ? "此 Unity 资源包不包含可预览的图片、音频或文本资源（可能仅含场景/代码/Shader 数据）"
                    : null;
                return new OpenArchiveResponse(
                    Ok: true,
                    ArchivePath: session.ArchivePath,
                    FormatTag: "UNITY",
                    Description: $"Unity 资源包 ({ver})",
                    SchemeUsed: $"内置原生解析 · {ver}",
                    NeedsScheme: false,
                    Notice: notice,
                    AvailableSchemes: [],
                    Entries: session.Entries.ToList(),
                    Error: null);
            }
            catch (Exception ex)
            {
                return new OpenArchiveResponse(
                    Ok: false,
                    ArchivePath: Path.GetFullPath(archivePath),
                    FormatTag: "UNITY",
                    Description: "Unity 资源包",
                    SchemeUsed: null,
                    NeedsScheme: false,
                    Notice: null,
                    AvailableSchemes: [],
                    Entries: [],
                    Error: $"Unity 资源解析失败: {ex.Message}");
            }
        }
    }

    public (PreviewEntryResponse Response, string? FilePath) Preview(string archivePath, string entryName, string tempDir)
    {
        lock (_lock)
        {
            try
            {
                var session = GetOrOpen(archivePath);
                if (!session.EntryMap.TryGetValue(entryName, out var entryRef))
                {
                    return (new PreviewEntryResponse(false, entryName, null, null, null, null, null, null, null,
                        null, null, null, null, null, null, "在 Unity 资源包中未找到该条目"), null);
                }

                var af = session.AssetFiles[entryRef.FileIndex];
                var info = af.file.GetAssetInfo(entryRef.PathId)
                    ?? throw new FileNotFoundException("Unity 资源条目不存在");
                var bf = session.Manager.GetBaseField(af, info);

                Directory.CreateDirectory(tempDir);

                return entryRef.ClassId switch
                {
                    ClassTexture2D => PreviewTexture(af, bf, entryName, tempDir),
                    ClassAudioClip => PreviewAudio(session, af, bf, entryName, tempDir),
                    ClassTextAsset => PreviewText(bf, entryName),
                    _ => (new PreviewEntryResponse(true, entryName, entryRef.Kind, null, null, null, null, null, null,
                        "UNITY", null, null, entryRef.EstimatedSize, null, null, null), null)
                };
            }
            catch (Exception ex)
            {
                return (new PreviewEntryResponse(false, entryName, null, null, null, null, null, null, null,
                    "UNITY", null, null, null, null, null, $"Unity 资源预览失败: {ex.Message}"), null);
            }
        }
    }

    private static (PreviewEntryResponse, string?) PreviewTexture(
        AssetsFileInstance af, AssetTypeValueField bf, string entryName, string tempDir)
    {
        var tex = TextureFile.ReadTextureFile(bf);
        byte[] raw = tex.FillPictureData(af);
        if (raw == null || raw.Length == 0)
            throw new IOException("无法读取纹理数据（可能缺少外部 .resS 流文件）");

        var outPath = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ".png");
        if (!tex.DecodeTextureImage(raw, outPath, ImageExportType.Png))
            throw new IOException($"暂不支持解码此 Unity 纹理格式 ({(TextureFormat)tex.m_TextureFormat})");

        var size = new FileInfo(outPath).Length;
        var resp = new PreviewEntryResponse(
            Ok: true,
            EntryName: entryName,
            Kind: "image",
            MimeType: "image/png",
            FileToken: null,
            FileUrl: null,
            Width: tex.m_Width,
            Height: tex.m_Height,
            Bpp: 32,
            FormatTag: ((TextureFormat)tex.m_TextureFormat).ToString(),
            Encoding: null,
            Text: null,
            Size: size,
            HexPreview: null,
            Psb: null,
            Error: null);
        return (resp, outPath);
    }

    private static (PreviewEntryResponse, string?) PreviewAudio(
        UnitySession session, AssetsFileInstance af, AssetTypeValueField bf, string entryName, string tempDir)
    {
        var (audioData, ext, mime) = ExtractAudioBytes(session, af, bf);
        var outPath = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ext);
        File.WriteAllBytes(outPath, audioData);
        var resp = new PreviewEntryResponse(
            Ok: true,
            EntryName: entryName,
            Kind: "audio",
            MimeType: mime,
            FileToken: null,
            FileUrl: null,
            Width: null,
            Height: null,
            Bpp: null,
            FormatTag: ext.TrimStart('.').ToUpperInvariant(),
            Encoding: null,
            Text: null,
            Size: audioData.Length,
            HexPreview: null,
            Psb: null,
            Error: null);
        return (resp, outPath);
    }

    private static (PreviewEntryResponse, string?) PreviewText(AssetTypeValueField bf, string entryName)
    {
        var scriptField = bf["m_Script"];
        byte[] bytes = scriptField.IsDummy
            ? []
            : scriptField.Value?.AsByteArray ?? Encoding.UTF8.GetBytes(scriptField.AsString ?? "");

        if (IsLikelyBinary(bytes))
        {
            var hex = BitConverter.ToString(bytes.AsSpan(0, Math.Min(bytes.Length, 512)).ToArray()).Replace('-', ' ');
            return (new PreviewEntryResponse(true, entryName, "other", null, null, null, null, null, null,
                "TextAsset", null, null, bytes.Length, hex, null, null), null);
        }

        const int maxChars = 512 * 1024;
        var text = DecodeText(bytes, out var encodingName);
        if (text.Length > maxChars)
            text = text[..maxChars] + "\n... (内容过长，已截断显示)";

        return (new PreviewEntryResponse(true, entryName, "text", "text/plain", null, null, null, null, null,
            "TextAsset", encodingName, text, bytes.Length, null, null, null), null);
    }

    private static (byte[] Data, string Extension, string MimeType) ExtractAudioBytes(
        UnitySession session, AssetsFileInstance af, AssetTypeValueField bf)
    {
        byte[]? raw = null;
        var resource = bf["m_Resource"];
        if (!resource.IsDummy)
        {
            string source = resource["m_Source"].IsDummy ? "" : resource["m_Source"].AsString;
            long offset = resource["m_Offset"].IsDummy ? 0 : resource["m_Offset"].AsLong;
            long size = resource["m_Size"].IsDummy ? 0 : resource["m_Size"].AsLong;
            if (!string.IsNullOrWhiteSpace(source) && size > 0)
            {
                raw = ReadExternalResource(session, af, source, offset, size);
            }
        }

        if (raw == null || raw.Length == 0)
        {
            var audioDataField = bf["m_AudioData"];
            if (!audioDataField.IsDummy)
                raw = audioDataField.AsByteArray;
        }

        if (raw == null || raw.Length == 0)
            throw new IOException("无法读取 Unity 音频数据（可能缺少 .resource / .resS 流文件）");

        // Try FMOD5 FSB5 rebuild -> standard OGG/WAV
        if (raw.Length >= 4 && raw[0] == 'F' && raw[1] == 'S' && raw[2] == 'B' && raw[3] == '5')
        {
            if (FsbLoader.TryLoadFsbFromByteArray(raw, out var bank) && bank != null && bank.Samples.Count > 0)
            {
                if (bank.Samples[0].RebuildAsStandardFileFormat(out var rebuilt, out var fmtExt) && rebuilt != null)
                {
                    var normExt = "." + fmtExt.TrimStart('.').ToLowerInvariant();
                    return (rebuilt, normExt, AudioMime(normExt));
                }
            }
        }

        if (raw.Length >= 4 && raw[0] == 'O' && raw[1] == 'g' && raw[2] == 'g' && raw[3] == 'S')
            return (raw, ".ogg", "audio/ogg");
        if (raw.Length >= 4 && raw[0] == 'R' && raw[1] == 'I' && raw[2] == 'F' && raw[3] == 'F')
            return (raw, ".wav", "audio/wav");

        return (raw, ".fsb", "application/octet-stream");
    }

    private static byte[]? ReadExternalResource(
        UnitySession session, AssetsFileInstance af, string source, long offset, long size)
    {
        if (size <= 0 || size > 512 * 1024 * 1024) return null;

        // 1. Inside current AssetBundle
        if (session.Bundle != null)
        {
            var fileName = Path.GetFileName(source);
            int idx = session.Bundle.file.GetFileIndex(fileName);
            if (idx >= 0)
            {
                session.Bundle.file.GetFileRange(idx, out long fileStart, out long fileLen);
                if (offset >= 0 && offset + size <= fileLen)
                {
                    var reader = session.Bundle.file.DataReader;
                    reader.Position = fileStart + offset;
                    return reader.ReadBytes((int)size);
                }
            }
        }

        // 2. Sibling file on disk (for resources.assets / sharedassets*.assets)
        var baseDir = Path.GetDirectoryName(af.path) ?? Path.GetDirectoryName(session.ArchivePath);
        if (!string.IsNullOrEmpty(baseDir))
        {
            var cleanName = source.StartsWith("archive:/", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(source)
                : source;
            var diskPath = Path.Combine(baseDir, cleanName);
            if (!File.Exists(diskPath))
                diskPath = Path.Combine(baseDir, Path.GetFileName(cleanName));
            if (File.Exists(diskPath))
            {
                using var fs = File.OpenRead(diskPath);
                if (offset >= 0 && offset + size <= fs.Length)
                {
                    fs.Position = offset;
                    var buf = new byte[size];
                    fs.ReadExactly(buf);
                    return buf;
                }
            }
        }

        return null;
    }

    private static string AudioMime(string ext) => ext.ToLowerInvariant() switch
    {
        ".ogg" => "audio/ogg",
        ".wav" => "audio/wav",
        ".mp3" => "audio/mpeg",
        ".flac" => "audio/flac",
        ".m4a" => "audio/mp4",
        _ => "application/octet-stream"
    };

    private static bool IsLikelyBinary(byte[] bytes)
    {
        if (bytes.Length == 0) return false;
        int check = Math.Min(bytes.Length, 2048);
        int nulls = 0;
        int ctrl = 0;
        for (int i = 0; i < check; i++)
        {
            byte b = bytes[i];
            if (b == 0) nulls++;
            else if (b < 0x09 || (b > 0x0D && b < 0x20)) ctrl++;
        }
        return nulls > check / 20 || ctrl > check / 10;
    }

    private static string DecodeText(byte[] bytes, out string encodingName)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encodingName = "UTF-8 BOM";
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encodingName = "UTF-16 LE";
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        try
        {
            var utf8 = new UTF8Encoding(false, true);
            encodingName = "UTF-8";
            return utf8.GetString(bytes);
        }
        catch
        {
            encodingName = "Shift-JIS";
            return Encoding.GetEncoding(932).GetString(bytes);
        }
    }

    public ExtractResponse Extract(ExtractEntriesRequest request, string fullOutputDir)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(fullOutputDir);
            var errors = new List<string>();
            int extracted = 0;
            int failed = 0;

            try
            {
                var session = GetOrOpen(request.ArchivePath);
                IEnumerable<UnityEntryRef> targets = request.EntryNames is { Count: > 0 } names
                    ? names.Select(n => session.EntryMap.TryGetValue(n, out var r) ? r : null).OfType<UnityEntryRef>()
                    : session.Entries.Select(e => session.EntryMap[e.Name]);

                foreach (var entryRef in targets)
                {
                    try
                    {
                        var af = session.AssetFiles[entryRef.FileIndex];
                        var info = af.file.GetAssetInfo(entryRef.PathId)
                            ?? throw new FileNotFoundException("资源条目不存在");
                        var bf = session.Manager.GetBaseField(af, info);

                        var destPath = SafeOutputPath(fullOutputDir, entryRef.DisplayName);
                        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

                        switch (entryRef.ClassId)
                        {
                            case ClassTexture2D:
                            {
                                var tex = TextureFile.ReadTextureFile(bf);
                                var raw = tex.FillPictureData(af);
                                if (raw == null || raw.Length == 0)
                                    throw new IOException("纹理数据为空");
                                var pngPath = Path.ChangeExtension(destPath, ".png");
                                if (!tex.DecodeTextureImage(raw, pngPath, ImageExportType.Png))
                                    throw new IOException($"无法解码纹理格式 {(TextureFormat)tex.m_TextureFormat}");
                                break;
                            }
                            case ClassAudioClip:
                            {
                                var (audioData, ext, _) = ExtractAudioBytes(session, af, bf);
                                var audioPath = Path.ChangeExtension(destPath, ext);
                                File.WriteAllBytes(audioPath, audioData);
                                break;
                            }
                            case ClassTextAsset:
                            {
                                var scriptField = bf["m_Script"];
                                byte[] bytes = scriptField.IsDummy
                                    ? []
                                    : scriptField.Value?.AsByteArray ?? Encoding.UTF8.GetBytes(scriptField.AsString ?? "");
                                File.WriteAllBytes(destPath, bytes);
                                break;
                            }
                            case ClassVideoClip:
                            {
                                var extRes = bf["m_ExternalResources"];
                                string src = extRes.IsDummy || extRes["m_Source"].IsDummy ? "" : extRes["m_Source"].AsString;
                                long off = extRes.IsDummy || extRes["m_Offset"].IsDummy ? 0 : extRes["m_Offset"].AsLong;
                                long sz = extRes.IsDummy || extRes["m_Size"].IsDummy ? 0 : extRes["m_Size"].AsLong;
                                var vidBytes = !string.IsNullOrWhiteSpace(src) && sz > 0
                                    ? ReadExternalResource(session, af, src, off, sz)
                                    : null;
                                if (vidBytes == null || vidBytes.Length == 0)
                                    throw new IOException("无法读取视频数据流");
                                File.WriteAllBytes(destPath, vidBytes);
                                break;
                            }
                            default:
                                continue;
                        }
                        extracted++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        if (errors.Count < 30)
                            errors.Add($"{entryRef.DisplayName}: {ex.Message}");
                    }
                }

                return new ExtractResponse(extracted > 0 || failed == 0, extracted, failed, fullOutputDir, errors);
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
                return new ExtractResponse(false, extracted, failed + 1, fullOutputDir, errors);
            }
        }
    }

    private static string SafeOutputPath(string rootDir, string relativePath)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s != "." && s != "..")
            .Select(s =>
            {
                var chars = s.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
                var clean = new string(chars).Trim().TrimEnd('.');
                return clean.Length == 0 ? "_" : clean;
            })
            .ToArray();
        if (segments.Length == 0) segments = ["asset"];
        var full = Path.GetFullPath(Path.Combine(new[] { rootDir }.Concat(segments).ToArray()));
        var normalizedRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            throw new IOException("非法输出路径");
        return full;
    }

    public void CloseAll()
    {
        lock (_lock)
        {
            foreach (var session in _sessions) session.Dispose();
            _sessions.Clear();
        }
    }

    public void Dispose() => CloseAll();
}
