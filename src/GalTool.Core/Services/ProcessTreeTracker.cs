using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GalTool.Core.Data;
using Microsoft.Win32.SafeHandles;

namespace GalTool.Core.Services;

public sealed class ProcessTreeTracker : IDisposable
{
    private sealed class Session(int rootPid)
    {
        public Dictionary<int, Process?> Members { get; } = new() { [rootPid] = null };
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public long SavedSeconds { get; set; }
    }

    private readonly GalToolDb _db;
    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = [];
    private readonly PeriodicTimer _timer = new(TimeSpan.FromSeconds(10));
    private readonly Task _loop;
    private bool _disposed;

    public ProcessTreeTracker(GalToolDb db)
    {
        _db = db;
        _loop = MonitorAsync();
    }

    public bool IsRunning(string gameId)
    {
        lock (_gate) return _sessions.ContainsKey(gameId);
    }

    public HashSet<string> GetRunningGameIds()
    {
        lock (_gate) return [.. _sessions.Keys];
    }

    public void TrackLaunch(string gameId, int rootPid)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rootPid);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _sessions.Add(gameId, new Session(rootPid));
            Refresh();
        }
    }

    private async Task MonitorAsync()
    {
        int ticks = 0;
        while (await _timer.WaitForNextTickAsync().ConfigureAwait(false))
        {
            ticks = (ticks + 1) % 3;
            Refresh(flushDue: ticks == 0);
        }
    }

    private void OnExit(object? sender, EventArgs args) => Refresh();

    private void Refresh(bool flushDue = false)
    {
        lock (_gate)
        {
            if (_disposed || _sessions.Count == 0) return;
            try
            {
                var snapshot = Snapshot();
                var alive = snapshot.Select(p => p.Pid).ToHashSet();
                var children = snapshot.ToLookup(p => p.ParentPid, p => p.Pid);
                foreach (var (id, session) in _sessions.ToArray())
                {
                    // Windows retains the creator PID after exit. Expand from every
                    // previous member before dropping dead parents, including LRProc.
                    var pending = new Queue<int>(session.Members.Keys);
                    while (pending.TryDequeue(out int pid))
                        foreach (var child in children[pid])
                            if (session.Members.TryAdd(child, null)) pending.Enqueue(child);

                    foreach (var (pid, process) in session.Members.ToArray())
                    {
                        if (!alive.Contains(pid))
                        {
                            session.Members.Remove(pid);
                            process?.Dispose();
                        }
                        else if (process is null)
                        {
                            session.Members[pid] = Watch(pid);
                        }
                    }

                    if (session.Members.Count == 0)
                    {
                        session.Clock.Stop();
                        Flush(id, session);
                        _sessions.Remove(id);
                    }
                    else if (flushDue)
                        Flush(id, session);
                }
            }
            catch (Exception ex) when (ex is Win32Exception or Microsoft.Data.Sqlite.SqliteException)
            {
                // Retain pending time and retry on the next tick if a snapshot or write fails.
                Trace.TraceError(ex.ToString());
            }
        }
    }

    private Process? Watch(int pid)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(pid);
            process.Exited += OnExit;
            process.EnableRaisingEvents = true;
            return process;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            process?.Dispose();
            return null; // The periodic snapshot also covers inaccessible processes.
        }
    }

    private void Flush(string id, Session session)
    {
        long elapsed = (long)session.Clock.Elapsed.TotalSeconds;
        if (elapsed <= session.SavedSeconds) return;
        _db.AddPlaytime(id, elapsed - session.SavedSeconds, false);
        session.SavedSeconds = elapsed;
    }

    public void FlushAll()
    {
        lock (_gate)
            foreach (var (id, session) in _sessions) Flush(id, session);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            foreach (var session in _sessions.Values)
                foreach (var process in session.Members.Values) process?.Dispose();
            FlushAll();
            _sessions.Clear();
        }
        _loop.GetAwaiter().GetResult();
    }

    private static List<(int Pid, int ParentPid, string ExeName)> Snapshot()
    {
        using var handle = CreateToolhelp32Snapshot(0x00000002, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (!Process32First(handle, ref entry)) throw new Win32Exception(Marshal.GetLastWin32Error());

        List<(int, int, string)> result = [];
        do { result.Add((entry.ProcessId, entry.ParentProcessId, entry.ExeFile)); }
        while (Process32Next(handle, ref entry));
        const int ErrorNoMoreFiles = 18;
        int error = Marshal.GetLastWin32Error();
        if (error != ErrorNoMoreFiles) throw new Win32Exception(error);
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage;
        public int ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId, Threads;
        public int ParentProcessId, BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
}
