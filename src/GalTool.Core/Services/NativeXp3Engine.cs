using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GalTool.Core.Models;

namespace GalTool.Core.Services;

internal sealed class NativeXp3Engine : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr OpenDelegate(IntPtr archivePath, IntPtr rulesDir);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr PreviewDelegate(IntPtr archivePath, IntPtr entryName, IntPtr tempDir, IntPtr rulesDir);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr ExtractDelegate(IntPtr requestJson);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr RecoverNamesDelegate(IntPtr gameDir, IntPtr rulesDir);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void CloseAllDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeDelegate(IntPtr ptr);

    private readonly IntPtr _lib;
    private readonly OpenDelegate? _open;
    private readonly PreviewDelegate? _preview;
    private readonly ExtractDelegate? _extract;
    private readonly RecoverNamesDelegate? _recoverNames;
    private readonly CloseAllDelegate? _closeAll;
    private readonly FreeDelegate? _free;
    private readonly object _gate = new();

    public bool IsAvailable => _lib != IntPtr.Zero && _open != null && _preview != null && _extract != null && _free != null;
    public string? DllPath { get; }

    public NativeXp3Engine()
    {
        DllPath = LocateDll();
        if (DllPath != null && NativeLibrary.TryLoad(DllPath, out _lib))
        {
            _open = Bind<OpenDelegate>("galtool_xp3_open");
            _preview = Bind<PreviewDelegate>("galtool_xp3_preview");
            _extract = Bind<ExtractDelegate>("galtool_xp3_extract");
            _recoverNames = Bind<RecoverNamesDelegate>("galtool_xp3_recover_names");
            _closeAll = Bind<CloseAllDelegate>("galtool_xp3_close_all");
            _free = Bind<FreeDelegate>("galtool_xp3_free");
        }
    }

    private T? Bind<T>(string name) where T : Delegate =>
        NativeLibrary.TryGetExport(_lib, name, out var addr) ? Marshal.GetDelegateForFunctionPointer<T>(addr) : null;

    private static string? LocateDll()
    {
        const string dll = "galtool_xp3.dll";
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, dll),
            Path.Combine(AppContext.BaseDirectory, "tools", dll)
        };
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            candidates.Add(Path.Combine(dir.FullName, "src", "GalTool.Xp3Engine", "target", "release", dll));
            candidates.Add(Path.Combine(dir.FullName, "src", "GalTool.Xp3Engine", "target", "debug", dll));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private static IntPtr ToUtf8Ptr(string? text)
    {
        if (text == null) return IntPtr.Zero;
        var bytes = Encoding.UTF8.GetBytes(text);
        var ptr = Marshal.AllocHGlobal(bytes.Length + 1);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        Marshal.WriteByte(ptr, bytes.Length, 0);
        return ptr;
    }

    private string CallAndFree(IntPtr resultPtr)
    {
        if (resultPtr == IntPtr.Zero) return "{\"ok\":false,\"error\":\"native call returned null\"}";
        try { return Marshal.PtrToStringUTF8(resultPtr) ?? "{\"ok\":false,\"error\":\"invalid utf8\"}"; }
        finally { _free!(resultPtr); }
    }

    public OpenArchiveResponse Open(string archivePath, string? rulesDir)
    {
        lock (_gate)
        {
            var p1 = ToUtf8Ptr(archivePath);
            var p2 = ToUtf8Ptr(rulesDir);
            try
            {
                var json = CallAndFree(_open!(p1, p2));
                return JsonSerializer.Deserialize<OpenArchiveResponse>(json, JsonSerializerOptions.Web)
                    ?? throw new IOException("原生 XP3 引擎返回空结果");
            }
            finally
            {
                if (p1 != IntPtr.Zero) Marshal.FreeHGlobal(p1);
                if (p2 != IntPtr.Zero) Marshal.FreeHGlobal(p2);
            }
        }
    }

    public JsonElement PreviewRaw(string archivePath, string entryName, string tempDir, string? rulesDir)
    {
        lock (_gate)
        {
            var p1 = ToUtf8Ptr(archivePath);
            var p2 = ToUtf8Ptr(entryName);
            var p3 = ToUtf8Ptr(tempDir);
            var p4 = ToUtf8Ptr(rulesDir);
            try
            {
                var json = CallAndFree(_preview!(p1, p2, p3, p4));
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.Clone();
            }
            finally
            {
                if (p1 != IntPtr.Zero) Marshal.FreeHGlobal(p1);
                if (p2 != IntPtr.Zero) Marshal.FreeHGlobal(p2);
                if (p3 != IntPtr.Zero) Marshal.FreeHGlobal(p3);
                if (p4 != IntPtr.Zero) Marshal.FreeHGlobal(p4);
            }
        }
    }

    public JsonElement ExtractRaw(object request)
    {
        lock (_gate)
        {
            var p1 = ToUtf8Ptr(JsonSerializer.Serialize(request, JsonSerializerOptions.Web));
            try
            {
                var json = CallAndFree(_extract!(p1));
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.Clone();
            }
            finally
            {
                if (p1 != IntPtr.Zero) Marshal.FreeHGlobal(p1);
            }
        }
    }

    public RecoverNamesResponse RecoverNames(string gameDir, string rulesDir)
    {
        if (_recoverNames == null)
            return new RecoverNamesResponse(false, null, 0, 0, 0, 0, 0, 0, 0, "原生 XP3 引擎未加载");
        var p1 = ToUtf8Ptr(gameDir);
        var p2 = ToUtf8Ptr(rulesDir);
        try
        {
            var json = CallAndFree(_recoverNames(p1, p2));
            return JsonSerializer.Deserialize<RecoverNamesResponse>(json, JsonSerializerOptions.Web)
                ?? new RecoverNamesResponse(false, null, 0, 0, 0, 0, 0, 0, 0, "返回空结果");
        }
        finally
        {
            if (p1 != IntPtr.Zero) Marshal.FreeHGlobal(p1);
            if (p2 != IntPtr.Zero) Marshal.FreeHGlobal(p2);
        }
    }

    public void CloseAll()
    {
        if (!IsAvailable) return;
        lock (_gate) _closeAll?.Invoke();
    }

    public void Dispose()
    {
        CloseAll();
    }

    public static (PsbPreviewData Data, List<string?> LayerFiles) DecompilePsbWithFreeMote(string rawFile, string freeMoteDir)
    {
        var exe = Path.Combine(freeMoteDir, "PsbDecompile.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("未找到 FreeMote PsbDecompile.exe", exe);

        var directory = Path.GetDirectoryName(rawFile)!;
        var existing = new HashSet<string>(Directory.EnumerateFiles(directory, "*.png"), StringComparer.OrdinalIgnoreCase);

        RunFreeMote(exe, rawFile);

        var stem = Path.ChangeExtension(rawFile, null)!;
        var jsonPath = new[] { rawFile + ".json", stem + ".json" }.FirstOrDefault(File.Exists);
        var root = jsonPath != null ? JsonNode.Parse(File.ReadAllText(jsonPath)) as JsonObject : null;
        root ??= new JsonObject();

        var images = new[] { stem, rawFile + ".dir", rawFile + "_resources" }
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.png", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(directory, "*.png").Where(f => !existing.Contains(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var layers = new List<PsbLayerInfo>();
        var layerFiles = new List<string?>();
        int width = root["width"]?.GetValue<int>() ?? 0;
        int height = root["height"]?.GetValue<int>() ?? 0;

        if (root["layers"] is JsonArray arr && arr.Count > 0)
        {
            var items = arr.OfType<JsonObject>().Reverse().ToList();
            bool hasDiffGroups = items.Any(l => l["diff_id"] != null);
            int fullCanvasVisibleCount = items.Count(l =>
                (l["visible"]?.GetValue<int>() ?? 1) != 0
                && (l["left"]?.GetValue<int>() ?? 0) == 0 && (l["top"]?.GetValue<int>() ?? 0) == 0
                && (l["width"]?.GetValue<int>() ?? 0) >= width && (l["height"]?.GetValue<int>() ?? 0) >= height
                && width > 0 && height > 0);
            bool firstBaseSelected = false;

            foreach (var layer in items)
            {
                int id = layer["layer_id"]?.GetValue<int>() ?? layers.Count;
                string name = layer["name"]?.GetValue<string>() ?? id.ToString();
                int? diffId = layer["diff_id"]?.GetValue<int>();
                int? groupId = layer["group_layer_id"]?.GetValue<int>() ?? diffId;
                int lw = layer["width"]?.GetValue<int>() ?? 0;
                int lh = layer["height"]?.GetValue<int>() ?? 0;
                int ll = layer["left"]?.GetValue<int>() ?? 0;
                int lt = layer["top"]?.GetValue<int>() ?? 0;
                int opacity = layer["opacity"]?.GetValue<int>() ?? 255;
                int layerType = layer["layer_type"]?.GetValue<int>() ?? 0;

                string? Match(string key) => images.FirstOrDefault(file =>
                    string.Equals(Path.GetFileNameWithoutExtension(file), key, StringComparison.OrdinalIgnoreCase));
                var filePath = Match(id.ToString()) ?? Match(name) ?? Match($"{id}_{name}")
                    ?? images.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).EndsWith("_" + id, StringComparison.Ordinal));

                bool visible = (layer["visible"]?.GetValue<int>() ?? 1) != 0;
                if (hasDiffGroups)
                {
                    if (diffId == null && !firstBaseSelected && filePath != null)
                    {
                        visible = true;
                        firstBaseSelected = true;
                    }
                    else visible = false;
                }
                else if (fullCanvasVisibleCount > 1 && ll == 0 && lt == 0 && lw >= width && lh >= height && filePath != null)
                {
                    if (!firstBaseSelected)
                    {
                        visible = true;
                        firstBaseSelected = true;
                    }
                    else visible = false;
                }

                layers.Add(new PsbLayerInfo(id, name, groupId, layerType, ll, lt, lw, lh, opacity, visible, null, null));
                layerFiles.Add(filePath);
            }
        }
        else
        {
            foreach (var filePath in images)
            {
                var (pw, ph) = ReadPngDimensions(filePath);
                width = Math.Max(width, pw);
                height = Math.Max(height, ph);
                layers.Add(new PsbLayerInfo(layers.Count, Path.GetFileNameWithoutExtension(filePath), null, 0,
                    0, 0, pw, ph, 255, layers.Count == 0, null, null));
                layerFiles.Add(filePath);
            }
        }

        if (layers.Count == 0) throw new InvalidDataException("FreeMote 未生成可预览的图层");
        var sourceType = Path.GetExtension(rawFile).TrimStart('.').ToLowerInvariant();
        return (new PsbPreviewData(width, height, sourceType, layers), layerFiles);
    }

    public static void DecompilePsbInPlace(string targetFile, string freeMoteDir)
    {
        var exe = Path.Combine(freeMoteDir, "PsbDecompile.exe");
        if (!File.Exists(exe)) return;
        RunFreeMote(exe, targetFile);
    }

    private static void RunFreeMote(string exe, string inputPath)
    {
        using var child = Process.Start(new ProcessStartInfo(exe, "\"" + inputPath + "\"")
        {
            WorkingDirectory = Path.GetDirectoryName(exe),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        }) ?? throw new IOException("无法启动 FreeMote");
        child.StandardInput.Close();
        child.OutputDataReceived += (_, _) => { };
        child.ErrorDataReceived += (_, _) => { };
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        if (!child.WaitForExit(120000))
        {
            child.Kill();
            throw new TimeoutException("FreeMote 反编译超时");
        }
        child.WaitForExit();
        if (child.ExitCode != 0) throw new InvalidDataException($"FreeMote 退出码 {child.ExitCode}");
    }

    private static (int Width, int Height) ReadPngDimensions(string pngPath)
    {
        try
        {
            using var fs = File.OpenRead(pngPath);
            Span<byte> hdr = stackalloc byte[24];
            if (fs.Read(hdr) == 24 && hdr[0] == 0x89 && hdr[1] == 0x50 && hdr[2] == 0x4E && hdr[3] == 0x47)
            {
                int w = (hdr[16] << 24) | (hdr[17] << 16) | (hdr[18] << 8) | hdr[19];
                int h = (hdr[20] << 24) | (hdr[21] << 16) | (hdr[22] << 8) | hdr[23];
                return (w, h);
            }
        }
        catch { }
        return (0, 0);
    }
}
