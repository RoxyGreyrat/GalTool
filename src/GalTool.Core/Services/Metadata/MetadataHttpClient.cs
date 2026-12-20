using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GalTool.Core.Data;

namespace GalTool.Core.Services.Metadata;

public sealed class MetadataHttpClient(GalToolDb db) : IDisposable
{
    // Child tasks inherit the same operation. Assigning a bare AsyncLocal after await
    // would only update the child's copy, so also record the flag on the shared operation.
    private sealed class Operation(string? proxy)
    {
        public string? Proxy { get; } = proxy;
        public volatile bool FellBack;
        public volatile bool UsedProxy;
    }
    private readonly AsyncLocal<Operation?> _operation = new();
    private readonly AsyncLocal<bool> _fallback = new();
    public bool ProxyFallback => _fallback.Value || _operation.Value?.FellBack == true;
    internal bool ProxyUsed => _operation.Value?.UsedProxy == true;
    internal void BeginOperation(string? proxy = null)
    {
        _operation.Value = new(proxy);
        _fallback.Value = false;
    }

    private sealed class HostGate(int interval)
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private long _next;
        public async Task WaitAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            try
            {
                while (_next > Environment.TickCount64)
                    await Task.Delay((int)Math.Max(1, _next - Environment.TickCount64), ct);
                _next = Environment.TickCount64 + interval;
            }
            finally { _gate.Release(); }
        }
    }

    private readonly Dictionary<string, HostGate> _limits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["api.vndb.org"] = new(905), ["api.bgm.tv"] = new(505),
        ["www.ymgal.games"] = new(200), ["api.cngal.org"] = new(200)
    };
    private readonly HostGate _images = new(50);
    private readonly HttpClient _direct = CreateClient(null);
    private readonly object _sync = new();
    private string _proxyUrl = "";
    private HttpClient? _proxy;

    private static HttpClient CreateClient(string? proxy)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = proxy != null,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(proxy == null ? 6 : 4)
        };
        if (proxy != null)
        {
            if (!Uri.TryCreate(proxy, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("http" or "https" or "socks5" or "socks4" or "socks4a") || uri.Host.Length == 0)
                throw new ArgumentException("Invalid proxy URL.");
            var webProxy = new WebProxy(uri);
            if (uri.UserInfo.Length > 0)
            {
                var parts = uri.UserInfo.Split(':', 2);
                webProxy.Credentials = new NetworkCredential(Uri.UnescapeDataString(parts[0]),
                    parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "");
            }
            handler.Proxy = webProxy;
        }
        else
        {
            // Connect only to the addresses we validated, even if the DNS answer changes.
            handler.ConnectCallback = async (context, ct) =>
            {
                var addresses = await PublicAddresses(context.DnsEndPoint.Host, ct);
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            };
        }
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(proxy == null ? 15 : 7), MaxResponseContentBufferSize = 20 * 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GalTool/0.2 (Windows; desktop game library)");
        return client;
    }

    private HttpClient GetClient(string url)
    {
        lock (_sync)
        {
            if (url != _proxyUrl)
            {
                var next = url.Length == 0 ? null : CreateClient(url);
                _proxy?.Dispose();
                _proxy = next;
                _proxyUrl = url;
            }
            return _proxy ?? _direct;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri uri, Func<HttpRequestMessage> create, CancellationToken ct)
    {
        var op = _operation.Value;
        var proxy = (op?.Proxy ?? db.GetSettings().ProxyUrl ?? "").Trim();
        var gate = _limits.GetValueOrDefault(uri.IdnHost, _images);
        using var testClient = op?.Proxy != null && proxy.Length != 0 ? CreateClient(proxy) : null;
        var client = op?.Proxy == null ? GetClient(proxy) : testClient ?? _direct;
        for (int retries = 0; ; )
        {
            await gate.WaitAsync(ct);
            using var request = create();
            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, ct);
                if (client != _direct && op != null) op.UsedProxy = true;
            }
            catch (Exception e) when (client != _direct && !ct.IsCancellationRequested &&
                e is HttpRequestException or OperationCanceledException or ObjectDisposedException or IOException)
            {
                client = _direct;
                _fallback.Value = true;
                if (op != null) op.FellBack = true;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.TooManyRequests || retries >= 2) return response;
            var retry = response.Headers.RetryAfter;
            var wait = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(2 << retries);
            if (wait.TotalSeconds > 15) return response;
            response.Dispose();
            retries++;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(800, wait.TotalMilliseconds)), ct);
        }
    }

    internal async Task<JsonElement> JsonAsync(string url, CancellationToken ct, object? body = null,
        string? bearer = null, bool version = false, Dictionary<string, string>? form = null)
    {
        var uri = new Uri(url);
        using var response = await SendAsync(uri, () =>
        {
            var request = new HttpRequestMessage(body == null && form == null ? HttpMethod.Get : HttpMethod.Post, uri);
            if (form != null) request.Content = new FormUrlEncodedContent(form);
            else if (body != null) request.Content = JsonContent.Create(body);
            request.Headers.Accept.ParseAdd("application/json");
            if (!string.IsNullOrWhiteSpace(bearer)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer.Trim());
            if (version) request.Headers.Add("version", "1");
            return request;
        }, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;
        var b = ip.GetAddressBytes();
        if (b.Length == 16)
            return (b[0] & 0xe0) == 0x20 && !ip.IsIPv6Teredo &&
                b is not [0x20, 2, ..] and not [0x20, 1, 0x0d, 0xb8, ..];
        return b[0] is not (0 or 10 or 127 or >= 224) &&
            b is not [169, 254, ..] and not [172, >= 16 and <= 31, ..] and not [192, 168, ..]
            and not [100, >= 64 and <= 127, ..] and not [192, 0, 0, ..]
            and not [192, 0, 2, ..] and not [198, 51, 100, ..] and not [203, 0, 113, ..];
    }

    private static async Task<IPAddress[]> PublicAddresses(string host, CancellationToken ct)
    {
        IPAddress[] addresses;
        try { addresses = await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException e) { throw new HttpRequestException("DNS lookup failed.", e); }
        if (addresses.Length == 0 || !addresses.All(IsPublic)) throw new ArgumentException("Private network address rejected.");
        return addresses;
    }

    private static Uri ImageUri(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.IsLoopback || uri.HostNameType == UriHostNameType.Unknown ||
            (IPAddress.TryParse(uri.IdnHost, out var ip) && !IsPublic(ip)))
            throw new ArgumentException("Invalid remote image URL.");
        return uri;
    }

    private static readonly Dictionary<string, string> Types = new()
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".webp"] = "image/webp", [".gif"] = "image/gif"
    };
    private static string Extension(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [137, 80, 78, 71, 13, 10, 26, 10, ..] => ".png",
        [255, 216, 255, ..] => ".jpg",
        [82, 73, 70, 70, _, _, _, _, 87, 69, 66, 80, ..] => ".webp",
        [71, 73, 70, 56, 55 or 57, 97, ..] => ".gif",
        _ => throw new InvalidDataException("Unsupported image format.")
    };

    public async Task<(byte[] bytes, string contentType)> DownloadImageAsync(string url, CancellationToken ct)
    {
        var uri = ImageUri(url);
        var hasProxy = !string.IsNullOrWhiteSpace(_operation.Value?.Proxy ?? db.GetSettings().ProxyUrl);
        for (int i = 0; i <= 4; i++)
        {
            if (!hasProxy) await PublicAddresses(uri.IdnHost, ct);
            using var response = await SendAsync(uri, () => new HttpRequestMessage(HttpMethod.Get, uri), ct);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
            {
                uri = ImageUri(new Uri(uri, next).AbsoluteUri);
                continue;
            }
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return (bytes, Types[Extension(bytes)]);
        }
        throw new HttpRequestException("Too many image redirects.");
    }

    internal static string PublishImage(byte[] bytes, string directory, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!key.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("Invalid image key.");
        var path = Path.Combine(Directory.CreateDirectory(directory).FullName, key + Extension(bytes));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
            return path;
        }
        finally { File.Delete(temp); }
    }

    public async Task<string> SaveCoverAsync(string url, string gameId, string dataDir, CancellationToken ct) =>
        PublishImage((await DownloadImageAsync(url, ct)).bytes, Path.Combine(dataDir, "covers"), gameId);

    public async Task<(byte[] bytes, string contentType)> GetOrCacheRemoteImageAsync(string url, string dataDir, CancellationToken ct)
    {
        ImageUri(url);
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)).AsSpan(0, 8));
        var dir = Path.Combine(dataDir, "cache", "remote_thumbs");
        foreach (var (ext, type) in Types)
        {
            var path = Path.Combine(dir, key + ext);
            if (File.Exists(path)) return (await File.ReadAllBytesAsync(path, ct), type);
        }
        var result = await DownloadImageAsync(url, ct);
        PublishImage(result.bytes, dir, key);
        return result;
    }

    public void Dispose()
    {
        _proxy?.Dispose();
        _direct.Dispose();
    }
}
