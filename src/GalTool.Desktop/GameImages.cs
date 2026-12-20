using System.Drawing.Imaging;
using GalTool.Core.Models;

namespace GalTool.Desktop;

internal sealed class GameImages(string dataDir)
{
    private readonly object _gate = new();
    private readonly string _icons = Path.Combine(dataDir, "icons");

    public IResult Get(GameItem game, HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        if (File.Exists(game.CoverPath))
        {
            string? type = Path.GetExtension(game.CoverPath).ToLowerInvariant() switch
            {
                ".jpeg" or ".jpg" => "image/jpeg",
                ".png" => "image/png",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                ".gif" => "image/gif",
                ".ico" => "image/x-icon",
                _ => null
            };
            if (type is not null) return Results.File(Path.GetFullPath(game.CoverPath), type);
        }

        if (!File.Exists(game.ExePath)) return Results.NotFound();
        lock (_gate)
        {
            var png = Path.Combine(_icons, game.Id + ".png");
            var source = png + ".source";
            var key = $"{game.ExePath}\n{File.GetLastWriteTimeUtc(game.ExePath).Ticks}";
            if (File.Exists(png) && File.Exists(source) && File.ReadAllText(source) == key)
                return Results.Bytes(File.ReadAllBytes(png), "image/png");

            try
            {
                using var icon = Icon.ExtractAssociatedIcon(game.ExePath);
                if (icon is null) return Results.NotFound();
                using var bitmap = icon.ToBitmap();
                using var buffer = new MemoryStream();
                bitmap.Save(buffer, ImageFormat.Png);
                var bytes = buffer.ToArray();
                Directory.CreateDirectory(_icons);
                File.WriteAllBytes(png, bytes);
                File.WriteAllText(source, key);
                return Results.Bytes(bytes, "image/png");
            }
            catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception
                or System.Runtime.InteropServices.ExternalException or FileNotFoundException)
            {
                return Results.NotFound();
            }
        }
    }
}
