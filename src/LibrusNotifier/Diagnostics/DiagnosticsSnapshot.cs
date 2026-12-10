namespace LibrusNotifier.Diagnostics;

/// <summary>Progi, powyżej których wartość diagnostyki w stopce maila jest wyróżniona.</summary>
public static class DiagnosticsThresholds
{
    /// <summary>Raspberry Pi 4 zwalnia od 80 °C; 70 °C przy lekkim obciążeniu znaczy, że brakuje chłodzenia.</summary>
    public const int TemperatureC = 70;

    public const double MinFreeStorageShare = 0.10;
    public const long MinFreeStorageBytes = 2L * 1024 * 1024 * 1024;
    public const double MinFreeMemoryShare = 0.10;
    public const long MaxProcessMemoryBytes = 300L * 1024 * 1024;

    /// <summary>Krótszy czas pracy systemu oznacza restart albo zanik prądu.</summary>
    public static readonly TimeSpan MinSystemUptime = TimeSpan.FromHours(24);

    public static readonly TimeSpan MaxNotificationDelay = TimeSpan.FromMinutes(10);
}

/// <summary>Kopie bazy w <c>data/backups</c>: liczba, łączny rozmiar i najnowsza (czas z nazwy pliku, czas lokalny).</summary>
public sealed record BackupSummary(int Count, long TotalSize, DateTime? NewestLocal, long NewestSize);

/// <summary>Przebieg dnia z <see cref="Reporting.DailyStats"/> (te same liczniki co w podsumowaniu dnia) i opóźnienia powiadomień.</summary>
public sealed record DayActivity(int Pings, int Requests, int FailedRequests, int Logins, int Errors, int Warnings,
    int Notifications, TimeSpan AverageDelay, TimeSpan MaxDelay);

/// <summary>
/// Stan techniczny w chwili wysyłki maila, do stopki: Raspberry Pi, proces, baza i przebieg dnia. Wartość, której nie udało się
/// odczytać (albo której nie ma na danej platformie), jest <c>null</c> i w stopce się nie pojawia.
/// </summary>
public sealed record DiagnosticsSnapshot
{
    public required DateTime CapturedLocal { get; init; }
    public required string Host { get; init; }
    public bool RaspberryPi { get; init; }
    public int? TemperatureC { get; init; }
    public ThrottleFlags? Throttle { get; init; }
    public LoadAverage? Load { get; init; }
    public MemoryUsage? Memory { get; init; }
    public TimeSpan? SystemUptime { get; init; }
    public StorageUsage? Storage { get; init; }

    public required DateTime ProcessStartedLocal { get; init; }
    public long? ProcessMemory { get; init; }
    public long? ManagedHeap { get; init; }
    public TimeSpan? ProcessorTime { get; init; }
    public string? Runtime { get; init; }

    public long? DatabaseSize { get; init; }

    /// <summary>Przyrost pliku bazy od startu procesu (ujemny, gdy się zmniejszył).</summary>
    public long? DatabaseGrowth { get; init; }

    public int? Elements { get; init; }

    /// <summary>Powiadomienia czekające po nieudanej wysyłce, bez tego, które właśnie wychodzi.</summary>
    public int? FailedQueue { get; init; }

    public BackupSummary? Backups { get; init; }
    public required DayActivity Day { get; init; }

    public TimeSpan ProcessRunning => CapturedLocal - ProcessStartedLocal;

    public bool TemperatureAlert => TemperatureC >= DiagnosticsThresholds.TemperatureC;
    public bool PowerAlert => Throttle?.UnderVoltage == true;
    public bool ThrottlingAlert => Throttle?.Throttling == true;

    public bool StorageAlert => Storage is { } s &&
        (s.Free < DiagnosticsThresholds.MinFreeStorageBytes || s.Free < s.Total * DiagnosticsThresholds.MinFreeStorageShare);

    public bool MemoryAlert => Memory is { } m && m.Available < m.Total * DiagnosticsThresholds.MinFreeMemoryShare;
    public bool ProcessMemoryAlert => ProcessMemory > DiagnosticsThresholds.MaxProcessMemoryBytes;
    public bool UptimeAlert => SystemUptime < DiagnosticsThresholds.MinSystemUptime;
    public bool ErrorsAlert => Day.Errors > 0;
    public bool QueueAlert => FailedQueue > 0;
    public bool DelayAlert => Day.MaxDelay > DiagnosticsThresholds.MaxNotificationDelay;
}
