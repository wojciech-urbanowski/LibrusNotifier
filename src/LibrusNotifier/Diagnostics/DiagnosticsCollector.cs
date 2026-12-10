using System.Diagnostics;
using System.Runtime.InteropServices;
using LibrusNotifier.Data;
using LibrusNotifier.Logging;
using LibrusNotifier.Reporting;
using LibrusNotifier.Timing;
using Microsoft.EntityFrameworkCore;

namespace LibrusNotifier.Diagnostics;

/// <summary>
/// Zbiera stan techniczny do stopki maila (<see cref="DiagnosticsSnapshot"/>): pliki systemowe, proces, baza i statystyki dnia.
/// Bez żądań do Librusa; trwa milisekundy, więc odczyt jest robiony przy każdym mailu. Nieudany odczyt jednej wartości tylko ją
/// pomija (raz na proces trafia jako ostrzeżenie do logu) i nigdy nie blokuje wysyłki.
/// </summary>
public sealed class DiagnosticsCollector
{
    private readonly AppPaths _paths;
    private readonly Clock _clock;
    private readonly DateTime _startedLocal;
    private readonly DailyStats _stats;
    private readonly SystemProbe _probe;
    private readonly IAppLog _log;
    private readonly HashSet<string> _warned = [];
    private readonly long? _initialDatabaseSize;

    /// <param name="startedLocal">Start procesu (czas lokalny).</param>
    public DiagnosticsCollector(AppPaths paths, Clock clock, DateTime startedLocal, DailyStats stats, SystemProbe probe, IAppLog log)
    {
        _paths = paths;
        _clock = clock;
        _startedLocal = startedLocal;
        _stats = stats;
        _probe = probe;
        _log = log;
        long? initial = null;
        Safely("rozmiar bazy", () => initial = DatabaseSize());
        _initialDatabaseSize = initial;
    }

    /// <param name="db">Baza, z której liczone są elementy i kolejka powiadomień.</param>
    /// <param name="sendingNotificationId">Powiadomienie, które właśnie wychodzi; nie liczy się do kolejki.</param>
    public async Task<DiagnosticsSnapshot> CaptureAsync(NotifierDbContext db, int? sendingNotificationId, CancellationToken cancellationToken)
    {
        var raspberryPi = false;
        int? temperature = null;
        ThrottleFlags? throttle = null;
        LoadAverage? load = null;
        MemoryUsage? memory = null;
        TimeSpan? uptime = null;
        StorageUsage? storage = null;
        Safely("model urządzenia", () => raspberryPi = _probe.IsRaspberryPi());
        Safely("temperatura procesora", () => temperature = _probe.TemperatureC());
        Safely("flagi zasilania", () => throttle = _probe.Throttle());
        Safely("obciążenie", () => load = _probe.Load());
        Safely("pamięć systemu", () => memory = _probe.Memory());
        Safely("czas pracy systemu", () => uptime = _probe.Uptime());
        Safely("wolne miejsce", () => storage = Storage());

        long? processMemory = null, heap = null;
        TimeSpan? processorTime = null;
        string? runtime = null;
        Safely("pamięć procesu", () =>
        {
            processMemory = Environment.WorkingSet;
            // GetGCMemoryInfo opisuje ostatnie odśmiecanie (przed pierwszym same zera), a to są bajty zajęte teraz.
            heap = GC.GetTotalMemory(forceFullCollection: false);
        });
        Safely("czas procesora", () =>
        {
            using var process = Process.GetCurrentProcess();
            processorTime = process.TotalProcessorTime;
        });
        Safely("wersja .NET", () => runtime = RuntimeInformation.FrameworkDescription);

        long? databaseSize = null;
        BackupSummary? backups = null;
        Safely("rozmiar bazy", () => databaseSize = DatabaseSize());
        Safely("kopie bazy", () => backups = Backups());

        int? elements = null, queue = null;
        try
        {
            elements = await db.Elements.CountAsync(cancellationToken);
            queue = await db.Notifications.CountAsync(n => n.Status == NotificationStatus.Pending && n.Attempts > 0 &&
                (sendingNotificationId == null || n.Id != sendingNotificationId), cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException)
        {
            Warn("liczniki bazy", e);
        }

        var stats = _stats.Snapshot();
        var delays = stats.NotificationDelays;
        return new DiagnosticsSnapshot
        {
            CapturedLocal = _clock.Now,
            Host = Environment.MachineName,
            RaspberryPi = raspberryPi,
            TemperatureC = temperature,
            Throttle = throttle,
            Load = load,
            Memory = memory,
            SystemUptime = uptime,
            Storage = storage,
            ProcessStartedLocal = _startedLocal,
            ProcessMemory = processMemory,
            ManagedHeap = heap,
            ProcessorTime = processorTime,
            Runtime = runtime,
            DatabaseSize = databaseSize,
            DatabaseGrowth = databaseSize - _initialDatabaseSize,
            Elements = elements,
            FailedQueue = queue,
            Backups = backups,
            Day = new DayActivity(stats.Pings, stats.TotalRequests, stats.FailedRequests.Values.Sum(), stats.Logins.Values.Sum(),
                stats.Errors, stats.Warnings, delays.Count, delays.Average, delays.Max)
        };
    }

    /// <summary>Plik bazy razem z dziennikiem WAL, jeśli jest; brak pliku to brak danej.</summary>
    private long? DatabaseSize()
    {
        var file = new FileInfo(_paths.DatabaseFile);
        if (!file.Exists) return null;
        var wal = new FileInfo(_paths.DatabaseFile + "-wal");
        return file.Length + (wal.Exists ? wal.Length : 0);
    }

    private StorageUsage? Storage()
    {
        var directory = Directory.Exists(_paths.DataDirectory) ? _paths.DataDirectory : _paths.AppDirectory;
        var drive = new DriveInfo(directory);
        if (!drive.IsReady || drive.TotalSize <= 0) return null;
        return new StorageUsage(_probe.StorageKindOf(directory), drive.AvailableFreeSpace, drive.TotalSize);
    }

    private BackupSummary? Backups()
    {
        if (!Directory.Exists(_paths.BackupDirectory)) return null;
        // Gotowe kopie (bez niedokończonych z końcówką .tmp).
        var backups = new List<(FileInfo File, DateTime Time)>();
        foreach (var path in Directory.EnumerateFiles(_paths.BackupDirectory, DatabaseBackup.FilePrefix + "*"))
        {
            var name = Path.GetFileName(path);
            if (name.EndsWith(DatabaseBackup.FileExtension, StringComparison.Ordinal) && DatabaseBackup.TryGetTime(name, out var time))
                backups.Add((new FileInfo(path), time));
        }
        if (backups.Count == 0) return new BackupSummary(0, 0, null, 0);
        var newest = backups.MaxBy(b => b.Time);
        return new BackupSummary(backups.Count, backups.Sum(b => b.File.Length), newest.Time, newest.File.Length);
    }

    private void Safely(string what, Action read)
    {
        try
        {
            read();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Warn(what, e);
        }
    }

    private void Warn(string what, Exception e)
    {
        lock (_warned)
            if (!_warned.Add(what)) return;
        _log.Warn($"Diagnostyka w stopce: nie można odczytać ({what}): {e.Message}");
    }
}
