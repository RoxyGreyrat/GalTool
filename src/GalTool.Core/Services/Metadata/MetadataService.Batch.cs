using System.Diagnostics;
using System.Text.Json;
using GalTool.Core.Models;
using static GalTool.Core.Services.Metadata.MetadataJson;

namespace GalTool.Core.Services.Metadata;

public sealed partial class MetadataService
{
    private readonly object _batchLock = new();
    private BatchScrapeStatus _status = new();
    private CancellationTokenSource? _cancellation;
    private Task _batch = Task.CompletedTask;

    public BatchScrapeStatus StartBatchScrape(bool onlyMissing = true, string[]? gameIds = null)
    {
        lock (_batchLock)
        {
            if (_status.Running) return _status;
            var ids = gameIds?.ToHashSet(StringComparer.Ordinal);
            var games = db.GetAllGames().Where(g => ids?.Contains(g.Id) ?? (!onlyMissing ||
                (string.IsNullOrWhiteSpace(g.VndbId) && string.IsNullOrWhiteSpace(g.BangumiId) && string.IsNullOrWhiteSpace(g.MetadataSource)) ||
                !File.Exists(g.CoverPath) || string.IsNullOrWhiteSpace(g.Description))).Select(g => (g.Id, g.Title)).ToList();
            _status = new() { Running = true, Total = games.Count, StartedAt = DateTimeOffset.UtcNow };
            _cancellation?.Dispose();
            _cancellation = new();
            var token = _cancellation.Token;
            _batch = Task.Run(() => RunBatch(games, token));
            return _status;
        }
    }

    public BatchScrapeStatus GetBatchScrapeStatus()
    {
        lock (_batchLock) return _status;
    }

    public BatchScrapeStatus CancelBatchScrape()
    {
        lock (_batchLock)
        {
            _cancellation?.Cancel();
            return _status;
        }
    }

    private async Task RunBatch(List<(string Id, string Title)> games, CancellationToken ct)
    {
        try
        {
            for (int i = 0; i < games.Count; i++)
            {
                if (i > 0) await Task.Delay(1000, ct);
                ct.ThrowIfCancellationRequested();
                var (id, title) = games[i];
                lock (_batchLock) _status = _status with { CurrentGameId = id, CurrentGameTitle = title };
                string? error;
                try
                {
                    var response = await ScrapeGameAsync(id, ct: ct);
                    error = response.Ok ? null : response.Error ?? "刮削失败";
                }
                catch (Exception e) when (!ct.IsCancellationRequested) { error = Failure(e); }
                lock (_batchLock)
                {
                    _status = _status with
                    {
                        Completed = i + 1,
                        Succeeded = _status.Succeeded + (error == null ? 1 : 0),
                        Failed = _status.Failed + (error == null ? 0 : 1),
                        Errors = error == null ? _status.Errors : [.. _status.Errors, $"{title}: {error}"]
                    };
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            lock (_batchLock)
                _status = _status with { Running = false, CurrentGameId = null, CurrentGameTitle = null, FinishedAt = DateTimeOffset.UtcNow };
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancelBatchScrape();
        await _batch;
        _cancellation?.Dispose();
    }

    public async Task<NetworkTestResult> TestNetworkAsync(string? proxyUrl, string? bangumiToken, CancellationToken ct = default)
    {
        var settings = db.GetSettings();
        var proxy = (proxyUrl ?? settings.ProxyUrl ?? "").Trim();
        http.BeginOperation(proxy);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        async Task<NetworkTestEndpointResult> Test(string name, Func<CancellationToken, Task<JsonElement>> call,
            Func<JsonElement, bool> verify)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                var ok = verify(await call(timeout.Token));
                return new(name, ok, clock.ElapsedMilliseconds, ok ? "OK" : "响应无效");
            }
            catch (Exception e) when (IsRequestFailure(e, ct))
            {
                return new(name, false, clock.ElapsedMilliseconds, Failure(e));
            }
        }
        var tests = new List<Task<NetworkTestEndpointResult>>
        {
            Test("VNDB", t => http.JsonAsync("https://api.vndb.org/kana/stats", t), j => j.ValueKind == JsonValueKind.Object),
            Test("Bangumi", t => http.JsonAsync("https://api.bgm.tv/v0/subjects/108555", t,
                bearer: bangumiToken ?? settings.BangumiToken), j => j.Text("id") == "108555")
        };
        if (YmgalClient.Configured)
            tests.Add(Test("YMGal", ymgal.RequestTokenAsync, j => j.Text("access_token") != null));
        var endpoints = await Task.WhenAll(tests);
        return new(endpoints.All(r => r.Ok), proxy.Length > 0, http.ProxyUsed, endpoints);
    }
}
