using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameRes;

namespace GalTool.UnpackWorker;

internal sealed class SchemeResolver : IDisposable
{
    private readonly FormatCatalog _catalog;
    private readonly Dictionary<ArchiveFormat, Dictionary<string, object>> _schemes = new();
    private readonly List<(string Tag, string Name)> _items = new();
    private string? _active;

    public int Count => _items.Count;
    public Dictionary<string, object> GetKeysFor(ArchiveFormat format) =>
        _schemes.TryGetValue(format, out var keys) ? keys : ReadKeys(format);
    public string? RequestedFormatTag { get; private set; }
    public string? RequestedNotice { get; private set; }
    public List<string> AvailableSchemes { get; private set; } = new();
    public bool SchemeRequiredButMissing => RequestedFormatTag != null;
    public string? SchemeUsed { get; private set; }

    public SchemeResolver(FormatCatalog catalog)
    {
        _catalog = catalog;
        foreach (var format in catalog.ArcFormats)
        {
            try
            {
                var keys = ReadKeys(format);
                if (keys.Count == 0) continue;
                _schemes.Add(format, keys);
                _items.AddRange(keys.Keys.Select(name => (format.Tag, name)));
            }
            catch (Exception ex) { Console.Error.WriteLine($"{format.Tag}: {ex.Message}"); }
        }
        _catalog.ParametersRequest += OnParameters;
    }

    private static Dictionary<string, object> ReadKeys(ArchiveFormat format)
    {
        var keys = new Dictionary<string, object>(StringComparer.Ordinal);
        var scheme = format.Scheme;
        if (scheme == null) return keys;
        var type = scheme.GetType();
        foreach (var member in new[] { "KnownSchemes", "KnownKeys" })
        {
            var value = type.GetProperty(member)?.GetValue(scheme) ?? type.GetField(member)?.GetValue(scheme);
            if (value is not IDictionary map) continue;
            foreach (DictionaryEntry pair in map)
                if (pair.Key is string name && !string.IsNullOrWhiteSpace(name))
                    keys[name] = pair.Value;
        }
        return keys;
    }

    public object List(string? tag, string? query)
    {
        var items = _items.Where(i => string.IsNullOrWhiteSpace(tag) ||
            string.Equals(i.Tag, tag, StringComparison.OrdinalIgnoreCase));
        items = string.IsNullOrWhiteSpace(query) ? items.Take(300)
            : items.Where(i => i.Name.IndexOf(query!, StringComparison.OrdinalIgnoreCase) >= 0);
        return new { schemes = items.Select(i => new { formatTag = i.Tag, name = i.Name }).ToArray() };
    }

    public void Begin(string? scheme)
    {
        _active = scheme;
        RequestedFormatTag = RequestedNotice = SchemeUsed = null;
        AvailableSchemes = new();
    }

    public void RestoreRequired(string? tag, string? notice, List<string> schemes)
    {
        _active = null;
        SchemeUsed = null;
        RequestedFormatTag = tag;
        RequestedNotice = notice;
        AvailableSchemes = schemes;
    }

    private void OnParameters(object sender, ParametersRequestEventArgs e)
    {
        e.InputResult = false;
        if (sender is not ArchiveFormat format) return;
        if (!_schemes.TryGetValue(format, out var keys)) keys = ReadKeys(format);
        if (!string.IsNullOrWhiteSpace(_active))
        {
            var match = keys.ContainsKey(_active!) ? _active : keys.Keys.FirstOrDefault(k =>
                k.Equals(_active, StringComparison.OrdinalIgnoreCase));
            if (match != null && BuildOptions(format, keys[match]) is { } options)
            {
                e.Options = options;
                e.InputResult = true;
                SchemeUsed = match;
                return;
            }
        }
        RequestedFormatTag = format.Tag;
        RequestedNotice = e.Notice;
        AvailableSchemes = keys.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static ResourceOptions? BuildOptions(ArchiveFormat format, object value)
    {
        ResourceOptions? options = null;
        try { options = format.GetDefaultOptions(); }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        var type = format.GetType();
        var fallback = type.Assembly.GetType(type.FullName.Replace("Opener", "Options"));
        if (options == null && fallback != null && typeof(ResourceOptions).IsAssignableFrom(fallback))
            options = (ResourceOptions?)Activator.CreateInstance(fallback);
        if (options == null) return null;
        foreach (var name in new[] { "Scheme", "Encryption", "Key" })
        {
            var property = options.GetType().GetProperty(name);
            if (property?.CanWrite == true && property.PropertyType.IsInstanceOfType(value))
            {
                property.SetValue(options, value);
                return options;
            }
            var field = options.GetType().GetField(name);
            if (field != null && !field.IsInitOnly && field.FieldType.IsInstanceOfType(value))
            {
                field.SetValue(options, value);
                return options;
            }
        }
        return null;
    }

    public void Dispose() => _catalog.ParametersRequest -= OnParameters;
}
