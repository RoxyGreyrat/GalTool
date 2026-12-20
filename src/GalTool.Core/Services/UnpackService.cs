using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text.Json;
using GalTool.Core.Data;
using GalTool.Core.Models;

namespace GalTool.Core.Services;

public sealed class UnpackService : IDisposable
{
    private sealed record PreviewTokenEntry(string FilePath, string MimeType, DateTimeOffset CreatedAt);
    private readonly ConcurrentDictionary<string, PreviewTokenEntry> _tokens = new();
    private readonly ConcurrentDictionary<string, bool> _nativeXp3 = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _cacheLock = new();
    private readonly GalToolDb _db;
    private readonly UnpackWorkerClient _client;
    private readonly NativeXp3Engine _native = new();
    private readonly UnityAssetEngine _unity = new();
    private readonly ExhibitAifsEngine _aifs = new();
    private readonly string _preview;
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private const int MaxTokens = 400;
    private const int MaxPngBytes = 25 * 1024 * 1024;

    public UnpackService(GalToolDb db)
    {
        _db = db;
        _client = new(db);
        _preview = Directory.CreateDirectory(Path.Combine(db.DataDirectory, "cache", "preview")).FullName;
        foreach (var path in Directory.EnumerateFileSystemEntries(_preview))
        {
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)
                && File.GetLastWriteTimeUtc(path) < DateTime.UtcNow - Lifetime)
                Cleanup(path);
        }
    }

    private static T Read<T>(JsonElement data) => data.Deserialize<T>(JsonSerializerOptions.Web)
        ?? throw new IOException("解包程序返回空数据");

    public async Task<UnpackEngineStatus> GetStatusAsync() =>
        Read<UnpackEngineStatus>(await _client.CallAsync("status").ConfigureAwait(false));

    public async Task<List<SchemeItem>> ListSchemesAsync(string? formatTag = null, string? query = null)
    {
        var result = await _client.CallAsync("list_schemes", new { formatTag, query }).ConfigureAwait(false);
        return Read<List<SchemeItem>>(result.GetProperty("schemes"));
    }

    private static bool IsNativeLabel(string? scheme) =>
        !string.IsNullOrWhiteSpace(scheme) && scheme.StartsWith("内置原生", StringComparison.Ordinal);

    private static string? CleanGarbroScheme(string? scheme) =>
        string.IsNullOrWhiteSpace(scheme)
        || scheme.StartsWith("自动识别", StringComparison.Ordinal)
        || scheme.StartsWith("自动探测", StringComparison.Ordinal)
        || scheme.Equals("资源目录直读", StringComparison.Ordinal)
        || scheme.StartsWith("内置原生", StringComparison.Ordinal)
            ? null : scheme;

    public async Task<OpenArchiveResponse> OpenArchiveAsync(string archivePath, string? schemeName = null)
    {
        archivePath = Path.GetFullPath(archivePath);
        if (UnityAssetEngine.IsUnityArchive(archivePath))
            return await Task.Run(() => _unity.Open(archivePath)).ConfigureAwait(false);
        if (ExhibitAifsEngine.IsAifsArchive(archivePath))
            return await Task.Run(() => _aifs.Open(archivePath)).ConfigureAwait(false);
        if (IsNativeLabel(schemeName) && _native.IsAvailable)
        {
            var rulesDir = _db.GetSettings().RulesDirectory;
            var nativeRes = await Task.Run(() => _native.Open(archivePath, rulesDir)).ConfigureAwait(false);
            if (nativeRes.Ok) _nativeXp3[archivePath] = true;
            return nativeRes;
        }
        schemeName = CleanGarbroScheme(schemeName);
        bool explicitScheme = !string.IsNullOrWhiteSpace(schemeName);
        schemeName ??= _db.GetArchiveScheme(archivePath) ?? _db.GetFolderScheme(Path.GetDirectoryName(archivePath));

        if (!explicitScheme && string.IsNullOrWhiteSpace(schemeName)
            && archivePath.EndsWith(".xp3", StringComparison.OrdinalIgnoreCase))
        {
            var garbro = Read<OpenArchiveResponse>(
                await _client.CallAsync("open_archive", new { archivePath, schemeName }).ConfigureAwait(false));
            if (garbro.Ok)
            {
                _nativeXp3.TryRemove(archivePath, out _);
                return garbro;
            }
            if (garbro.NeedsScheme && _native.IsAvailable)
            {
                var rulesDir = _db.GetSettings().RulesDirectory;
                var openTask = Task.Run(() => _native.Open(archivePath, rulesDir));
                var completed = await Task.WhenAny(openTask, Task.Delay(TimeSpan.FromSeconds(12))).ConfigureAwait(false);
                if (completed == openTask)
                {
                    var nativeRes = await openTask.ConfigureAwait(false);
                    if (nativeRes.Ok)
                    {
                        _nativeXp3[archivePath] = true;
                        return nativeRes;
                    }
                }
            }
            return garbro;
        }

        _nativeXp3.TryRemove(archivePath, out _);
        var data = await _client.CallAsync("open_archive", new { archivePath, schemeName }).ConfigureAwait(false);
        var response = Read<OpenArchiveResponse>(data);
        if (response.Ok && !string.IsNullOrWhiteSpace(response.SchemeUsed)
            && !response.SchemeUsed.StartsWith("自动识别", StringComparison.Ordinal)
            && !response.SchemeUsed.StartsWith("自动探测", StringComparison.Ordinal)
            && !response.SchemeUsed.Equals("资源目录直读", StringComparison.Ordinal)
            && !response.SchemeUsed.StartsWith("内置原生", StringComparison.Ordinal))
            _db.SaveArchiveScheme(archivePath, response.SchemeUsed);
        return response;
    }

    public async Task<ExtractResponse> ExtractEntriesAsync(ExtractEntriesRequest request)
    {
        var path = Path.GetFullPath(request.ArchivePath);
        var output = request.OutputDir;
        if (string.IsNullOrWhiteSpace(output))
        {
            var root = _db.GetSettings().UnpackOutputRoot;
            if (string.IsNullOrWhiteSpace(root)) root = Path.Combine(_db.DataDirectory, "unpacked");
            var folder = Path.GetFileNameWithoutExtension(path).TrimEnd('.', ' ');
            output = Path.Combine(root, folder.Length == 0 ? "archive" : folder);
        }
        var fullOutput = Path.GetFullPath(output);
        if (UnityAssetEngine.IsUnityArchive(path))
            return await Task.Run(() => _unity.Extract(request with { ArchivePath = path }, fullOutput)).ConfigureAwait(false);
        if (ExhibitAifsEngine.IsAifsArchive(path))
            return await Task.Run(() => _aifs.Extract(request with { ArchivePath = path }, fullOutput)).ConfigureAwait(false);
        if (_native.IsAvailable && (IsNativeLabel(request.SchemeName)
            || (string.IsNullOrWhiteSpace(request.SchemeName) && _nativeXp3.ContainsKey(path))))
        {
            var rulesDir = _db.GetSettings().RulesDirectory;
            var raw = await Task.Run(() => _native.ExtractRaw(new
            {
                archivePath = path,
                entryNames = request.EntryNames,
                outputDir = fullOutput,
                convertImages = request.ConvertImages,
                rulesDir
            })).ConfigureAwait(false);
            var extracted = Read<ExtractResponse>(raw);
            if (request.DecompilePsb && raw.TryGetProperty("psbFiles", out var psbArr))
            {
                var freeMote = UnpackWorkerClient.LocateFreeMote();
                foreach (var item in psbArr.EnumerateArray())
                {
                    if (item.GetString() is { Length: > 0 } psbFile && File.Exists(psbFile))
                    {
                        try { await Task.Run(() => NativeXp3Engine.DecompilePsbInPlace(psbFile, freeMote)).ConfigureAwait(false); }
                        catch { /* keep raw psb file if FreeMote skips */ }
                    }
                }
            }
            return extracted;
        }
        var parameters = request with
        {
            ArchivePath = path, OutputDir = fullOutput,
            SchemeName = CleanGarbroScheme(request.SchemeName) ?? _db.GetArchiveScheme(path) ?? _db.GetFolderScheme(Path.GetDirectoryName(path))
        };
        return Read<ExtractResponse>(await _client.CallAsync("extract_entries", parameters).ConfigureAwait(false));
    }

    public async Task<RecoverNamesResponse> RecoverNamesAsync(string archivePath)
    {
        if (!_native.IsAvailable)
            return new RecoverNamesResponse(false, null, 0, 0, 0, 0, 0, 0, 0, "未找到内置原生 XP3 引擎 (galtool_xp3.dll)");
        var full = Path.GetFullPath(archivePath);
        var gameDir = Directory.Exists(full) ? full : Path.GetDirectoryName(full) ?? "";
        if (!Directory.Exists(gameDir))
            return new RecoverNamesResponse(false, null, 0, 0, 0, 0, 0, 0, 0, "游戏目录不存在");
        var rulesDir = Path.GetFullPath(_db.GetSettings().RulesDirectory);
        var result = await Task.Run(() => _native.RecoverNames(gameDir, rulesDir)).ConfigureAwait(false);
        if (result.Ok)
            await ReloadAsync().ConfigureAwait(false);
        return result;
    }

    public async Task ReloadAsync()
    {
        _native.CloseAll();
        _unity.CloseAll();
        _nativeXp3.Clear();
        await _client.CallAsync("status", restart: true).ConfigureAwait(false);
    }

    public async Task<PreviewEntryResponse> PreviewEntryAsync(string archivePath, string entryName, string? schemeName = null)
    {
        archivePath = Path.GetFullPath(archivePath);
        if (UnityAssetEngine.IsUnityArchive(archivePath))
            return await PreviewDirectAsync(tempDir => _unity.Preview(archivePath, entryName, tempDir)).ConfigureAwait(false);
        if (ExhibitAifsEngine.IsAifsArchive(archivePath))
            return await PreviewDirectAsync(tempDir => _aifs.Preview(archivePath, entryName, tempDir)).ConfigureAwait(false);
        if (_native.IsAvailable && (IsNativeLabel(schemeName)
            || (string.IsNullOrWhiteSpace(schemeName) && _nativeXp3.ContainsKey(archivePath))))
            return await PreviewNativeXp3Async(archivePath, entryName).ConfigureAwait(false);
        schemeName = CleanGarbroScheme(schemeName) ?? _db.GetArchiveScheme(archivePath) ?? _db.GetFolderScheme(Path.GetDirectoryName(archivePath));
        var tempDir = Path.Combine(_preview, Guid.NewGuid().ToString("N"));
        try
        {
            var data = await _client.CallAsync("preview_entry", new { archivePath, entryName, schemeName, tempDir })
                .ConfigureAwait(false);
            // Worker-only paths are deliberately absent from the REST response models.
            var result = Read<PreviewEntryResponse>(data);
            if (!result.Ok) return result;
            lock (_cacheLock)
            {
                RemoveExpired();
                if (result.Psb != null)
                {
                    var layers = result.Psb.Layers;
                    var files = data.GetProperty("psb").GetProperty("layers");
                    var paths = files.EnumerateArray().Select(layer => layer.GetProperty("filePath").GetString()).ToArray();
                    if (paths.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count() > MaxTokens)
                        throw new IOException("单次预览最多支持 400 张图层图片");
                    var registered = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (var i = 0; i < layers.Count; i++)
                    {
                        if (paths[i] is not { } path) continue;
                        if (!registered.TryGetValue(path, out var token))
                        {
                            token = Register(tempDir, path, "image/png");
                            registered.Add(path, token);
                        }
                        layers[i] = layers[i] with { ImageToken = token, ImageUrl = "/api/unpack/file/" + token };
                    }
                }
                else if (result.MimeType != null && data.TryGetProperty("filePath", out var file))
                {
                    var token = Register(tempDir, file.GetString()!, result.MimeType);
                    result = result with { FileToken = token, FileUrl = "/api/unpack/file/" + token };
                }
                return result;
            }
        }
        finally { Cleanup(tempDir); }
    }

    private async Task<PreviewEntryResponse> PreviewDirectAsync(
        Func<string, (PreviewEntryResponse Response, string? FilePath)> previewFunc)
    {
        var tempDir = Directory.CreateDirectory(Path.Combine(_preview, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var (result, mediaFile) = await Task.Run(() => previewFunc(tempDir)).ConfigureAwait(false);
            if (!result.Ok) return result;
            if (result.MimeType != null && !string.IsNullOrEmpty(mediaFile) && File.Exists(mediaFile))
            {
                lock (_cacheLock)
                {
                    RemoveExpired();
                    var token = Register(tempDir, mediaFile, result.MimeType);
                    return result with { FileToken = token, FileUrl = "/api/unpack/file/" + token };
                }
            }
            return result;
        }
        finally { Cleanup(tempDir); }
    }

    private async Task<PreviewEntryResponse> PreviewNativeXp3Async(string archivePath, string entryName)
    {
        var tempDir = Directory.CreateDirectory(Path.Combine(_preview, Guid.NewGuid().ToString("N"))).FullName;
        var rulesDir = _db.GetSettings().RulesDirectory;
        try
        {
            var data = await Task.Run(() => _native.PreviewRaw(archivePath, entryName, tempDir, rulesDir)).ConfigureAwait(false);
            var result = Read<PreviewEntryResponse>(data);
            if (!result.Ok) return result;

            if (result.Kind == "psb" && data.TryGetProperty("filePath", out var psbFileProp)
                && psbFileProp.GetString() is { Length: > 0 } rawPsb)
            {
                var freeMote = UnpackWorkerClient.LocateFreeMote();
                var (psbData, layerFiles) = await Task.Run(() => NativeXp3Engine.DecompilePsbWithFreeMote(rawPsb, freeMote))
                    .ConfigureAwait(false);
                lock (_cacheLock)
                {
                    RemoveExpired();
                    var registered = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < psbData.Layers.Count; i++)
                    {
                        if (layerFiles[i] is not { Length: > 0 } path || !File.Exists(path)) continue;
                        if (!registered.TryGetValue(path, out var token))
                        {
                            token = Register(tempDir, path, "image/png");
                            registered[path] = token;
                        }
                        psbData.Layers[i] = psbData.Layers[i] with { ImageToken = token, ImageUrl = "/api/unpack/file/" + token };
                    }
                    return result with { Psb = psbData };
                }
            }

            if (result.MimeType != null && data.TryGetProperty("filePath", out var fileProp)
                && fileProp.GetString() is { Length: > 0 } mediaFile && File.Exists(mediaFile))
            {
                lock (_cacheLock)
                {
                    RemoveExpired();
                    var token = Register(tempDir, mediaFile, result.MimeType);
                    return result with { FileToken = token, FileUrl = "/api/unpack/file/" + token };
                }
            }

            return result;
        }
        finally { Cleanup(tempDir); }
    }

    private string Register(string directory, string file, string mime)
    {
        file = Path.GetFullPath(file);
        if (!file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("预览文件路径无效");
        for (var current = file; !current.Equals(_preview, StringComparison.OrdinalIgnoreCase); current = Path.GetDirectoryName(current)!)
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("预览文件路径包含链接");
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var destination = Path.Combine(_preview, token + Path.GetExtension(file));
        File.Move(file, destination);
        if (_tokens.Count >= MaxTokens) Remove(_tokens.MinBy(p => p.Value.CreatedAt).Key);
        _tokens[token] = new(destination, mime, DateTimeOffset.UtcNow);
        return token;
    }

    public bool TryResolveFileToken(string token, out string filePath, out string mimeType)
    {
        filePath = mimeType = "";
        if (token is not { Length: 32 } || !_tokens.TryGetValue(token, out var item)) return false;
        if (DateTimeOffset.UtcNow - item.CreatedAt >= Lifetime || !File.Exists(item.FilePath))
        {
            Remove(token);
            return false;
        }
        filePath = item.FilePath;
        mimeType = item.MimeType;
        return true;
    }

    private void RemoveExpired()
    {
        var cutoff = DateTimeOffset.UtcNow - Lifetime;
        foreach (var pair in _tokens)
            if (pair.Value.CreatedAt <= cutoff) Remove(pair.Key);
    }

    private void Remove(string token)
    {
        if (_tokens.TryRemove(token, out var entry)) Cleanup(entry.FilePath);
    }

    private static void Cleanup(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Preview cleanup: {0}", ex.Message);
        }
    }

    public void SaveCoverFromToken(string gameId, string token)
    {
        if (!TryResolveFileToken(token, out var file, out var mime) || !mime.StartsWith("image/", StringComparison.Ordinal))
            throw new ArgumentException("无效的图片令牌");
        using var input = File.OpenRead(file);
        SaveCover(gameId, input, mime == "image/png");
    }

    public void SaveCoverFromDataUrl(string gameId, string dataUrl)
    {
        const string prefix = "data:image/png;base64,";
        if (string.IsNullOrEmpty(dataUrl) || !dataUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || dataUrl.Length - prefix.Length > 4 * ((MaxPngBytes + 2) / 3))
            throw new ArgumentException("请选择 25 MB 以内的 PNG 图片");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(dataUrl[prefix.Length..]); }
        catch (FormatException ex) { throw new ArgumentException("无效的 Base64 图片", ex); }
        if (bytes.Length > MaxPngBytes || !bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new ArgumentException("无效的 PNG 图片或文件过大");
        using var input = new MemoryStream(bytes);
        SaveCover(gameId, input, true);
    }

    private void SaveCover(string gameId, Stream input, bool png)
    {
        var game = _db.GetGame(gameId) ?? throw new FileNotFoundException("游戏不存在");
        if (Path.GetFileName(game.Id) != game.Id || game.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("无效的游戏编号");
        using var image = Image.FromStream(input, false, true);
        if (png && image.RawFormat.Guid != ImageFormat.Png.Guid) throw new ArgumentException("无效的 PNG 图片");
        var folder = Directory.CreateDirectory(Path.Combine(_db.DataDirectory, "covers"));
        var destination = Path.Combine(folder.FullName, game.Id + ".png");
        var temp = Path.Combine(folder.FullName, Path.GetRandomFileName());
        try
        {
            if (png)
            {
                input.Position = 0;
                using var output = File.Create(temp);
                input.CopyTo(output);
            }
            else image.Save(temp, ImageFormat.Png);
            File.Move(temp, destination, true);
            _db.UpdateGame(game.Id, new GameUpdatePatch { CoverPath = destination });
        }
        finally { File.Delete(temp); }
    }

    public void Dispose()
    {
        _native.Dispose();
        _unity.Dispose();
        _client.Dispose();
        lock (_cacheLock)
            foreach (var token in _tokens.Keys) Remove(token);
    }
}
