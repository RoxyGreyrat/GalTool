using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using GameRes;

namespace GalTool.UnpackWorker;

internal sealed class SchemeAutoDetector
{
    private readonly Dictionary<string, (string Key, string Label)> _folderCache = new(StringComparer.OrdinalIgnoreCase);

    public bool TryDetectXp3(string archivePath, SchemeResolver resolver, out string matchedKey, out string algorithmLabel)
    {
        matchedKey = "";
        algorithmLabel = "";

        var xp3 = FormatCatalog.Instance.ArcFormats.FirstOrDefault(f => f.Tag == "XP3");
        if (xp3 == null) return false;
        var keys = resolver.GetKeysFor(xp3);
        if (keys.Count == 0) return false;

        // Build NoCrypt key to open the archive structure without decryption
        var noCryptPair = keys.FirstOrDefault(kv => kv.Value?.GetType().Name == "NoCrypt");
        if (string.IsNullOrEmpty(noCryptPair.Key)) return false;

        ArcFile? probeArc = null;
        try
        {
            resolver.Begin(noCryptPair.Key);
            probeArc = ArcFile.TryOpen(archivePath);
            if (probeArc == null || probeArc.Dir == null || probeArc.Dir.Count == 0)
                return false;

            var entries = probeArc.Dir.ToList();
            // Skip HxV4 obfuscated archives here (handled by native galtool_xp3.dll or GARbro auto-detect)
            int extensionless = entries.Take(10).Count(e => EntryMedia.Extension(e).Length == 0);
            if (entries.Count >= 5 && extensionless >= 8)
                return false;

            var probes = SelectProbeEntries(probeArc, entries);
            if (probes.Count == 0) return false;

            // Test cached folder algorithm first (< 1ms for sibling .xp3 archives in the same game!)
            var folder = Path.GetDirectoryName(archivePath) ?? "";
            if (_folderCache.TryGetValue(folder, out var cached)
                && keys.TryGetValue(cached.Key, out var cachedCrypt)
                && VerifyCrypt(probeArc, probes, cachedCrypt))
            {
                matchedKey = cached.Key;
                algorithmLabel = cached.Label;
                return true;
            }

            // Test NoCrypt first in case IsEncrypted flag is set on actually plaintext content
            if (VerifyCrypt(probeArc, probes, noCryptPair.Value))
            {
                matchedKey = noCryptPair.Key;
                algorithmLabel = "自动探测 · 无加密";
                _folderCache[folder] = (matchedKey, algorithmLabel);
                return true;
            }

            // Build deduplicated candidate list (skip HxCrypt which requires obfuscated index)
            var candidates = BuildCandidates(keys);
            foreach (var (key, crypt) in candidates)
            {
                if (VerifyCrypt(probeArc, probes, crypt))
                {
                    var algoName = crypt.GetType().Name;
                    matchedKey = key;
                    algorithmLabel = $"自动探测 · {algoName}";
                    _folderCache[folder] = (matchedKey, algorithmLabel);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[AutoDetect] {ex.Message}");
        }
        finally
        {
            probeArc?.Dispose();
        }
        return false;
    }

    private sealed class ProbeSample
    {
        public Entry Entry { get; }
        public string Ext { get; }
        public byte[] RawHeader { get; }
        public ProbeSample(Entry entry, string ext, byte[] rawHeader)
        {
            Entry = entry;
            Ext = ext;
            RawHeader = rawHeader;
        }
    }

    private static List<ProbeSample> SelectProbeEntries(ArcFile arc, List<Entry> entries)
    {
        int Priority(Entry e)
        {
            var ext = EntryMedia.Extension(e);
            if (ext is ".png" or ".ogg" or ".tlg" or ".wav" or ".bmp" or ".jpg" or ".jpeg" or ".webp" or ".psb" or ".pimg") return 0;
            if (ext is ".tjs" or ".ks" or ".txt" or ".ini" or ".csv" or ".sli" or ".asd") return 1;
            return 2;
        }

        var ordered = entries
            .Where(e => e.Size >= 24 && e.Size <= 32 * 1024 * 1024)
            .OrderBy(Priority)
            .ThenBy(e => e.Size)
            .Take(20);

        var result = new List<ProbeSample>(3);
        foreach (var entry in ordered)
        {
            var ext = EntryMedia.Extension(entry);
            if (Priority(entry) == 2) continue;
            try
            {
                using var stream = arc.OpenEntry(entry);
                var buf = new byte[Math.Min(128, (int)entry.Size)];
                int total = 0;
                while (total < buf.Length)
                {
                    int n = stream.Read(buf, total, buf.Length - total);
                    if (n <= 0) break;
                    total += n;
                }
                if (total >= 16)
                {
                    if (total < buf.Length) Array.Resize(ref buf, total);
                    result.Add(new ProbeSample(entry, ext, buf));
                    if (result.Count >= 3) break;
                }
            }
            catch { }
        }
        return result;
    }

    private static List<(string Key, object Crypt)> BuildCandidates(Dictionary<string, object> keys)
    {
        // Prioritize common fast non-CxEncryption crypts first, then CxEncryption, deduplicating identical instances/keys
        int OrderGroup(string typeName) => typeName switch
        {
            "NekoWorksCrypt" or "MadoCrypt" or "XorCrypt" or "HashCrypt" => 0,
            "FlyingShineCrypt" or "AkabeiCrypt" or "AppliqueCrypt" or "DieselmineCrypt"
                or "PoringSoftCrypt" or "SourireCrypt" or "NatsupochiCrypt" or "NephriteCrypt"
                or "SmileCrypt" or "SmxCrypt" => 1,
            "CxEncryption" => 2,
            _ => 3
        };

        var seenFingerprints = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<(string Key, object Crypt)>();
        foreach (var kv in keys.OrderBy(k => OrderGroup(k.Value?.GetType().Name ?? "")))
        {
            var crypt = kv.Value;
            if (crypt == null) continue;
            var type = crypt.GetType();
            var name = type.Name;
            if (name is "NoCrypt" or "HxCrypt" or "HxCryptLite") continue;

            var fp = Fingerprint(crypt);
            if (fp != null && !seenFingerprints.Add(fp)) continue;
            list.Add((kv.Key, crypt));
        }
        return list;
    }

    private static string? Fingerprint(object crypt)
    {
        try
        {
            var type = crypt.GetType();
            var sb = new StringBuilder(type.FullName);
            foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (f.Name.IndexOf("program", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var val = f.GetValue(crypt);
                sb.Append('|').Append(f.Name).Append('=');
                if (val == null) sb.Append("null");
                else if (val is byte[] ba) sb.Append(Convert.ToBase64String(ba, 0, Math.Min(ba.Length, 32))).Append('#').Append(ba.Length);
                else if (val is uint[] ua) sb.Append(ua.Length > 0 ? $"{ua[0]:X}:{ua[ua.Length - 1]:X}#{ua.Length}" : "0");
                else if (val is Array arr) sb.Append(arr.Length);
                else sb.Append(val);
            }
            return sb.ToString();
        }
        catch { return null; }
    }

    private static bool VerifyCrypt(ArcFile arc, List<ProbeSample> probes, object crypt)
    {
        try
        {
            var type = crypt.GetType();
            var init = type.GetMethod("Init", new[] { typeof(ArcFile) });
            init?.Invoke(crypt, new object[] { arc });

            var filterMethod = type.GetMethod("EntryReadFilter");
            bool hasCustomFilter = filterMethod != null && filterMethod.DeclaringType?.Name != "ICrypt";
            var decryptMethod = type.GetMethod("Decrypt", new[] { probes[0].Entry.GetType(), typeof(long), typeof(byte[]), typeof(int), typeof(int) });

            int passed = 0;
            int required = Math.Min(2, probes.Count);
            foreach (var probe in probes)
            {
                var buf = (byte[])probe.RawHeader.Clone();
                byte[] decrypted;
                if (hasCustomFilter)
                {
                    using var ms = new MemoryStream(buf);
                    using var filtered = (Stream)filterMethod!.Invoke(crypt, new object[] { probe.Entry, ms });
                    decrypted = new byte[buf.Length];
                    int total = 0;
                    while (total < decrypted.Length)
                    {
                        int n = filtered.Read(decrypted, total, decrypted.Length - total);
                        if (n <= 0) break;
                        total += n;
                    }
                    if (total < 16) return false;
                    if (total < decrypted.Length) Array.Resize(ref decrypted, total);
                }
                else if (decryptMethod != null)
                {
                    decryptMethod.Invoke(crypt, new object[] { probe.Entry, 0L, buf, 0, buf.Length });
                    decrypted = buf;
                }
                else
                {
                    return false;
                }

                if (!MatchesStrictMagic(probe.Ext, decrypted))
                    return false;

                passed++;
                if (passed >= required) return true;
            }
            return passed > 0 && passed == probes.Count;
        }
        catch
        {
            return false;
        }
    }

    private static bool MatchesStrictMagic(string ext, byte[] b)
    {
        switch (ext)
        {
            case ".png":
                if (b.Length < 24) return false;
                if (!(b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47
                    && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)) return false;
                if (!(b[12] == 'I' && b[13] == 'H' && b[14] == 'D' && b[15] == 'R')) return false;
                int w = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
                int h = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
                return w > 0 && w <= 16384 && h > 0 && h <= 16384;

            case ".ogg":
                return b.Length >= 6 && b[0] == 'O' && b[1] == 'g' && b[2] == 'g' && b[3] == 'S' && b[4] == 0;

            case ".wav":
                return b.Length >= 16 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
                    && b[8] == 'W' && b[9] == 'A' && b[10] == 'V' && b[11] == 'E';

            case ".tlg":
                return b.Length >= 11 && b[0] == 'T' && b[1] == 'L' && b[2] == 'G'
                    && (b[3] == '0' || b[3] == '5' || b[3] == '6') && b[4] == '.' && b[5] == '0';

            case ".jpg":
            case ".jpeg":
                return b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF && (b[3] >= 0xE0 && b[3] <= 0xEF || b[3] == 0xDB);

            case ".bmp":
                return b.Length >= 14 && b[0] == 'B' && b[1] == 'M' && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0;

            case ".webp":
                return b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
                    && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P';

            case ".psb":
            case ".pimg":
                return b.Length >= 4 && ((b[0] == 'P' && b[1] == 'S' && b[2] == 'B' && b[3] == 0)
                    || (b[0] == 'm' && b[1] == 'd' && b[2] == 'f' && b[3] == 0));

            case ".tjs":
            case ".ks":
            case ".txt":
            case ".ini":
            case ".csv":
            case ".sli":
            case ".asd":
                if (b.Length >= 8 && b[0] == 'T' && b[1] == 'J' && b[2] == 'S' && b[3] == '2' && b[4] == '1' && b[5] == '0' && b[6] == '0' && b[7] == 0)
                    return true;
                if (b.Length >= 5 && b[0] == 0xFE && b[1] == 0xFE && b[2] <= 2 && b[3] == 0xFF && b[4] == 0xFE)
                    return true;
                if (b.Length >= 4 && ((b[0] == 0xFF && b[1] == 0xFE && b[3] == 0 && b[2] >= 9 && b[2] <= 126)
                    || (b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)))
                    return true;
                int check = Math.Min(b.Length, 64);
                int printable = 0;
                for (int i = 0; i < check; i++)
                {
                    byte c = b[i];
                    if (c == 0) return false;
                    if (c == 9 || c == 10 || c == 13 || (c >= 32 && c <= 126)) printable++;
                }
                return printable * 100 >= check * 92;

            default:
                return false;
        }
    }
}
