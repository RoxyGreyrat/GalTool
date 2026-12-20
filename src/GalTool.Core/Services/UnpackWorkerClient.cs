using System.Diagnostics;
using System.Text;
using System.Text.Json;
using GalTool.Core.Data;

namespace GalTool.Core.Services;

internal sealed class UnpackWorkerClient(GalToolDb db) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<string> _diagnostics = new();
    private Process? _worker;
    private bool _disposed;

    internal static string LocateFreeMote() => Locate("FreeMote", "PsbDecompile.exe");

    private static string Locate(string tool, string executable)
    {
        var portable = Path.Combine(AppContext.BaseDirectory, "tools", tool.ToLowerInvariant());
        if (File.Exists(Path.Combine(portable, executable))) return portable;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "vendor", tool);
            if (File.Exists(Path.Combine(path, executable))) return path;
        }
        return portable;
    }

    private Process Start()
    {
        const string name = "GalTool.UnpackWorker.exe";
        var directory = Locate("GARbro", name);
        var path = Path.Combine(directory, name);
        if (!File.Exists(path)) throw new FileNotFoundException("未找到解包程序，请先构建 GalTool.UnpackWorker。", path);
        var info = new ProcessStartInfo(path)
        {
            WorkingDirectory = directory, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            ArgumentList =
            {
                "--rules-dir", Path.GetFullPath(db.GetSettings().RulesDirectory),
                "--freemote-dir", Locate("FreeMote", "PsbDecompile.exe")
            }
        };
        lock (_diagnostics) _diagnostics.Clear();
        var process = Process.Start(info) ?? throw new IOException("无法启动解包程序");
        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is not { Length: > 0 } text) return;
            lock (_diagnostics)
            {
                if (_diagnostics.Count >= 15) _diagnostics.Dequeue();
                _diagnostics.Enqueue(text[..Math.Min(1024, text.Length)]);
            }
        };
        process.BeginErrorReadLine();
        return process;
    }

    public async Task<JsonElement> CallAsync(string cmd, object? parameters = null, bool restart = false)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (restart || _worker is { HasExited: true }) Stop();
            var id = Guid.NewGuid().ToString("N");
            var line = JsonSerializer.Serialize(new { id, cmd, @params = parameters }, JsonSerializerOptions.Web);
            var timeout = cmd == "extract_entries" ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(30);
            for (var attempt = 0; ; attempt++)
            {
                var worker = _worker ??= Start();
                string? reply;
                try
                {
                    using var cts = new CancellationTokenSource(timeout);
                    await worker.StandardInput.WriteLineAsync(line.AsMemory(), cts.Token).ConfigureAwait(false);
                    await worker.StandardInput.FlushAsync(cts.Token).ConfigureAwait(false);
                    reply = await worker.StandardOutput.ReadLineAsync(cts.Token).ConfigureAwait(false);
                    if (reply == null) throw new EndOfStreamException();
                }
                catch (OperationCanceledException)
                {
                    Stop();
                    throw new IOException("解包引擎响应超时，已自动重置引擎，请重试");
                }
                catch (IOException ex)
                {
                    Stop();
                    // A partial extraction must not be repeated after a broken pipe.
                    if (attempt == 0 && cmd != "extract_entries") continue;
                    lock (_diagnostics)
                        Trace.TraceError("UnpackWorker: {0}", string.Join(Environment.NewLine, _diagnostics));
                    throw new IOException("解包程序意外退出", ex);
                }
                using var document = JsonDocument.Parse(reply);
                var response = document.RootElement;
                if (response.GetProperty("id").GetString() != id)
                {
                    Stop();
                    throw new IOException("解包程序响应编号不匹配");
                }
                if (!response.GetProperty("ok").GetBoolean())
                    throw new IOException(response.GetProperty("error").GetString());
                return response.GetProperty("data").Clone();
            }
        }
        finally { _gate.Release(); }
    }

    private void Stop()
    {
        using var process = _worker;
        _worker = null;
        if (process == null) return;
        try { process.StandardInput.Close(); }
        catch (IOException) { }
        if (!process.WaitForExit(3000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            _disposed = true;
            Stop();
        }
        finally { _gate.Release(); }
    }
}
