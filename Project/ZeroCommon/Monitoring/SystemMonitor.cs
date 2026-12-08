using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Agent.Common.Monitoring;

/// <summary>One physical internal drive: free space and how busy it is right now.</summary>
/// <param name="Name">Drive letter with its colon ("C:").</param>
/// <param name="Model">The disk's product id as the device reports it ("Samsung SSD 990 PRO 2TB"); null when unread.</param>
/// <param name="Active">% of the last interval the volume was busy (100 − % Idle Time); null before two samples.</param>
/// <param name="BytesPerSec">Read + write throughput over the last interval; null before two samples.</param>
public sealed record DriveSample(
    string Name, string Label, string? Model, double FreeGb, double TotalGb, double? Active, double? BytesPerSec);

/// <summary>What <c>monitor.system</c> answers (the Agent Stage plugin's monitor page).</summary>
/// <param name="Supported">False off Windows — the counters below are Windows' (PDH, IOCTL).</param>
/// <param name="Cpu">Task Manager's figure: <c>Processor Information(_Total)\% Processor Utility</c>, capped at 100.</param>
/// <param name="Gpu">Task Manager's figure: <c>GPU Engine</c> utilisation summed over every process per engine type, then the busiest type.</param>
public sealed record SystemSample(
    bool Supported, DateTimeOffset At, double? Cpu, double? Gpu, double MemUsedGb, double MemTotalGb,
    IReadOnlyList<DriveSample> Drives, string? Note = null);

/// <summary>
/// System load for a plugin, sampled <b>only while a plugin asks</b>. Nothing runs in the
/// background: the first <see cref="Sample"/> opens the counters (and takes two readings, since a
/// rate counter needs a pair), later calls read again — at most once a second, a faster caller gets
/// the cached sample — and when no call has come for <see cref="IdleCloseAfter"/> an idle check
/// closes them. So with the plugin closed it costs nothing.
///
/// <para>The figures and the "physical internal" rule are music-harness' <c>audio-analyzer sysmon</c>
/// (the progress-pane mod's bottom strip), rebuilt without packages: PDH through <c>pdh.dll</c>
/// instead of <c>System.Diagnostics.PerformanceCounter</c>, and the disk bus read with
/// <c>IOCTL_STORAGE_QUERY_PROPERTY</c> instead of Storage WMI. A fixed drive whose disk sits on
/// USB, SD, MMC or a file-backed virtual disk is left out; network drives are not fixed drives.</para>
/// </summary>
public static class SystemMonitor
{
    /// <summary>No request for this long → the counters are closed on the next call (or by the idle check).</summary>
    /// <remarks>
    /// Long enough that nothing churns while the plugin is open — it asks every 2 s on every page,
    /// not only on the monitor page (operator, 2026-12-09: switching pages must not open and close
    /// the counters, which costs more than keeping them) — and short enough that a closed plugin
    /// leaves nothing running for long.
    /// </remarks>
    public static readonly TimeSpan IdleCloseAfter = TimeSpan.FromSeconds(60);

    private static readonly object Gate = new();
    private static WindowsCounters? _counters;
    private static SystemSample? _last;
    private static long _lastAtMs;
    private static Timer? _idle;

    private static readonly HashSet<object> Users = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// A sample now (or the one taken less than a second ago). <paramref name="user"/> is who asks —
    /// a plugin's bridge — so that its <see cref="Release"/> (the plugin closed) can stop the
    /// counters at once instead of after <see cref="IdleCloseAfter"/>.
    /// </summary>
    public static SystemSample Sample(object? user = null)
    {
        if (!OperatingSystem.IsWindows())
            return new SystemSample(false, DateTimeOffset.Now, null, null, 0, 0, [], "System load is read on Windows only for now.");

        lock (Gate)
        {
            if (user is not null) Users.Add(user);
            long now = Environment.TickCount64;
            if (_last is not null && now - _lastAtMs < 1000) return _last;
            _last = SampleWindows();
            _lastAtMs = Environment.TickCount64;
            _idle ??= new Timer(_ => CloseIfIdle(), null, IdleCloseAfter, IdleCloseAfter);
            return _last;
        }
    }

    /// <summary>Whether the counters are open — tests, and the log.</summary>
    public static bool IsOpen { get { lock (Gate) return _counters is not null; } }

    /// <summary>
    /// <paramref name="user"/> is gone (its plugin was closed). The last one gone closes the counters
    /// now; a user that never asked changes nothing.
    /// </summary>
    public static void Release(object user)
    {
        bool close;
        lock (Gate) close = Users.Remove(user) && Users.Count == 0;
        if (close) Close();
    }

    /// <summary>Close the counters now (the idle check does this on its own).</summary>
    public static void Close()
    {
        lock (Gate)
        {
            Users.Clear();
            if (_counters is not null) AppLogger.Log("[Monitor] counters closed");
            _counters?.Dispose(); _counters = null;
            _idle?.Dispose(); _idle = null;
            _last = null;
        }
    }

    private static void CloseIfIdle()
    {
        lock (Gate)
        {
            if (Environment.TickCount64 - _lastAtMs < IdleCloseAfter.TotalMilliseconds) return;
        }
        Close();
    }

    [SupportedOSPlatform("windows")]
    private static SystemSample SampleWindows()
    {
        if (_counters is null)
        {
            _counters = WindowsCounters.Open();
            AppLogger.Log($"[Monitor] counters opened{(_counters is null ? " — PDH unavailable" : "")}");
            Thread.Sleep(300);   // a rate counter needs two readings
        }
        var c = _counters;
        var read = c?.Read();
        if (c is not null && read is null) { c.Dispose(); _counters = null; }   // re-opened on the next call

        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        double used = 0, total = 0;
        if (GlobalMemoryStatusEx(ref m))
        {
            total = Math.Round(m.ullTotalPhys / 1073741824.0, 1);
            used = Math.Round((m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0, 1);
        }

        var drives = new List<DriveSample>();
        foreach (var (letter, model) in InternalDrives.Current())
        {
            try
            {
                var d = new DriveInfo(letter + ":\\");
                if (!d.IsReady) continue;
                var name = letter + ":";
                double? active = null, bps = null;
                if (read is not null)
                {
                    if (read.DiskIdle.TryGetValue(name, out var idle)) active = Math.Round(Math.Clamp(100 - idle, 0, 100), 0);
                    if (read.DiskBytes.TryGetValue(name, out var b)) bps = Math.Round(b, 0);
                }
                drives.Add(new DriveSample(name, d.VolumeLabel, model,
                    Math.Round(d.AvailableFreeSpace / 1e9, 1), Math.Round(d.TotalSize / 1e9, 1), active, bps));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return new SystemSample(true, DateTimeOffset.Now,
            read?.Cpu is { } cpu ? Math.Round(Math.Clamp(cpu, 0, 100), 0) : null,
            read?.Gpu is { } gpu ? Math.Round(Math.Clamp(gpu, 0, 100), 0) : null,
            used, total, drives, read is null ? "Performance counters are unavailable." : null);
    }

    /// <summary>The GPU engine instance name ends in <c>engtype_&lt;type&gt;</c> (3D, Copy, VideoDecode, Compute_0 …).</summary>
    internal static string EngineType(string instance)
    {
        int i = instance.LastIndexOf("engtype_", StringComparison.Ordinal);
        return i < 0 ? instance : instance[(i + 8)..];
    }

    /// <summary>Task Manager's GPU figure: sum each engine type over every process, take the busiest type.</summary>
    internal static double? BusiestEngine(IEnumerable<(string Instance, double Value)> engines)
    {
        var by = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (inst, v) in engines) by[EngineType(inst)] = by.GetValueOrDefault(EngineType(inst)) + v;
        return by.Count == 0 ? null : Math.Min(100, by.Values.Max());
    }

    // ── PDH ──────────────────────────────────────────────────────────────────

    private sealed record Reading(double? Cpu, double? Gpu, Dictionary<string, double> DiskIdle, Dictionary<string, double> DiskBytes);

    [SupportedOSPlatform("windows")]
    private sealed class WindowsCounters : IDisposable
    {
        private IntPtr _query;
        private IntPtr _cpu, _gpu, _idle, _bytes;

        public static WindowsCounters? Open()
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out var q) != 0) return null;
            var c = new WindowsCounters { _query = q };
            if (PdhAddEnglishCounterW(q, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out c._cpu) != 0)
                PdhAddEnglishCounterW(q, @"\Processor(_Total)\% Processor Time", IntPtr.Zero, out c._cpu);
            PdhAddEnglishCounterW(q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out c._gpu);
            PdhAddEnglishCounterW(q, @"\LogicalDisk(*)\% Idle Time", IntPtr.Zero, out c._idle);
            PdhAddEnglishCounterW(q, @"\LogicalDisk(*)\Disk Bytes/sec", IntPtr.Zero, out c._bytes);
            PdhCollectQueryData(q);
            return c;
        }

        public Reading? Read()
        {
            if (PdhCollectQueryData(_query) != 0) return null;
            double? cpu = null;
            if (_cpu != IntPtr.Zero && PdhGetFormattedCounterValue(_cpu, PDH_FMT_DOUBLE, out _, out var v) == 0 && v.CStatus <= 1)
                cpu = v.DoubleValue;
            double? gpu = _gpu == IntPtr.Zero ? null : BusiestEngine(Array(_gpu));
            var idle = _idle == IntPtr.Zero ? new() : Array(_idle).Where(x => x.Instance.EndsWith(':')).ToDictionary(x => x.Instance.ToUpperInvariant(), x => x.Value);
            var bytes = _bytes == IntPtr.Zero ? new() : Array(_bytes).Where(x => x.Instance.EndsWith(':')).ToDictionary(x => x.Instance.ToUpperInvariant(), x => x.Value);
            return new Reading(cpu, gpu, idle, bytes);
        }

        /// <summary>Every instance of a wildcard counter — PDH re-expands the wildcard on each collect.</summary>
        private static List<(string Instance, double Value)> Array(IntPtr counter)
        {
            var list = new List<(string, double)>();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint size = 0, count = 0;
                int st = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, ref count, IntPtr.Zero);
                if (st != PDH_MORE_DATA || size == 0) return list;
                var buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    st = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, ref count, buf);
                    if (st == PDH_MORE_DATA) continue;   // an instance appeared between the two calls
                    if (st != 0) return list;
                    int item = IntPtr.Size + 16;      // { LPWSTR szName; PDH_FMT_COUNTERVALUE { DWORD CStatus; (pad); double } }
                    for (int i = 0; i < count; i++)
                    {
                        var at = buf + i * item;
                        var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at)) ?? "";
                        uint status = (uint)Marshal.ReadInt32(at + IntPtr.Size);
                        if (status > 1) continue;     // PDH_CSTATUS_VALID_DATA / NEW_DATA only
                        double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(at + IntPtr.Size + 8));
                        list.Add((name, value));
                    }
                    return list;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return list;
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
        }
    }

    // ── physical internal drives ─────────────────────────────────────────────

    /// <summary>Fixed drives whose disk is not on USB / SD / MMC / a file-backed virtual disk, re-read every minute.</summary>
    [SupportedOSPlatform("windows")]
    private static class InternalDrives
    {
        private static readonly HashSet<int> ExcludedBus = [7, 12, 13, 15];   // USB · SD · MMC · FileBackedVirtual
        private static List<(char, string?)> _cached = [];
        private static long _atMs;
        private static bool _read;

        public static List<(char Letter, string? Model)> Current()
        {
            long now = Environment.TickCount64;
            if (_read && now - _atMs < 60_000) return _cached;
            var list = new List<(char, string?)>();
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed) continue;   // network, removable and optical drives are other types
                char letter = char.ToUpperInvariant(d.Name[0]);
                var (bus, model) = BusOf(letter);
                if (bus is { } b && ExcludedBus.Contains(b)) continue;
                list.Add((letter, model));
            }
            _cached = list; _atMs = now; _read = true;
            return list;
        }

        private static (int? Bus, string? Model) BusOf(char letter)
        {
            var h = CreateFileW($@"\\.\{letter}:", 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == INVALID_HANDLE_VALUE) return (null, null);
            var query = Marshal.AllocHGlobal(12);
            var outBuf = Marshal.AllocHGlobal(1024);
            try
            {
                for (int i = 0; i < 12; i++) Marshal.WriteByte(query, i, 0);   // StorageDeviceProperty, PropertyStandardQuery
                if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, query, 12, outBuf, 1024, out var got, IntPtr.Zero) || got < 32)
                    return (null, null);
                int bus = Marshal.ReadInt32(outBuf, 28);
                int productOffset = Marshal.ReadInt32(outBuf, 16);
                string? model = productOffset > 0 && productOffset < got ? Marshal.PtrToStringAnsi(outBuf + productOffset)?.Trim() : null;
                return (bus, string.IsNullOrEmpty(model) ? null : model);
            }
            finally
            {
                Marshal.FreeHGlobal(query); Marshal.FreeHGlobal(outBuf);
                CloseHandle(h);
            }
        }
    }

    // ── interop ──────────────────────────────────────────────────────────────

    private const uint PDH_FMT_DOUBLE = 0x00000200, PDH_FMT_NOCAP100 = 0x00008000;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double DoubleValue; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQueryW(string? source, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr items);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
