using System.ComponentModel;
using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;
using GalTool.Core.Data;
using GalTool.Core.Models;

namespace GalTool.Core.Services;

public sealed class GameLauncher(GalToolDb db, ProcessTreeTracker tracker)
{
    private readonly object _gate = new();

    public LaunchResponse Launch(GameItem game)
    {
        lock (_gate)
        {
            if (tracker.IsRunning(game.Id)) return new(false, 0, "Game is already running.");
            if (!File.Exists(game.ExePath)) return new(false, 0, "Game executable not found.");
            var settings = db.GetSettings();
            try
            {
                var exe = Path.GetFullPath(game.ExePath);
                var start = new ProcessStartInfo
                {
                    FileName = exe, Arguments = game.LaunchArgs,
                    WorkingDirectory = Path.GetDirectoryName(exe)!
                };
                switch (game.LaunchMode)
                {
                    case "direct":
                        start.UseShellExecute = exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "locale_remulator":
                        if (!File.Exists(settings.LocaleRemulatorPath))
                            return new(false, 0, "Configure the path to LRProc.exe in settings.");
                        start.FileName = Path.GetFullPath(settings.LocaleRemulatorPath);
                        start.Arguments = $"{JapaneseProfile(start.FileName)} \"{exe}\" {game.LaunchArgs}".TrimEnd();
                        break;
                    case "locale_emulator":
                        if (!File.Exists(settings.LocaleEmulatorPath))
                            return new(false, 0, "Configure the path to LEProc.exe in settings.");
                        start.FileName = Path.GetFullPath(settings.LocaleEmulatorPath);
                        start.Arguments = $"\"{exe}\" {game.LaunchArgs}".TrimEnd();
                        break;
                    default:
                        return new(false, 0, "Unknown launch mode.");
                }

                if (game.RunMagpie) StartHelper(settings.MagpiePath);
                if (game.RunTranslator) StartHelper(settings.TranslatorPath);
                using var process = Process.Start(start);
                if (process is null) return new(false, 0, "Could not start the game.");
                tracker.TrackLaunch(game.Id, process.Id);
                db.AddPlaytime(game.Id, 0, true);
                return new(true, process.Id, null);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException
                or UnauthorizedAccessException or ArgumentException or XmlException)
            {
                return new(false, 0, ex.Message);
            }
        }
    }

    private static string JapaneseProfile(string launcher)
    {
        var path = Path.Combine(Path.GetDirectoryName(launcher)!, "LRConfig.xml");
        if (File.Exists(path))
        {
            var profile = XDocument.Load(path).Descendants("Profile")
                .Where(p => (string?)p.Element("Location") == "ja-JP" || (string?)p.Element("CodePage") == "932")
                .OrderBy(p => string.Equals((string?)p.Element("RunAsAdmin"), "true", StringComparison.OrdinalIgnoreCase))
                .Select(p => (string?)p.Attribute("Guid"))
                .FirstOrDefault(id => Guid.TryParseExact(id, "D", out _));
            if (profile is not null) return profile;
        }
        throw new InvalidOperationException("Use LREditor to create a Japanese profile in LRConfig.xml.");
    }

    private static void StartHelper(string path)
    {
        if (!File.Exists(path)) return;
        var existing = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        if (existing.Length > 0)
        {
            foreach (var process in existing) process.Dispose();
            return;
        }

        var fullPath = Path.GetFullPath(path);
        using var helper = Process.Start(new ProcessStartInfo(fullPath)
        {
            WorkingDirectory = Path.GetDirectoryName(fullPath)!
        });
    }
}
