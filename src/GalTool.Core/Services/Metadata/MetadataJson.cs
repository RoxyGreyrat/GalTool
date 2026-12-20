using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GalTool.Core.Services.Metadata;

internal static class MetadataJson
{
    internal static JsonElement Field(this JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var result) ? result : default;

    internal static IEnumerable<JsonElement> Items(this JsonElement e) =>
        e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];

    internal static IEnumerable<JsonElement> Rows(this JsonElement e, string key) => e.Field(key).Items();

    internal static string? Text(this JsonElement e, params string[] keys)
    {
        foreach (var key in keys)
        {
            var v = e.Field(key);
            if (v.ValueKind is JsonValueKind.String or JsonValueKind.Number && v.ToString().Trim() is { Length: > 0 } s)
                return s;
        }
        return null;
    }

    internal static double? Number(this JsonElement e, string key) =>
        double.TryParse(e.Text(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

    internal static int? Int(this JsonElement e, string key) => int.TryParse(e.Text(key), out int v) ? v : null;
    internal static List<string> Strings(this JsonElement e, string key) =>
        e.Rows(key).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.ToString().Trim()).Where(x => x.Length > 0).ToList();

    internal static string NumericId(string id) => Regex.IsMatch(id, @"\A[0-9]{1,10}\z")
        ? id : throw new ArgumentException("Invalid source ID.");

    internal static bool IsRequestFailure(Exception e, CancellationToken ct) => !ct.IsCancellationRequested &&
        e is HttpRequestException or IOException or JsonException or OperationCanceledException or InvalidDataException or FormatException or ArgumentException;
}
