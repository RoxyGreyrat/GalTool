using System.Buffers.Binary;
using System.Text.RegularExpressions;
using GalTool.Core.Models;

namespace GalTool.Core.Services;

/// <summary>
/// Native reader for ExHIBIT (Moonstone, etc.) AiFS multi-volume voice/resource GRP archives
/// (e.g. res2000.grp index + res2001.grp / res2002.grp data volumes).
/// </summary>
public sealed partial class ExhibitAifsEngine
{
    private sealed record AifsEntry(int VolumeIndex, string VolumePath, uint Id, uint Offset, uint Size, string Name, string Extension, string Kind);

    [GeneratedRegex(@"^(.*?)(\d{3,4})$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedGrpPattern();

    public static bool IsAifsArchive(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Directory.Exists(path) || !File.Exists(path))
            return false;
        if (!Path.GetExtension(path).Equals(".grp", StringComparison.OrdinalIgnoreCase))
            return false;
        return ResolveIndexAndVolume(path, out _, out _);
    }

    private static bool HasAifsMagic(string path)
    {
        try
        {
            Span<byte> buf = stackalloc byte[4];
            using var fs = File.OpenRead(path);
            return fs.Read(buf) == 4 && buf.SequenceEqual("AiFS"u8);
        }
        catch { return false; }
    }

    private static bool ResolveIndexAndVolume(string archivePath, out string indexPath, out int? filterVolume)
    {
        indexPath = "";
        filterVolume = null;

        if (HasAifsMagic(archivePath))
        {
            indexPath = archivePath;
            return true;
        }

        // If user clicked a data volume like res2001.grp or res2002.grp, find sibling res2000.grp
        var dir = Path.GetDirectoryName(archivePath);
        var stem = Path.GetFileNameWithoutExtension(archivePath);
        if (string.IsNullOrEmpty(dir)) return false;

        var m = NumberedGrpPattern().Match(stem);
        if (!m.Success) return false;

        var prefix = m.Groups[1].Value;
        if (!int.TryParse(m.Groups[2].Value, out int num)) return false;

        int baseNum = (num / 100) * 100;
        int volIdx = num - baseNum;
        if (volIdx <= 0) return false;

        var candidateIndex = Path.Combine(dir, $"{prefix}{baseNum.ToString().PadLeft(m.Groups[2].Value.Length, '0')}.grp");
        if (File.Exists(candidateIndex) && HasAifsMagic(candidateIndex))
        {
            indexPath = candidateIndex;
            filterVolume = volIdx;
            return true;
        }

        return false;
    }

    private static List<AifsEntry> ParseIndex(string indexPath, int? filterVolume)
    {
        var data = File.ReadAllBytes(indexPath);
        if (data.Length < 16 || !data.AsSpan(0, 4).SequenceEqual("AiFS"u8))
            throw new InvalidDataException("无效的 ExHIBIT AiFS 索引文件");

        var dir = Path.GetDirectoryName(indexPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(indexPath);
        var m = NumberedGrpPattern().Match(stem);
        string prefix = m.Success ? m.Groups[1].Value : "res";
        int digits = m.Success ? m.Groups[2].Value.Length : 4;
        int baseNum = m.Success && int.TryParse(m.Groups[2].Value, out int n) ? n : 2000;

        uint volumeCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12, 4));
        int pos = 16;
        var entries = new List<AifsEntry>();

        for (int v = 0; v < volumeCount; v++)
        {
            if (pos + 20 > data.Length) break;
            // u32 flags, u32 volIdx, u32 firstId, u32 lastId, u32 count
            int volIdx = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4, 4));
            uint firstId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 8, 4));
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 16, 4));
            pos += 20;

            long tableBytes = (long)count * 8;
            if (pos + tableBytes > data.Length)
                count = (uint)((data.Length - pos) / 8);

            var volPath = Path.Combine(dir, $"{prefix}{(baseNum + volIdx).ToString().PadLeft(digits, '0')}.grp");
            bool includeVol = !filterVolume.HasValue || filterVolume.Value == volIdx;

            if (includeVol && File.Exists(volPath))
            {
                var volLen = new FileInfo(volPath).Length;
                // Sniff first non-empty entry in this volume to determine extension/kind
                string defaultExt = ".ogg";
                string defaultKind = "audio";
                using (var vfs = File.OpenRead(volPath))
                {
                    for (int i = 0; i < count; i++)
                    {
                        uint off = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + i * 8, 4));
                        uint sz = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + i * 8 + 4, 4));
                        if (sz > 8 && off + 8 <= volLen)
                        {
                            Span<byte> magic = stackalloc byte[8];
                            vfs.Position = off;
                            if (vfs.Read(magic) >= 4)
                            {
                                (defaultExt, defaultKind) = SniffMagic(magic);
                            }
                            break;
                        }
                    }
                }

                string volPrefix = volumeCount > 1 && !filterVolume.HasValue ? $"vol{volIdx}/" : "";
                for (uint i = 0; i < count; i++)
                {
                    uint off = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + (int)i * 8, 4));
                    uint sz = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + (int)i * 8 + 4, 4));
                    if (sz == 0 || (long)off + sz > volLen) continue;
                    uint id = firstId + i;
                    var name = $"{volPrefix}{id:D6}{defaultExt}";
                    entries.Add(new AifsEntry(volIdx, volPath, id, off, sz, name, defaultExt, defaultKind));
                }
            }

            pos += (int)tableBytes;
        }

        return entries;
    }

    private static (string Ext, string Kind) SniffMagic(ReadOnlySpan<byte> magic)
    {
        if (magic.StartsWith("OggS"u8)) return (".ogg", "audio");
        if (magic.StartsWith("RIFF"u8)) return (".wav", "audio");
        if (magic.StartsWith("GYU\x1a"u8)) return (".gyu", "image");
        if (magic.StartsWith("\x89PNG"u8)) return (".png", "image");
        return (".bin", "other");
    }

    public OpenArchiveResponse Open(string archivePath)
    {
        try
        {
            archivePath = Path.GetFullPath(archivePath);
            if (!ResolveIndexAndVolume(archivePath, out var indexPath, out var filterVol))
                throw new InvalidDataException("不是有效的 ExHIBIT AiFS 封包");

            var parsed = ParseIndex(indexPath, filterVol);
            var list = parsed.Select((e, idx) => new UnpackEntry(
                idx, e.Name, e.Kind, e.Size, e.Offset, e.Extension, e.Kind)).ToList();

            var desc = filterVol.HasValue
                ? $"ExHIBIT AiFS 语音分卷 #{filterVol}"
                : "ExHIBIT AiFS 语音封包索引";
            return new OpenArchiveResponse(
                Ok: true,
                ArchivePath: archivePath,
                FormatTag: "AIFS",
                Description: desc,
                SchemeUsed: "内置原生解析 · ExHIBIT AiFS",
                NeedsScheme: false,
                Notice: null,
                AvailableSchemes: [],
                Entries: list,
                Error: null);
        }
        catch (Exception ex)
        {
            return new OpenArchiveResponse(false, Path.GetFullPath(archivePath), "AIFS",
                "ExHIBIT AiFS 封包", null, false, null, [], [], ex.Message);
        }
    }

    public (PreviewEntryResponse Response, string? FilePath) Preview(string archivePath, string entryName, string tempDir)
    {
        try
        {
            archivePath = Path.GetFullPath(archivePath);
            if (!ResolveIndexAndVolume(archivePath, out var indexPath, out var filterVol))
                throw new InvalidDataException("不是有效的 ExHIBIT AiFS 封包");

            var parsed = ParseIndex(indexPath, filterVol);
            var item = parsed.FirstOrDefault(e => e.Name.Equals(entryName, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException("未找到该语音条目");

            var bytes = ReadSlice(item);
            var (ext, kind) = bytes.Length >= 4 ? SniffMagic(bytes.AsSpan(0, 8)) : (item.Extension, item.Kind);
            Directory.CreateDirectory(tempDir);
            var outPath = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ext);
            File.WriteAllBytes(outPath, bytes);

            var mime = ext switch
            {
                ".ogg" => "audio/ogg",
                ".wav" => "audio/wav",
                ".png" => "image/png",
                _ => "application/octet-stream"
            };

            return (new PreviewEntryResponse(
                Ok: true,
                EntryName: entryName,
                Kind: kind,
                MimeType: mime,
                FileToken: null,
                FileUrl: null,
                Width: null,
                Height: null,
                Bpp: null,
                FormatTag: ext.TrimStart('.').ToUpperInvariant(),
                Encoding: null,
                Text: null,
                Size: bytes.Length,
                HexPreview: null,
                Psb: null,
                Error: null), outPath);
        }
        catch (Exception ex)
        {
            return (new PreviewEntryResponse(false, entryName, null, null, null, null, null, null, null,
                "AIFS", null, null, null, null, null, ex.Message), null);
        }
    }

    public ExtractResponse Extract(ExtractEntriesRequest request, string fullOutputDir)
    {
        Directory.CreateDirectory(fullOutputDir);
        var errors = new List<string>();
        int extracted = 0;
        int failed = 0;

        try
        {
            var archivePath = Path.GetFullPath(request.ArchivePath);
            if (!ResolveIndexAndVolume(archivePath, out var indexPath, out var filterVol))
                throw new InvalidDataException("不是有效的 ExHIBIT AiFS 封包");

            var parsed = ParseIndex(indexPath, filterVol);
            var map = parsed.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
            IEnumerable<AifsEntry> targets = request.EntryNames is { Count: > 0 } names
                ? names.Select(n => map.TryGetValue(n, out var e) ? e : null).OfType<AifsEntry>()
                : parsed;

            // Group by volume so each volume file is opened once
            foreach (var group in targets.GroupBy(e => e.VolumePath, StringComparer.OrdinalIgnoreCase))
            {
                using var vfs = File.OpenRead(group.Key);
                foreach (var item in group)
                {
                    try
                    {
                        vfs.Position = item.Offset;
                        var buf = new byte[item.Size];
                        vfs.ReadExactly(buf);
                        var dest = Path.Combine(fullOutputDir, item.Name.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        File.WriteAllBytes(dest, buf);
                        extracted++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        if (errors.Count < 30) errors.Add($"{item.Name}: {ex.Message}");
                    }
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

    private static byte[] ReadSlice(AifsEntry item)
    {
        using var fs = File.OpenRead(item.VolumePath);
        fs.Position = item.Offset;
        var buf = new byte[item.Size];
        fs.ReadExactly(buf);
        return buf;
    }
}
