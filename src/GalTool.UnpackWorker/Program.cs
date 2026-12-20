using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using GameRes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GalTool.UnpackWorker;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Console.InputEncoding = Encoding.UTF8;
            Console.OutputEncoding = new UTF8Encoding(false);
            var output = Console.Out;
            Console.SetOut(Console.Error);
            Trace.Listeners.Clear();
            Trace.Listeners.Add(new TextWriterTraceListener(Console.Error));

            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Run(args, output);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Run(string[] args, TextWriter output)
    {
        var root = AppDomain.CurrentDomain.BaseDirectory;
        var rules = Argument(args, "--rules-dir");
        var freeMote = Argument(args, "--freemote-dir") ?? Path.GetFullPath(Path.Combine(root, "..", "FreeMote"));
        var data = Path.Combine(root, "GameData");
        var database = Path.Combine(data, "Formats.dat");
        if (rules != null && Directory.Exists(rules))
        {
            Directory.CreateDirectory(data);
            var hxMergedPath = Path.Combine(data, "HxNames.lst");
            var mergedTime = File.Exists(hxMergedPath) ? File.GetLastWriteTimeUtc(hxMergedPath) : DateTime.MinValue;
            var lstFiles = new DirectoryInfo(rules).EnumerateFiles("*.lst").ToList();
            bool needHxMerge = lstFiles.Any(s =>
                s.Name.StartsWith("HxNames", StringComparison.OrdinalIgnoreCase)
                && !s.FullName.Equals(hxMergedPath, StringComparison.OrdinalIgnoreCase)
                && s.LastWriteTimeUtc > mergedTime);
            foreach (var source in lstFiles)
            {
                var target = new FileInfo(Path.Combine(data, source.Name));
                if (source.FullName.Equals(target.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!target.Exists || source.LastWriteTimeUtc > target.LastWriteTimeUtc || source.Length > target.Length)
                    source.CopyTo(target.FullName, true);
            }
            if (needHxMerge)
            {
                var hxLines = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                if (File.Exists(hxMergedPath))
                {
                    foreach (var l in File.ReadLines(hxMergedPath))
                        if (!string.IsNullOrWhiteSpace(l)) hxLines.Add(l.Trim());
                }
                bool hxChanged = false;
                foreach (var source in lstFiles)
                {
                    if (!source.Name.StartsWith("HxNames", StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var l in File.ReadLines(source.FullName))
                        if (!string.IsNullOrWhiteSpace(l) && hxLines.Add(l.Trim())) hxChanged = true;
                }
                if (hxChanged && hxLines.Count > 0)
                    File.WriteAllLines(hxMergedPath, hxLines, new UTF8Encoding(false));
            }
            var custom = Path.Combine(rules, "Formats.dat");
            if (File.Exists(custom)) database = custom;
        }

        var catalog = FormatCatalog.Instance;
        using (var stream = File.OpenRead(database)) catalog.DeserializeScheme(stream);
        using var resolver = new SchemeResolver(catalog);
        var psb = new PsbDecompiler(freeMote);
        using var sessions = new ArchiveSessionManager(resolver, psb);
        string? line;
        while ((line = Console.ReadLine()) != null)
        {
            JToken? id = null;
            string response;
            try
            {
                var request = JObject.Parse(line);
                id = request["id"];
                var p = request["params"] as JObject ?? new JObject();
                resolver.Begin(p.Value<string>("schemeName"));
                object result = request.Value<string>("cmd") switch
                {
                    "status" => new
                    {
                        ready = true,
                        workerPath = Path.Combine(root, "GalTool.UnpackWorker.exe"),
                        garbroReady = catalog.ArcFormats.Any(),
                        arcFormatCount = catalog.ArcFormats.Count(),
                        imageFormatCount = catalog.ImageFormats.Count(),
                        audioFormatCount = catalog.AudioFormats.Count(),
                        schemeCount = resolver.Count, formatsDatPath = database, freeMoteReady = psb.Ready
                    },
                    "list_schemes" => resolver.List(p.Value<string>("formatTag"), p.Value<string>("query")),
                    "open_archive" => sessions.Open(p),
                    "preview_entry" => sessions.Preview(p),
                    "extract_entries" => sessions.Extract(p),
                    "close_all" => sessions.CloseAll(),
                    _ => throw new ArgumentException("Unknown worker command.")
                };
                response = JsonConvert.SerializeObject(new { id, ok = true, data = result, error = (string?)null });
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                response = JsonConvert.SerializeObject(new { id, ok = false, data = (object?)null, error = ex.Message });
            }
            output.WriteLine(response);
            output.Flush();
        }
    }

    private static string? Argument(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : null;
    }
}
