using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;

namespace GalTool.UnpackWorker;

internal sealed class PsbDecompiler
{
    private readonly string _exe;
    public bool Ready => File.Exists(_exe);
    public PsbDecompiler(string directory) => _exe = Path.Combine(directory, "PsbDecompile.exe");

    private void Run(string raw)
    {
        if (!Ready) throw new FileNotFoundException("未找到 FreeMote PsbDecompile.exe");
        using var child = Process.Start(new ProcessStartInfo(_exe, "\"" + raw + "\"")
        {
            WorkingDirectory = Path.GetDirectoryName(_exe), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        });
        child.StandardInput.Close();
        child.OutputDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
        child.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        if (!child.WaitForExit(120000))
        {
            child.Kill();
            throw new TimeoutException("FreeMote 超时");
        }
        child.WaitForExit();
        if (child.ExitCode != 0) throw new InvalidDataException($"FreeMote 退出码 {child.ExitCode}");
    }

    private static IEnumerable<string> Files(string directory)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            OutputFiles.RejectLink(path);
            if (Directory.Exists(path))
            {
                foreach (var child in Files(path)) yield return child;
            }
            else yield return path;
        }
    }

    public void Extract(string target)
    {
        // Keep the tool away from pre-existing sibling directories and links.
        var parent = Path.GetDirectoryName(target);
        var staging = Directory.CreateDirectory(Path.Combine(parent, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var input = Path.Combine(staging, Path.GetFileName(target));
            File.Copy(target, input);
            Run(input);
            var count = 0;
            foreach (var file in Files(staging))
            {
                if (file == input) continue;
                var destination = OutputFiles.Resolve(parent, file.Substring(staging.Length + 1));
                using var source = File.OpenRead(file);
                OutputFiles.Write(destination, output => source.CopyTo(output));
                count++;
            }
            if (count == 0) throw new InvalidDataException("FreeMote 未生成任何文件");
        }
        finally { Directory.Delete(staging, true); }
    }

    public object Preview(string raw)
    {
        var directory = Path.GetDirectoryName(raw);
        var existing = new HashSet<string>(Directory.EnumerateFiles(directory, "*.png"), StringComparer.OrdinalIgnoreCase);
        Run(raw);
        var stem = Path.ChangeExtension(raw, null);
        var json = new[] { raw + ".json", stem + ".json" }.FirstOrDefault(File.Exists);
        var root = json == null ? new JObject() : JToken.Parse(File.ReadAllText(json)) as JObject ?? new JObject();
        var images = new[] { stem, raw + ".dir", raw + "_resources" }
            .Where(Directory.Exists).SelectMany(Files)
            .Concat(Directory.EnumerateFiles(directory, "*.png").Where(f => !existing.Contains(f)))
            .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        var layers = new List<object>();
        var width = root.Value<int?>("width") ?? 0;
        var height = root.Value<int?>("height") ?? 0;
        if (root["layers"] is JArray array && array.Count > 0)
        {
            // Photoshop / Kirikiri .pimg stores layers top-to-bottom; reverse so bottom-to-top Canvas draw puts faces on top of base CGs.
            var items = array.OfType<JObject>().Reverse().ToList();
            bool hasDiffGroups = items.Any(l => l["diff_id"] != null);
            int fullCanvasVisibleCount = items.Count(l =>
                l.Value<int?>("visible") != 0
                && (l.Value<int?>("left") ?? 0) == 0 && (l.Value<int?>("top") ?? 0) == 0
                && (l.Value<int?>("width") ?? 0) >= width && (l.Value<int?>("height") ?? 0) >= height
                && width > 0 && height > 0);
            bool firstBaseSelected = false;
            foreach (var layer in items)
            {
                int id = layer.Value<int?>("layer_id") ?? layers.Count;
                string name = layer.Value<string>("name") ?? id.ToString();
                int? diffId = layer.Value<int?>("diff_id");
                int? groupId = layer.Value<int?>("group_layer_id") ?? diffId;
                int lw = layer.Value<int?>("width") ?? 0;
                int lh = layer.Value<int?>("height") ?? 0;
                int ll = layer.Value<int?>("left") ?? 0;
                int lt = layer.Value<int?>("top") ?? 0;
                string? Match(string key) => images.FirstOrDefault(file =>
                    string.Equals(Path.GetFileNameWithoutExtension(file), key, StringComparison.OrdinalIgnoreCase));
                var filePath = Match(id.ToString()) ?? Match(name) ?? Match($"{id}_{name}") ??
                    images.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).EndsWith("_" + id, StringComparison.Ordinal));
                bool visible = layer.Value<int?>("visible") != 0;
                if (hasDiffGroups)
                {
                    if (diffId == null && !firstBaseSelected && filePath != null)
                    {
                        visible = true;
                        firstBaseSelected = true;
                    }
                    else
                    {
                        visible = false;
                    }
                }
                else if (fullCanvasVisibleCount > 1 && ll == 0 && lt == 0 && lw >= width && lh >= height && filePath != null)
                {
                    if (!firstBaseSelected)
                    {
                        visible = true;
                        firstBaseSelected = true;
                    }
                    else
                    {
                        visible = false;
                    }
                }
                layers.Add(new
                {
                    id, name, groupId, layerType = layer.Value<int?>("layer_type") ?? 0,
                    left = ll, top = lt,
                    width = lw, height = lh,
                    opacity = layer.Value<int?>("opacity") ?? 255, visible,
                    filePath
                });
            }
        }
        else
        {
            foreach (var filePath in images)
            {
                using var stream = File.OpenRead(filePath);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                width = Math.Max(width, frame.PixelWidth);
                height = Math.Max(height, frame.PixelHeight);
                layers.Add(new
                {
                    id = layers.Count, name = Path.GetFileNameWithoutExtension(filePath), groupId = (int?)null,
                    layerType = 0, left = 0, top = 0, width = frame.PixelWidth, height = frame.PixelHeight,
                    opacity = 255, visible = layers.Count == 0, filePath
                });
            }
        }
        if (layers.Count == 0) throw new InvalidDataException("FreeMote 未生成可预览的图层");
        return new { width, height, sourceType = Path.GetExtension(raw).TrimStart('.').ToLowerInvariant(), layers };
    }
}
