using System.Diagnostics;
using GalTool.Core.Models;

namespace GalTool.Core.Services;

public sealed class EngineDetector
{
    // Comprehensive archive extension set covering GARbro-Mod (685 ArcFormats) + Unity + ExHIBIT + KrkrZ + RenPy + RPGMaker
    private static readonly HashSet<string> Archives = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xp3", ".pfs", ".pck", ".arc", ".int", ".pack", ".rpa", ".asar", ".rgss3a", ".rgss2a",
        ".rgssad", ".pimg", ".psb", ".psbz", ".cpk", ".pak", ".vfs", ".dat", ".data", ".bin",
        ".000", ".001", ".002", ".003", ".004", ".005", ".010",
        ".ovk", ".nwk", ".ypf", ".xfl", ".mpk", ".gxp", ".nsa", ".ns2", ".sar", ".warc", ".hxp",
        ".pf8", ".pf6", ".pf2", ".pk", ".med", ".npk", ".vpk", ".epk", ".ipf", ".uca", ".scb", ".rio",
        ".grp", ".bundle", ".ab", ".unity3d", ".assetbundle", ".assets", ".asset",
        // EntisGLS, NeXAS/GIGA, minori PAZ, CatSystem/HFA, CRI AFS, GPK2, ISM, DxLib, Aquaplus, Light.vn, etc.
        ".pac", ".noa", ".paz", ".hfa", ".afs", ".hac", ".gpk", ".isa", ".isv", ".dxa", ".sdat",
        ".mcdat", ".sud", ".wrc", ".ykc", ".npa", ".cpz", ".fa2", ".ipd", ".mrg", ".wolf", ".vol",
        ".lib", ".fpk", ".gar", ".gxa", ".mca", ".kif", ".afa", ".ald", ".alf", ".alk", ".aos",
        ".ar2", ".ar3", ".ard", ".arf", ".ark", ".box", ".bsa", ".cat", ".cgd", ".cgf", ".cmp",
        ".cpa", ".cpf", ".dl1", ".dlb", ".dpak", ".dpf", ".dpk", ".dpm", ".ep1", ".flk", ".fpd",
        ".glk", ".gpc", ".gsp", ".iaf", ".iar", ".ida", ".ifl", ".ifp", ".iga", ".iks", ".imp",
        ".kpc", ".lac", ".lax", ".lb5", ".lpk", ".lwg", ".mbf", ".mbl", ".mgd", ".mgr", ".mha",
        ".mif", ".mlk", ".mzp", ".naf", ".nfs", ".nkpack", ".nor", ".npf", ".npp", ".odn", ".opk",
        ".paq", ".pbz", ".pcarc", ".pcd", ".pcf", ".pcs", ".pfd", ".pk0", ".pka", ".pkb", ".pkc",
        ".pkd", ".pke", ".pkf", ".pkg", ".pkk", ".pkz", ".pla", ".pmx", ".pna", ".pni", ".qpk",
        ".rad", ".rlz", ".rsa", ".s25", ".saf", ".sda", ".sdp", ".sdt", ".sec5", ".sep5", ".ska",
        ".skn", ".slk", ".snd", ".snl", ".snn", ".snr", ".spc", ".spd", ".spt", ".sqz", ".stx",
        ".szs", ".tac", ".tan", ".tcd", ".tpf", ".tpk", ".ttd", ".ttp", ".udc", ".usf", ".usi",
        ".uwb", ".uwf", ".vbd", ".vct", ".vdt", ".vic", ".vndat", ".vsd", ".wag", ".war", ".wax",
        ".wbp", ".wda", ".wip", ".wpk", ".wsm", ".wvb", ".wvx", ".xarc", ".xpk", ".yk", ".ysk",
        ".zlk", ".zt", ".データ"
    };
    private static readonly HashSet<string> LooseMedia = new(StringComparer.OrdinalIgnoreCase)
    {
        ".g00", ".owp", ".ogg", ".wav", ".mp3", ".flac", ".nwa", ".adx", ".koe",
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tlg", ".hg3", ".hg2", ".pna", ".gyu",
        ".mos", ".prt", ".wip", ".msk", ".s25", ".tex",
        ".pimg", ".psb", ".omv", ".mp4", ".wmv"
    };
    private static readonly string[] IgnoredAssetDirs =
    [
        "save", "savedata", "save_chs", "userdata", "manual", "patch", "补丁", "補丁",
        "log", "logs", "crash", "smartsteamemu", "_commonredist", "全cg存档"
    ];
    private static readonly string[] Utilities =
    [
        "unins", "setup", "config", "crash", "update", "redist", "vcredist", "dxsetup", "locale",
        "garbro", "krkrextract", "unitycrashhandler"
    ];

    public GameItem Detect(string folderPath)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var game = new GameItem
        {
            Id = GameItem.IdForFolder(root), Title = new DirectoryInfo(root).Name, FolderPath = root
        };
        var files = Enumerate(root).ToList();
        game.CandidateExes = files.Where(f => f.Extension is ".exe" or ".bat")
            .OrderByDescending(f => Score(f, game.Title))
            .ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Select(f => f.FullPath).ToList();
        game.ExePath = game.CandidateExes.FirstOrDefault() ?? "";
        game.ArchiveFiles = CollectResources(root, files);

        Identify(game, files);
        ReadVersion(game);
        game.GuessedSavePaths = SavePaths(game).Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        game.CoverPath = new[] { "cover.jpg", "cover.png", "cover.webp", "folder.jpg", "folder.png" }
            .Select(name => Path.Combine(root, name)).FirstOrDefault(File.Exists);
        return game;
    }

    public List<ArchiveFileInfo> DiscoverResources(string folderPath)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
        if (!Directory.Exists(root)) return [];
        return CollectResources(root, Enumerate(root).ToList());
    }

    private static List<ArchiveFileInfo> CollectResources(string root, List<ArchiveFileInfo> files)
    {
        var result = new List<ArchiveFileInfo>();

        // 1) Discover asset folders containing loose proprietary/media files (e.g. SiglusEngine g00/, bgm/, wav/, mov/)
        var dirGroups = new Dictionary<string, (int Count, long Size)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (!LooseMedia.Contains(file.Extension)) continue;
            var dir = Path.GetDirectoryName(file.RelativePath);
            if (string.IsNullOrEmpty(dir)) continue;
            if (IsIgnoredPath(file.RelativePath)) continue;
            var segments = dir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) continue;
            // Roll up deeply nested asset folders (e.g. ExHIBIT res/g/ch/00040000 -> res/g/ch)
            var groupDir = segments.Length > 3
                ? Path.Combine(segments[0], segments[1], segments[2])
                : dir;
            dirGroups.TryGetValue(groupDir, out var prev);
            dirGroups[groupDir] = (prev.Count + 1, prev.Size + file.SizeBytes);
        }

        var folders = dirGroups
            .Where(kv => kv.Value.Count >= 2)
            .OrderByDescending(kv => kv.Value.Size)
            .Select(kv =>
            {
                var rel = kv.Key.Replace('\\', '/');
                var full = Path.Combine(root, kv.Key);
                return new ArchiveFileInfo($"📁 {rel}/ ({kv.Value.Count})", rel, full, kv.Value.Size, ".dir");
            })
            .ToList();
        result.AddRange(folders);

        // 2) Archive files: root-level first, then subdirectory archives (e.g. koe/*.ovk, GameData/*.pack, *_Data/**/*.bundle, extensionless dat01)
        var archives = files.Where(f => (Archives.Contains(f.Extension) || IsExtensionlessArchive(f))
                && !f.Name.Equals("global-metadata.dat", StringComparison.OrdinalIgnoreCase)
                && !f.Name.Equals("resources.resource", StringComparison.OrdinalIgnoreCase)
                && !f.RelativePath.Replace('\\', '/').Contains("il2cpp_data/", StringComparison.OrdinalIgnoreCase)
                && !IsIgnoredPath(f.RelativePath)
                && (f.SizeBytes >= 1024 || f.Extension is not (".dat" or ".bin" or "")))
            .OrderBy(f => f.RelativePath.Contains(Path.DirectorySeparatorChar) ? 1 : 0)
            .ThenByDescending(f => f.SizeBytes)
            .ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(0, 200 - result.Count));
        result.AddRange(archives);
        return result;
    }

    private static bool IsExtensionlessArchive(ArchiveFileInfo f)
    {
        if (!string.IsNullOrEmpty(f.Extension) || f.SizeBytes < 512 * 1024) return false;
        // Skip common non-archive extensionless files (e.g., Unity globalgamemanagers, level0, README)
        var lower = f.Name.ToLowerInvariant();
        if (lower.StartsWith("level") || lower.StartsWith("globalgamemanagers")
            || lower.StartsWith("unity") || lower.StartsWith("readme")
            || lower.StartsWith("license") || lower.StartsWith("sharedassets"))
            return false;
        return true;
    }

    private static bool IsIgnoredPath(string relativePath)
    {
        var dir = Path.GetDirectoryName(relativePath);
        if (string.IsNullOrEmpty(dir)) return false;
        var segments = dir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in segments)
        {
            var seg = raw.ToLowerInvariant();
            if (seg.StartsWith("save", StringComparison.OrdinalIgnoreCase)
                || IgnoredAssetDirs.Any(ig => seg.Equals(ig, StringComparison.OrdinalIgnoreCase)
                    || seg.Contains(ig, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static IEnumerable<ArchiveFileInfo> Enumerate(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 4,
            AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true
        };
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            long size;
            try { size = file.Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            yield return new(file.Name, Path.GetRelativePath(root, file.FullName), file.FullName,
                size, file.Extension.ToLowerInvariant());
        }
    }

    private static double Score(ArchiveFileInfo file, string folder)
    {
        var name = Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant();
        var title = folder.ToLowerInvariant();
        var depth = file.RelativePath.Count(c => c == Path.DirectorySeparatorChar);
        double score = Math.Log2(1 + (double)file.SizeBytes) - depth * 12;
        if (file.Extension == ".exe") score += 4;
        if (name == title) score += 32;
        else if (name.Length >= 3 && (name.Contains(title) || title.Contains(name))) score += 14;
        if (Utilities.Any(name.Contains)) score -= 150;
        return score;
    }

    private static void Identify(GameItem game, List<ArchiveFileInfo> files)
    {
        // Count each type of evidence once, even if a folder contains thousands of assets.
        var markers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var name = file.Name.ToLowerInvariant();
            var path = file.RelativePath.Replace('\\', '/').ToLowerInvariant();
            void Mark(string key) => markers.TryAdd(key, file.RelativePath);
            Mark(name);
            Mark(file.Extension);
            Mark(path);
            if (name.StartsWith("krkr") && file.Extension == ".exe") Mark("krkr*.exe");
            if (name.Contains("krkrz")) Mark("krkrz");
            if (name.StartsWith("tvp") && file.Extension == ".dll") Mark("tvp*.dll");
            if (path.StartsWith("plugin/") && file.Extension == ".dll") Mark("plugin/*.dll");
            if (name.StartsWith("reallive") && file.Extension == ".exe") Mark("reallive*.exe");
            if (name.StartsWith("data") && file.Extension == ".arc") Mark("data*.arc");
            if (path.StartsWith("gamedata/") && file.Extension == ".pack") Mark("gamedata/*.pack");
            if (name.Contains("livemaker")) Mark("livemaker");
            if (path.EndsWith("_data/globalgamemanagers")) Mark("*_data/globalgamemanagers");
        }
        foreach (var name in new[] { "renpy", "tyrano", "livemaker", "krkrz" })
            if (Directory.Exists(Path.Combine(game.FolderPath, name))) markers.TryAdd(name, name + "/");

        int best = 0;
        void Match(string engine, int weight, params string[] keys)
        {
            var evidence = keys.Where(markers.ContainsKey).Select(k => markers[k]).Distinct().ToList();
            if (evidence.Count == 0) return;
            int score = weight + Math.Min(2, evidence.Count - 1);
            if (score <= best) return;
            best = score;
            game.Engine = engine;
            game.EngineEvidence = evidence;
            game.EngineConfidence = score >= 4 ? "high" : score >= 2 ? "medium" : "low";
        }

        Match("Unity", 5, "unityplayer.dll", "*_data/globalgamemanagers");
        Match("ExHIBIT", markers.ContainsKey("exhibit.ini") || markers.ContainsKey("resident.dll") ? 5 : 3,
            "exhibit.ini", "resident.dll", ".gyu", ".rld", ".grp");
        Match("Escu:de", markers.ContainsKey("configure.cfg") && markers.ContainsKey("ev.bin") ? 5 : 2,
            "configure.cfg", "ev.bin", "script.bin", "gfx.bin", "st.bin");
        Match("EntisGLS", 4, ".noa", ".csx");
        Match("minori (PAZ)", 5, ".paz");
        Match("NeXAS", 4, ".pac");
        Match("Light.vn", 5, ".mcdat");
        Match("DxLib", 4, ".dxa");
        Match("CRI AFS", 4, ".afs");
        Match("GPK2", 4, ".gpk");
        Match("ISM", 4, ".isa", ".isv");
        Match("Leaf/Aquaplus", 4, ".sdat");
        Match("RPGMaker", 5, "game.rgss3a", "game.rgss2a", "game.rgssad", "www/data/system.json", "rpg_rt.exe");
        Match("RenPy", 5, "renpy", ".rpa", ".rpyc", ".rpyb");
        Match("Tyrano", 4, "resources/app.asar", "tyrano");
        Match("Artemis", 4, ".pfs", "pfs.000", "root.pfs");
        Match("SiglusEngine", markers.ContainsKey("siglusengine.exe") || markers.ContainsKey("scene.pck") ? 5 : 2,
            "siglusengine.exe", "scene.pck", ".g00", ".omv");
        Match("RealLive", markers.ContainsKey("reallive*.exe") || markers.ContainsKey("seen.txt") ? 4 : 2,
            "reallive*.exe", "seen.txt", "gameexe.ini");
        Match("BGI", markers.ContainsKey("bgi.exe") || markers.ContainsKey("bgi.gdb") ? 5 : 2,
            "bgi.exe", "data*.arc", "sysgrp.arc", "bgi.gdb");
        Match("CatSystem2", markers.ContainsKey("cs2.exe") || markers.ContainsKey(".hfa") ? 5 : 2,
            "cs2.exe", ".int", ".hg3", ".fes", ".hfa");
        Match("AdvHD", markers.ContainsKey("advhd.exe") || markers.ContainsKey("rio.arc") ? 5 : 2,
            "advhd.exe", "rio.arc", "chip.arc", ".pna");
        Match("QLIE", 4, "gamedata/*.pack", "bup.pack");
        Match("YU-RIS", 4, ".ypf");
        if (markers.ContainsKey("livemaker") || (markers.ContainsKey(".dat") && markers.ContainsKey(".ext")))
            Match("LiveMaker", markers.ContainsKey("livemaker") ? 4 : 1, "livemaker", ".dat", ".ext");

        bool modern = markers.ContainsKey("krkrz") || markers.ContainsKey(".pimg") || markers.ContainsKey(".psb");
        bool kirikiri = markers.ContainsKey(".xp3") || markers.ContainsKey("krkr*.exe") || markers.ContainsKey("tvp*.dll");
        if (modern || kirikiri || markers.ContainsKey("plugin/*.dll"))
        {
            bool z = modern || markers.ContainsKey("d3dcompiler_47.dll");
            Match(z ? "KirikiriZ" : "Kirikiri", kirikiri || markers.ContainsKey("krkrz") ? 4 : modern ? 2 : 1,
                ".xp3", "krkr*.exe", "tvp*.dll", "plugin/*.dll", ".pimg", ".psb", "krkrz", "d3dcompiler_47.dll");
        }

        game.UnpackerHint = game.Engine switch
        {
            "KirikiriZ" => "GARbro (crskycode) + FreeMote + HxNames",
            "Unity" => "内置 Unity 原生引擎",
            "ExHIBIT" => "GARbro + 内置 AiFS 引擎",
            "RenPy" => "RPA Tool",
            "Unknown" or "Tyrano" => "Manual",
            _ => "GARbro"
        };
    }

    private static void ReadVersion(GameItem game)
    {
        if (!game.ExePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var version = FileVersionInfo.GetVersionInfo(game.ExePath);
            game.PeProductName = version.ProductName;
            game.PeCompanyName = version.CompanyName;
            game.PeFileDescription = version.FileDescription;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // A locked executable need not prevent the rest of the scan.
        }
    }

    private static IEnumerable<string> SavePaths(GameItem game)
    {
        foreach (var name in new[] { "savedata", "save", "UserData" })
            yield return Path.Combine(game.FolderPath, name);

        static bool Safe(string? name) => !string.IsNullOrWhiteSpace(name)
            && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        var company = game.PeCompanyName?.Trim();
        var product = game.PeProductName?.Trim();
        foreach (var special in new[] { Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.ApplicationData })
        {
            var root = Environment.GetFolderPath(special);
            if (root.Length == 0) continue;
            if (Safe(company) && Safe(product)) yield return Path.Combine(root, company!, product!);
            if (Safe(product)) yield return Path.Combine(root, product!);
            if (Safe(company)) yield return Path.Combine(root, company!);
        }
    }
}
