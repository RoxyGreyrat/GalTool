using System.Text;
using System.Text.RegularExpressions;
using GalTool.Core.Models;

namespace GalTool.Core.Services.Metadata;

public sealed class LocalHints
{
    public List<string> Titles { get; } = [];
    public string? Company { get; internal set; }
    public string? AppId { get; internal set; }
    public List<string> FileNames { get; } = [];
    public List<string> Sources { get; } = [];
}

public static class TitleSimilarity
{
    static TitleSimilarity() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    private const RegexOptions Ignore = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly HashSet<string> Generic = new((
        "game gameexe game_exe gamemain gamemain2022 start startup starter launch launcher play player main app application program " +
        "setup install installer engine system data boot run test sample demo trial config configure setting settings tool update " +
        "siglusengine siglus bgi avg32 reallive realliveengine nscript cs2 cs2_ artemis kirikiri krkr onscripter shin exe " +
        "游戏 启动 开始 汉化版 中文版 运行 主程序").Split(' '), StringComparer.OrdinalIgnoreCase);

    public static string FoldChars(string s) => Regex.Replace(s, "[×✕✖╳]", "x");

    public static int Levenshtein(string a, string b)
    {
        if (a.Length < b.Length) return Levenshtein(b, a);
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[^1];
    }

    public static double SimilarityOf(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return 0;
        var x = FoldChars(a.Trim().ToLowerInvariant());
        var y = FoldChars(b.Trim().ToLowerInvariant());
        if (x == y) return 1;
        double longer = Math.Max(x.Length, y.Length);
        if (Math.Min(x.Length, y.Length) >= longer * .9 && (x.Contains(y) || y.Contains(x))) return .85;
        return 1 - Levenshtein(x, y) / longer;
    }

    public static T? PickBest<T>(string query, IEnumerable<T> items, Func<T, string> keyOf, double threshold = .4)
        where T : class => items.Select(item => (item, score: SimilarityOf(query, keyOf(item))))
            .Where(pair => pair.score >= threshold).OrderByDescending(pair => pair.score).Select(pair => pair.item).FirstOrDefault();

    public static bool IsJunkCandidateName(string name) => string.IsNullOrWhiteSpace(name) ||
        Regex.IsMatch(name.Trim(), @"\.(exe|bat|cmd|com|lnk|url|vbs|ps1|js|mjs|jar|msi|dll|ini|txt|nfo|md|zip|rar|7z|iso|mdf|bin|dat|log|tmp)$|" +
            @"版本切换|语言切换|汉化|安装|卸载|启动器|启动菜单|开始游戏|设置|自述|说明|破解|补丁|免安装|解压|config|setup|install|uninst|launcher|uninstall|patcher|crack|keygen|readme|changelog|locale\s*emu|switch", Ignore);

    public static List<string> FilterCandidateNames(IEnumerable<string?> input) => input.OfType<string>()
        .Select(s => s.Trim()).Where(s => s.Length >= 2).Distinct().Where((s, i) => i == 0 || !IsJunkCandidateName(s)).ToList();
    public static string StripFileExtension(string name) => Regex.Replace(name, @"\.[a-z0-9]{2,4}$", "", Ignore).Trim();
    public static bool LooksLikeCodeName(string name) => Regex.IsMatch(name.Trim(), "^[a-z0-9]{1,6}$", Ignore);

    public static bool IsSearchableName(string name)
    {
        var bare = Regex.Replace(name.Trim(), @"\.(exe|bat|cmd)$", "", Ignore);
        return bare.Length >= 2 && !Generic.Contains(bare) &&
            !Regex.IsMatch(bare, "^(siglusengine|bg i|bgi|avg32|reallivedata|cs2|nscript)", Ignore);
    }

    public static List<string> SearchableNames(IEnumerable<string> names)
    {
        var all = names.ToList();
        var usable = all.Where(IsSearchableName).ToList();
        return usable.Count > 0 ? usable : all;
    }

    public static string NormalizeCharName(string name) =>
        Regex.Replace(name.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), @"[\s·・-]", "");

    public static bool IsPlaceholderCv(string? cv) => string.IsNullOrWhiteSpace(cv) ||
        Regex.IsMatch(cv.Trim(), "^(没有人|無人|无人|无|無|没有|なし|無し|无配音|未配音|未定|不明|none|null|n/a|－|-{1,2}|—{1,2})$", Ignore);

    public static void ApplyManualCv(GameItem game)
    {
        foreach (var c in game.Characters)
            if (game.ManualCvMap.TryGetValue(NormalizeCharName(c.Name), out var value))
            {
                c.Cv = value;
                c.CvSource = "manual";
            }
    }

    private static string Decode(byte[] bytes)
    {
        string? shiftJis = null;
        foreach (int code in new[] { 65001, 932, 51932 })
        {
            try
            {
                var decoded = Encoding.GetEncoding(code, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                    .GetString(bytes).TrimStart('\uFEFF');
                // Some EUC-JP byte pairs are also legal pairs of half-width kana in CP932.
                if (code == 932 && Regex.IsMatch(decoded, @"[\uFF61-\uFF9F]{2,}"))
                    shiftJis = decoded;
                else return decoded;
            }
            catch (DecoderFallbackException) { }
        }
        return shiftJis ?? Encoding.UTF8.GetString(bytes);
    }

    public static LocalHints ReadLocalHints(string folderPath)
    {
        var hints = new LocalHints();
        if (!Directory.Exists(folderPath)) return hints;
        FileInfo[] files;
        try { files = new DirectoryInfo(folderPath).GetFiles(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return hints; }
        hints.FileNames.AddRange(files.Take(30).Select(f => f.Name));
        static bool Patch(string s) => Regex.IsMatch(s, @"汉化|漢化|汉譯|漢訳|破解|补丁|補丁|翻译|翻譯|patch|_chs|_cht|_cn\b|gemini|chatgpt|gpt-|claude|deepseek", Ignore);
        static bool Plausible(string s) => s.Length is >= 2 and <= 80 && !Patch(s) && IsSearchableName(s) &&
            !Regex.IsMatch(s, @"[\\/""<>|*?]|\.(exe|dll|bat|cmd|ini|cfg|log|txt|noa|xp3|bin)$|^(desktop|documents|downloads?|program ?files( \(x86\))?|programdata|users?|start ?menu|my ?games|games?|ゲーム|applications?)$", Ignore) &&
            !(Regex.IsMatch(s, @"^[\x20-\x7e]{1,14}$") && !Regex.IsMatch(s, @"[A-Z\s]"));

        void Add(string title, string source)
        {
            if (title.Length is < 2 or > 160 || Patch(title) || !IsSearchableName(title) || hints.Titles.Contains(title)) return;
            hints.Titles.Add(title);
            hints.Sources.Add(source);
        }

        var cfgs = files.Where(f => Regex.IsMatch(f.Extension, @"^\.(cfg|ini)$", Ignore)).OrderBy(f => Patch(f.Name)).Take(6);
        var texts = files.Where(f => Regex.IsMatch(f.Extension, @"^\.(txt|log|xml|nfo|md|json)$", Ignore))
            .OrderByDescending(f => f.Name.Equals("uninst.log", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase)).Take(8);
        foreach (var file in files.Where(f => f.Name.Equals("steam_appid.txt", StringComparison.OrdinalIgnoreCase)).Concat(cfgs).Concat(texts).Distinct())
        {
            try
            {
                bool cfg = Regex.IsMatch(file.Extension, @"^\.(cfg|ini)$", Ignore);
                if (file.Length > (cfg ? 256 : 64) * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var text = Decode(File.ReadAllBytes(file.FullName));
                if (file.Name.Equals("steam_appid.txt", StringComparison.OrdinalIgnoreCase))
                {
                    if (Regex.Match(text, @"\d{3,10}") is { Success: true } id)
                    {
                        hints.AppId = id.Value;
                        hints.Sources.Add(file.Name);
                    }
                    continue;
                }
                if (cfg)
                {
                    string Value(string key) => Regex.Match(text, @"(?m)^[ \t]*" + key + @"[ \t]*=[ \t]*(.+)$", Ignore).Groups[1].Value.Trim().Trim('"');
                    Add(Value("Title"), file.Name + ":Title");
                    var company = Value("Company");
                    if (hints.Company == null && company.Length >= 2 && !Patch(company))
                    {
                        hints.Company = company;
                        hints.Sources.Add(file.Name + ":Company");
                    }
                    continue;
                }
                var dirs = Regex.Matches(text, @"<directory\b[^>]*\bpath\s*=\s*""([^""]+)""[^>]*>", Ignore);
                var dir = dirs.FirstOrDefault(m => Regex.IsMatch(text.AsSpan(m.Index + m.Length), @"^\s*<file\b", Ignore)) ?? dirs.FirstOrDefault();
                if (dir != null)
                {
                    var parts = dir.Groups[1].Value.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length > 0 && Plausible(parts[^1])) Add(parts[^1], file.Name + ":安装目录");
                    if (parts.Length > 1 && !parts[^2].EndsWith(':') && Plausible(parts[^2])) hints.Company ??= parts[^2];
                }
                var title = Regex.Match(text, @"(?:タイトル|作品名|ゲーム名|ProductName|AppName|Title)\s*[:=]\s*(.{2,80})", Ignore).Groups[1].Value.Trim();
                if (Plausible(title)) Add(title, file.Name + ":标题行");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return hints;
    }
}
