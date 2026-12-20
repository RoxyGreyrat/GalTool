using System;
using System.IO;
using System.Linq;
using System.Text;
using GameRes;

namespace GalTool.UnpackWorker;

internal static class EntryMedia
{
    // Archive names may contain characters rejected by .NET Framework's Path methods.
    public static string Extension(Entry entry)
    {
        var name = entry.Name;
        var dot = name.LastIndexOf('.');
        return dot <= Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) ? "" : name.Substring(dot).ToLowerInvariant();
    }

    public static string Kind(Entry entry) => KindFromMeta(Extension(entry), entry.Type);

    public static string KindFromMeta(string ext, string? entryType)
    {
        if (ext is ".pimg" or ".psb") return "psb";
        if (entryType == "image" || ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".tlg"
            or ".g00" or ".hg3" or ".hg2" or ".pna" or ".gyu" or ".tga" or ".dds" or ".gif" or ".psd" or ".bpg"
            or ".mos" or ".prt" or ".wip" or ".msk") return "image";
        if (entryType == "audio" || ext is ".ogg" or ".wav" or ".mp3" or ".opus" or ".flac" or ".m4a"
            or ".wma" or ".adx" or ".at3" or ".koe" or ".nwa" or ".owp") return "audio";
        if (entryType == "script" || ext is ".ks" or ".tjs" or ".txt" or ".json" or ".xml" or ".ini"
            or ".csv" or ".scn" or ".rpy" or ".lua" or ".ast" or ".asd" or ".cfg" or ".log" or ".tsv"
            or ".yaml" or ".yml" or ".asb" or ".macro" or ".sli") return "text";
        return ext is ".mp4" or ".webm" or ".mpg" or ".mpeg" or ".wmv" or ".avi" or ".ogv" or ".omv"
            or ".mkv" ? "video" : "other";
    }

    public static bool SniffMagic(byte[] b, out string kind, out string ext)
    {
        kind = "other";
        ext = "";
        if (b.Length < 2) return false;

        // PSB / PIMG (KirikiriZ / E-mote / Yuzusoft)
        if (b.Length >= 4 && ((b[0] == 'P' && b[1] == 'S' && b[2] == 'B' && b[3] == 0)
            || (b[0] == 'm' && b[1] == 'd' && b[2] == 'f' && b[3] == 0)))
        {
            kind = "psb";
            ext = ".pimg";
            return true;
        }

        // Images
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47
            && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
        {
            kind = "image"; ext = ".png"; return true;
        }
        if (b.Length >= 4 && b[0] == 'T' && b[1] == 'L' && b[2] == 'G' && (b[3] == '0' || b[3] == '5' || b[3] == '6'))
        {
            kind = "image"; ext = ".tlg"; return true;
        }
        if (b.Length >= 4 && b[0] == 'G' && b[1] == 'Y' && b[2] == 'U' && b[3] == 0x1A)
        {
            kind = "image"; ext = ".gyu"; return true;
        }
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            kind = "image"; ext = ".jpg"; return true;
        }
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
            && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
        {
            kind = "image"; ext = ".webp"; return true;
        }
        if (b.Length >= 4 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8')
        {
            kind = "image"; ext = ".gif"; return true;
        }
        if (b.Length >= 4 && b[0] == '8' && b[1] == 'B' && b[2] == 'P' && b[3] == 'S')
        {
            kind = "image"; ext = ".psd"; return true;
        }
        if (b.Length >= 4 && b[0] == 'D' && b[1] == 'D' && b[2] == 'S' && b[3] == ' ')
        {
            kind = "image"; ext = ".dds"; return true;
        }
        if (b.Length >= 14 && b[0] == 'B' && b[1] == 'M' && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0)
        {
            kind = "image"; ext = ".bmp"; return true;
        }

        // Audio
        if (b.Length >= 4 && b[0] == 'O' && b[1] == 'g' && b[2] == 'g' && b[3] == 'S')
        {
            kind = "audio"; ext = ".ogg"; return true;
        }
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
            && b[8] == 'W' && b[9] == 'A' && b[10] == 'V' && b[11] == 'E')
        {
            kind = "audio"; ext = ".wav"; return true;
        }
        if (b.Length >= 4 && b[0] == 'f' && b[1] == 'L' && b[2] == 'a' && b[3] == 'C')
        {
            kind = "audio"; ext = ".flac"; return true;
        }
        if (b.Length >= 3 && b[0] == 'I' && b[1] == 'D' && b[2] == '3')
        {
            kind = "audio"; ext = ".mp3"; return true;
        }

        // Video
        if (b.Length >= 8 && b[0] == 0x30 && b[1] == 0x26 && b[2] == 0xB2 && b[3] == 0x75
            && b[4] == 0x8E && b[5] == 0x66 && b[6] == 0xCF && b[7] == 0x11)
        {
            kind = "video"; ext = ".wmv"; return true;
        }
        if (b.Length >= 8 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p')
        {
            kind = "video"; ext = ".mp4"; return true;
        }
        if (b.Length >= 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3)
        {
            kind = "video"; ext = ".webm"; return true;
        }

        // Text with BOM (very common in Kirikiri UTF-16 LE scripts!)
        if (b.Length >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF)))
        {
            kind = "text"; ext = ".txt"; return true;
        }
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
        {
            kind = "text"; ext = ".txt"; return true;
        }

        // Printable ASCII/UTF-8 text heuristic (e.g. #2.00 sound loop info, KAG/TJS scripts, JSON, INI)
        int checkLen = Math.Min(b.Length, 48);
        if (checkLen >= 4)
        {
            int printable = 0;
            bool hasZero = false;
            for (int i = 0; i < checkLen; i++)
            {
                byte c = b[i];
                if (c == 0) { hasZero = true; break; }
                if (c == 9 || c == 10 || c == 13 || (c >= 32 && c <= 126)) printable++;
            }
            if (!hasZero && printable * 100 >= checkLen * 88)
            {
                kind = "text"; ext = ".txt"; return true;
            }
        }
        return false;
    }

    public static (string Kind, string Ext) Detect(ArchiveSession session, Entry entry)
    {
        var ext = Extension(entry);
        var kind = KindFromMeta(ext, entry.Type);
        if (kind != "other" && ext.Length > 0) return (kind, ext);
        try
        {
            if (session.Size(entry) >= 4)
            {
                var head = Prefix(session, entry, 64);
                if (SniffMagic(head, out var sniffedKind, out var sniffedExt))
                    return (sniffedKind, ext.Length > 0 ? ext : sniffedExt);
            }
        }
        catch { /* ignore sniff errors on corrupted/encrypted index chunks */ }
        return (kind, ext);
    }

    public static void Copy(ArchiveSession session, Entry entry, string path)
    {
        if (session.Archive == null && path.Equals(session.Path, StringComparison.OrdinalIgnoreCase)) return;
        using var input = session.Read(entry);
        OutputFiles.Write(path, output => input.CopyTo(output));
    }

    private static ImageData Image(ArchiveSession session, Entry entry, string path)
    {
        ImageData image;
        if (session.Archive != null)
        {
            using var decoder = session.Archive.OpenImage(entry);
            image = decoder.Image;
        }
        else
        {
            using var input = session.OpenBinary(entry);
            image = ImageFormat.Read(input) ?? throw new InvalidDataException("无法解码图像");
        }
        OutputFiles.Write(path, output => ImageFormat.Png.Write(output, image));
        return image;
    }

    private static bool IsSiglusOwp(byte[] bytes) =>
        bytes.Length >= 4 && bytes[0] == 0x76 && bytes[1] == 0x5E && bytes[2] == 0x5E && bytes[3] == 0x6A;

    private static void DecodeSiglusOwpToOgg(ArchiveSession session, Entry entry, string path)
    {
        using var input = session.Read(entry);
        OutputFiles.Write(path, output =>
        {
            var buf = new byte[65536];
            int n;
            while ((n = input.Read(buf, 0, buf.Length)) > 0)
            {
                for (int i = 0; i < n; i++) buf[i] ^= 0x39;
                output.Write(buf, 0, n);
            }
        });
    }

    private static void Audio(ArchiveSession session, Entry entry, string path)
    {
        using var input = session.OpenBinary(entry);
        using var sound = AudioFormat.Read(input) ?? throw new InvalidDataException("无法解码音频");
        OutputFiles.Write(path, output => AudioFormat.Wav.Write(sound, output));
    }

    public static bool TryImage(ArchiveSession session, Entry entry, string target)
    {
        try { Image(session, entry, Path.ChangeExtension(target, ".png")); return true; }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return false; }
    }

    public static bool TryAudio(ArchiveSession session, Entry entry, string target, string effectiveExt)
    {
        try
        {
            if (effectiveExt == ".owp" && IsSiglusOwp(Prefix(session, entry, 4)))
            {
                DecodeSiglusOwpToOgg(session, entry, Path.ChangeExtension(target, ".ogg"));
                return true;
            }
            if (effectiveExt != ".m4a" && AudioMime(session, entry, effectiveExt) != null) return false;
            Audio(session, entry, Path.ChangeExtension(target, ".wav"));
            return true;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return false; }
    }

    public static byte[] Prefix(ArchiveSession session, Entry entry, int limit)
    {
        using var input = session.Read(entry);
        var buffer = new byte[limit];
        int total = 0;
        while (total < limit)
        {
            int n = input.Read(buffer, total, limit - total);
            if (n <= 0) break;
            total += n;
        }
        if (total == limit) return buffer;
        var trimmed = new byte[total];
        Buffer.BlockCopy(buffer, 0, trimmed, 0, total);
        return trimmed;
    }

    private static string? AudioMime(ArchiveSession session, Entry entry, string effectiveExt)
    {
        var bytes = Prefix(session, entry, 12);
        var header = Encoding.ASCII.GetString(bytes);
        bool Has(string s) => header.StartsWith(s, StringComparison.Ordinal);
        return effectiveExt switch
        {
            ".ogg" when Has("OggS") => "audio/ogg",
            ".wav" when Has("RIFF") => "audio/wav",
            ".mp3" when Has("ID3") || (bytes.Length >= 2 && bytes[0] == 255 && (bytes[1] & 0xe0) == 0xe0) => "audio/mpeg",
            ".flac" when Has("fLaC") => "audio/flac",
            ".m4a" when header.Length >= 8 && header.Substring(4, 4) == "ftyp" => "audio/mp4",
            _ => null
        };
    }

    private static bool TryReadPngOffsetChunk(ArchiveSession session, Entry entry, out int ox, out int oy)
    {
        ox = 0;
        oy = 0;
        try
        {
            var head = Prefix(session, entry, 4096);
            if (head.Length < 24 || head[0] != 0x89 || head[1] != 0x50 || head[2] != 0x4E || head[3] != 0x47)
                return false;
            int pos = 8;
            while (pos + 12 <= head.Length)
            {
                int len = (head[pos] << 24) | (head[pos + 1] << 16) | (head[pos + 2] << 8) | head[pos + 3];
                if (len < 0 || pos + 12 + len > head.Length) break;
                if (head[pos + 4] == 'o' && head[pos + 5] == 'F' && head[pos + 6] == 'F' && head[pos + 7] == 's' && len >= 9)
                {
                    if (head[pos + 16] == 0)
                    {
                        ox = (head[pos + 8] << 24) | (head[pos + 9] << 16) | (head[pos + 10] << 8) | head[pos + 11];
                        oy = (head[pos + 12] << 24) | (head[pos + 13] << 16) | (head[pos + 14] << 8) | head[pos + 15];
                        return ox != 0 || oy != 0;
                    }
                    return false;
                }
                if (head[pos + 4] == 'I' && head[pos + 5] == 'D' && head[pos + 6] == 'A' && head[pos + 7] == 'T')
                    break;
                pos += 12 + len;
            }
        }
        catch { }
        return false;
    }

    private static (int X, int Y) ResolveImageOffset(ArchiveSession session, Entry entry, int nativeX, int nativeY, string ext)
    {
        if (nativeX != 0 || nativeY != 0) return (nativeX, nativeY);
        if (session.TryGetExternalOffset(entry, out var lx, out var ly)) return (lx, ly);
        if (ext == ".png" && TryReadPngOffsetChunk(session, entry, out var px, out var py)) return (px, py);
        return (0, 0);
    }

    public static object Preview(ArchiveSession session, Entry entry, string stem, PsbDecompiler psb)
    {
        var entryName = entry.Name;
        var size = session.Size(entry);
        var (kind, ext) = Detect(session, entry);

        if (kind == "psb")
        {
            var rawExt = ext is ".psb" or ".pimg" ? ext : ".pimg";
            var raw = stem + rawExt;
            Copy(session, entry, raw);
            return new { ok = true, entryName, kind = "psb", psb = psb.Preview(raw) };
        }

        if (kind == "image")
        {
            var rawMime = ext switch
            {
                ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp", ".gif" => "image/gif", _ => null
            };
            // Fast path for native browser-ready PNG/JPG/WebP/GIF when GARbro conversion isn't needed
            try
            {
                var image = Image(session, entry, stem + ".png");
                var (ox, oy) = ResolveImageOffset(session, entry, image.OffsetX, image.OffsetY, ext);
                return new
                {
                    ok = true, entryName, kind, mimeType = "image/png", filePath = stem + ".png",
                    width = image.Width, height = image.Height, bpp = image.BPP,
                    offsetX = ox, offsetY = oy,
                    formatTag = string.IsNullOrEmpty(entry.Type) ? ext.TrimStart('.').ToUpperInvariant() : entry.Type
                };
            }
            catch (Exception) when (rawMime != null)
            {
                Copy(session, entry, stem + ext);
                var (ox, oy) = ResolveImageOffset(session, entry, 0, 0, ext);
                return new
                {
                    ok = true, entryName, kind, mimeType = rawMime, filePath = stem + ext,
                    offsetX = ox, offsetY = oy,
                    formatTag = ext.TrimStart('.').ToUpperInvariant()
                };
            }
        }

        if (kind == "audio")
        {
            if (ext == ".owp" && IsSiglusOwp(Prefix(session, entry, 4)))
            {
                DecodeSiglusOwpToOgg(session, entry, stem + ".ogg");
                return new { ok = true, entryName, kind, mimeType = "audio/ogg", filePath = stem + ".ogg" };
            }
            var mimeType = AudioMime(session, entry, ext);
            if (mimeType == null)
            {
                Audio(session, entry, stem + ".wav");
                return new { ok = true, entryName, kind, mimeType = "audio/wav", filePath = stem + ".wav" };
            }
            Copy(session, entry, stem + ext);
            return new { ok = true, entryName, kind, mimeType, filePath = stem + ext };
        }

        if (kind == "text")
        {
            const int limit = 512 * 1024;
            var bytes = Prefix(session, entry, limit);
            var text = Decode(bytes, bytes.Length == limit, out var encoding);
            return new { ok = true, entryName, kind, encoding, text, size };
        }

        // Proprietary format fallback via GARbro's 461 image / 91 audio decoders even without filename extensions
        if (kind == "other" && size > 0 && size <= 64 * 1024 * 1024)
        {
            try
            {
                var image = Image(session, entry, stem + ".png");
                return new
                {
                    ok = true, entryName, kind = "image", mimeType = "image/png", filePath = stem + ".png",
                    width = image.Width, height = image.Height, bpp = image.BPP, formatTag = "GARbro"
                };
            }
            catch { /* not a GARbro image */ }

            try
            {
                Audio(session, entry, stem + ".wav");
                return new { ok = true, entryName, kind = "audio", mimeType = "audio/wav", filePath = stem + ".wav" };
            }
            catch { /* not a GARbro audio */ }
        }

        var hex = BitConverter.ToString(Prefix(session, entry, 512)).Replace('-', ' ');
        return new { ok = true, entryName, kind = "binary", hexPreview = hex, size };
    }

    private static string Decode(byte[] bytes, bool truncated, out string encoding)
    {
        foreach (var bom in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var marker = bom.GetPreamble();
            if (bytes.Length < marker.Length || !bytes.Take(marker.Length).SequenceEqual(marker)) continue;
            encoding = bom.WebName;
            return bom.GetString(bytes, marker.Length, bytes.Length - marker.Length);
        }
        foreach (var candidate in new[] { new UTF8Encoding(false, true),
            Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            Encoding.GetEncoding(936) })
        {
            try
            {
                encoding = candidate.WebName;
                return candidate.GetString(bytes, 0, truncated ? Math.Max(0, bytes.Length - 3) : bytes.Length);
            }
            catch (DecoderFallbackException) { }
        }
        encoding = "utf-8";
        return Encoding.UTF8.GetString(bytes);
    }
}
