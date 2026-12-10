using System.Net;
using LibrusNotifier.Calendar;
using LibrusNotifier.Data;
using LibrusNotifier.Diagnostics;
using LibrusNotifier.Digest;
using LibrusNotifier.Librus;
using LibrusNotifier.Logging;
using LibrusNotifier.Mail;
using LibrusNotifier.Processing;
using LibrusNotifier.Reporting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LibrusNotifier.Tests;

/// <summary>Katalog z udawanymi plikami <c>/proc</c> i <c>/sys</c> dla <see cref="SystemProbe"/>.</summary>
internal sealed class FakeSystemRoot : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("librus-proc-").FullName;

    public FakeSystemRoot With(string relative, string content)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return this;
    }

    /// <summary>
    /// Raspberry Pi 4 w normie: 49 °C, bez flag zasilania, 3,1 z 3,7 GB wolnej pamięci, 22 dni 15 h pracy. Węzeł firmware nazywa się na Pi
    /// „soc:firmware”; tu „soc-firmware”, bo Windows nie dopuszcza dwukropka w nazwie katalogu (sonda szuka każdego „*firmware”).
    /// </summary>
    public static FakeSystemRoot HealthyPi() => new FakeSystemRoot()
        .With("proc/device-tree/model", "Raspberry Pi 4 Model B Rev 1.4\0")
        .With("sys/class/thermal/thermal_zone0/temp", "49231\n")
        .With("sys/devices/platform/soc/soc-firmware/get_throttled", "0\n")
        .With("proc/loadavg", "0.08 0.05 0.01 1/190 12345\n")
        .With("proc/meminfo", "MemTotal:        3884292 kB\nMemFree:          912000 kB\nMemAvailable:    3250585 kB\n")
        .With("proc/uptime", $"{(22 * 24 + 15) * 3600 + 120}.42 1000.00\n")
        .With("proc/mounts", "/dev/mmcblk0p2 / ext4 rw 0 0\n/dev/sda1 /mnt/ssd512gb ext4 rw 0 0\n");

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Katalog tymczasowy.
        }
    }
}

public sealed class SystemProbeTests
{
    [Fact]
    public void ReadsRaspberryPiFiles()
    {
        using var root = FakeSystemRoot.HealthyPi();
        var probe = new SystemProbe(root.Root);

        Assert.Equal("Raspberry Pi 4 Model B Rev 1.4", probe.Model());
        Assert.True(probe.IsRaspberryPi());
        Assert.Equal(49, probe.TemperatureC());
        Assert.Equal(new ThrottleFlags(0), probe.Throttle());
        Assert.Equal(new LoadAverage(0.08, 0.05, 0.01), probe.Load());
        Assert.Equal(new MemoryUsage(3250585L * 1024, 3884292L * 1024), probe.Memory());
        Assert.Equal(TimeSpan.FromHours(22 * 24 + 15) + TimeSpan.FromSeconds(120.42), probe.Uptime());
    }

    [Fact]
    public void MissingFilesGiveNoValues()
    {
        using var root = new FakeSystemRoot();
        var probe = new SystemProbe(root.Root, () => throw new InvalidOperationException("Poza Raspberry Pi polecenia nie ma."));

        Assert.Null(probe.Model());
        Assert.False(probe.IsRaspberryPi());
        Assert.Null(probe.TemperatureC());
        Assert.Null(probe.Throttle());
        Assert.Null(probe.Load());
        Assert.Null(probe.Memory());
        Assert.Null(probe.Uptime());
        Assert.Equal(StorageKind.Disk, probe.StorageKindOf("/home/pi/librus/data"));

        var windows = new SystemProbe(null);
        Assert.Null(windows.TemperatureC());
        Assert.Null(windows.Throttle());
    }

    [Fact]
    public void UnreadableValueIsAnError()
    {
        using var root = new FakeSystemRoot().With("sys/class/thermal/thermal_zone0/temp", "brak\n");

        Assert.Throws<FormatException>(() => new SystemProbe(root.Root).TemperatureC());
    }

    [Fact]
    public void ThrottleFlagsComeFromOtherFirmwareNodeOrFromVcgencmd()
    {
        using var other = new FakeSystemRoot().With("sys/devices/platform/axi/axi-firmware/get_throttled", "50000\n");
        Assert.Equal(new ThrottleFlags(0x50000), new SystemProbe(other.Root).Throttle());

        using var pi = new FakeSystemRoot().With("proc/device-tree/model", "Raspberry Pi 4 Model B Rev 1.4\0");
        var calls = 0;
        var probe = new SystemProbe(pi.Root, () =>
        {
            calls++;
            return "throttled=0x10000\n";
        });
        Assert.Equal(new ThrottleFlags(0x10000), probe.Throttle());
        Assert.Equal(1, calls);

        // Nieudane polecenie nie jest powtarzane przy każdym mailu.
        var failing = new SystemProbe(pi.Root, () =>
        {
            calls++;
            return null;
        });
        Assert.Null(failing.Throttle());
        Assert.Null(failing.Throttle());
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("0", false, false, false, false)]
    [InlineData("0x50000", true, false, true, false)]
    [InlineData("throttled=0x50005", true, true, true, true)]
    [InlineData("80008", false, false, true, true)]
    public void ThrottleFlagsDistinguishNowAndSinceBoot(string text, bool underVoltage, bool underVoltageNow, bool throttling, bool throttlingNow)
    {
        var flags = ThrottleFlags.Parse(text)!.Value;

        Assert.Equal(underVoltage, flags.UnderVoltage);
        Assert.Equal(underVoltageNow, flags.UnderVoltageNowActive);
        Assert.Equal(throttling, flags.Throttling);
        Assert.Equal(throttlingNow, flags.ThrottlingNowActive);
    }

    [Theory]
    [InlineData("/mnt/ssd512gb/LibrusNotifier/data", StorageKind.Disk)]
    [InlineData("/home/pi/LibrusNotifier/data", StorageKind.SdCard)]
    [InlineData("/mnt/ssd512gbx/data", StorageKind.SdCard)]
    [InlineData("/mnt/moje dane/data", StorageKind.Disk)]
    public void StorageKindFollowsDeviceOfLongestMountPoint(string path, StorageKind expected)
    {
        using var root = FakeSystemRoot.HealthyPi().With("proc/mounts",
            "/dev/mmcblk0p2 / ext4 rw 0 0\n/dev/sda1 /mnt/ssd512gb ext4 rw 0 0\n/dev/sdb1 /mnt/moje\\040dane ext4 rw 0 0\n");

        Assert.Equal(expected, new SystemProbe(root.Root).StorageKindOf(path));
    }
}

public sealed class DiagnosticsFooterTests
{
    private const long Mb = 1024 * 1024;
    private const long Gb = 1024 * Mb;

    /// <summary>Wartości ze szkicu zaakceptowanego 2026-12-10 (mail o ocenie z poniedziałku 2026-12-07 12:04).</summary>
    internal static DiagnosticsSnapshot Healthy() => new()
    {
        CapturedLocal = new DateTime(2026, 12, 7, 12, 4, 27),
        Host = "rasp3",
        RaspberryPi = true,
        TemperatureC = 49,
        Throttle = new ThrottleFlags(0),
        Load = new LoadAverage(0.08, 0.05, 0.01),
        Memory = new MemoryUsage((long)(3.1 * Gb), (long)(3.7 * Gb)),
        SystemUptime = new TimeSpan(22, 15, 10, 0),
        Storage = new StorageUsage(StorageKind.SdCard, (long)(21.4 * Gb), (long)(28.9 * Gb)),
        ProcessStartedLocal = new DateTime(2026, 12, 7, 0, 5, 0),
        ProcessMemory = 94 * Mb,
        ManagedHeap = 18 * Mb,
        ProcessorTime = new TimeSpan(0, 1, 52),
        Runtime = ".NET 11.0.1",
        DatabaseSize = (long)(3.84 * Mb),
        DatabaseGrowth = 46 * 1024,
        Elements = 1312,
        FailedQueue = 0,
        Backups = new BackupSummary(31, 117 * Mb, new DateTime(2026, 12, 7, 0, 5, 0), (long)(3.79 * Mb)),
        Day = new DayActivity(38, 412, 0, 4, 0, 0, 3, new TimeSpan(0, 2, 21), new TimeSpan(0, 2, 58))
    };

    /// <summary>Scenariusz „problemy na Pi” ze szkicu: 74 °C, niedobór napięcia od startu, restart, błędy, mail w kolejce, długie opóźnienie.</summary>
    internal static DiagnosticsSnapshot Troubled() => Healthy() with
    {
        TemperatureC = 74,
        Throttle = new ThrottleFlags(0x10000),
        SystemUptime = new TimeSpan(12, 24, 0),
        FailedQueue = 1,
        Day = Healthy().Day with { Errors = 2, Warnings = 3, FailedRequests = 4, MaxDelay = new TimeSpan(0, 14, 3) }
    };

    [Fact]
    public void StatusLineMatchesAcceptedDraft()
    {
        Assert.Equal("Stan techniczny: rasp3 · CPU 49 °C · zasilanie OK · karta SD 74% wolna · baza 3,84 MB · proces 94 MB · błędy dziś 0",
            DiagnosticsFooter.StatusLineText(Healthy()));
        Assert.DoesNotContain(DiagnosticsFooter.AlertStyle, DiagnosticsFooter.StatusLineHtml(Healthy()));
    }

    [Fact]
    public void StatusLineHighlightsValuesOverThresholdAndAddsHiddenItems()
    {
        var text = DiagnosticsFooter.StatusLineText(Troubled());
        var html = DiagnosticsFooter.StatusLineHtml(Troubled());

        Assert.Equal("Stan techniczny: rasp3 · CPU 74 °C (!) · zasilanie niedobór napięcia od startu (!) · karta SD 74% wolna · baza 3,84 MB · " +
                     "proces 94 MB · błędy dziś 2 (!) · restart systemu 12 h 24 min temu (!) · w kolejce 1 (!)", text);
        Assert.Contains($"CPU <span style=\"{DiagnosticsFooter.AlertStyle}\">{WebUtility.HtmlEncode("74 °C")}</span>", html);
        Assert.Contains($"<span style=\"{DiagnosticsFooter.AlertStyle}\">restart systemu 12 h 24 min temu</span>", html);
        // Pozycja się nie łamie, łamią się odstępy między pozycjami.
        Assert.Contains("<span style=\"white-space:nowrap;\">karta SD 74% wolna</span>", html);
    }

    [Fact]
    public void StatusLineShowsLowMemoryAndThrottlingOnlyWhenSet()
    {
        var snapshot = Healthy() with { Memory = new MemoryUsage(300 * Mb, (long)(3.7 * Gb)), Throttle = new ThrottleFlags(0x20000) };

        var text = DiagnosticsFooter.StatusLineText(snapshot);

        Assert.Contains("zasilanie OK · ograniczenie taktowania od startu (!) ·", text);
        Assert.EndsWith("błędy dziś 0 · RAM wolne 0,3 z 3,7 GB (!)", text);
    }

    [Fact]
    public void BlockMatchesAcceptedDraft()
    {
        Assert.Equal(
        [
            "Diagnostyka",
            "Raspberry Pi (rasp3): CPU 49 °C, zasilanie OK, obciążenie 0,08 / 0,05 / 0,01, RAM wolne 3,1 z 3,7 GB, " +
            "karta SD wolne 21,4 z 28,9 GB (74%), system działa 22 dni 15 h",
            "Proces: od 00:05 (11 h 59 min), pamięć 94 MB (sterta 18 MB), CPU 1 min 52 s, .NET 11.0.1",
            "Baza: 3,84 MB (+46 KB dziś), elementy 1312, w kolejce 0, kopia z 00:05 (3,79 MB), kopie 31 (razem 117 MB)",
            "Dziś: pingi 38, żądania 412 (nieudane 0), logowania 4, błędy 0, ostrzeżenia 0",
            "Powiadomienia dziś: 3, wysłane średnio 2 min 21 s po wykryciu, najdłużej 2 min 58 s"
        ], DiagnosticsFooter.BlockText(Healthy()));
    }

    [Fact]
    public void BlockHighlightsValuesOverThreshold()
    {
        var lines = DiagnosticsFooter.BlockText(Troubled());
        var html = DiagnosticsFooter.BlockHtml(Troubled());

        Assert.Contains("CPU 74 °C (!), zasilanie niedobór napięcia od startu (!)", lines[1]);
        Assert.EndsWith("system działa 12 h 24 min (!)", lines[1]);
        Assert.Contains("w kolejce 1 (!)", lines[3]);
        Assert.Equal("Dziś: pingi 38, żądania 412 (nieudane 4), logowania 4, błędy 2 (!), ostrzeżenia 3", lines[4]);
        Assert.EndsWith("najdłużej 14 min 3 s (!)", lines[5]);
        Assert.StartsWith("<div style=\"margin:8px 0 0;padding:6px 0 0;border-top:1px dashed", html);
        Assert.Contains("<div style=\"font-weight:600;\">Diagnostyka</div>", html);
        Assert.Contains("<span style=\"font-weight:600;\">Powiadomienia dziś:</span>", html);
        Assert.Contains($"<span style=\"{DiagnosticsFooter.AlertStyle}\">14 min 3 s</span>", html);
    }

    [Fact]
    public void OutsideRaspberryPiOnlyAvailableValuesAreShown()
    {
        var windows = Healthy() with
        {
            Host = "BIURKO",
            RaspberryPi = false,
            TemperatureC = null,
            Throttle = null,
            Load = null,
            Memory = null,
            SystemUptime = null,
            Storage = new StorageUsage(StorageKind.Disk, 400 * Gb, 1000 * Gb),
            Backups = new BackupSummary(0, 0, null, 0)
        };

        Assert.Equal("Stan techniczny: BIURKO · dysk 40% wolny · baza 3,84 MB · proces 94 MB · błędy dziś 0", DiagnosticsFooter.StatusLineText(windows));
        var lines = DiagnosticsFooter.BlockText(windows);
        Assert.Equal("Komputer (BIURKO): dysk wolne 400 z 1000 GB (40%)", lines[1]);
        Assert.EndsWith("w kolejce 0, brak kopii", lines[3]);
    }

    [Fact]
    public void NotificationDelaysDependOnCount()
    {
        DiagnosticsSnapshot With(int count, TimeSpan average, TimeSpan max) => Healthy() with
        {
            Day = Healthy().Day with { Notifications = count, AverageDelay = average, MaxDelay = max }
        };

        Assert.Equal("Powiadomienia dziś: 0", DiagnosticsFooter.BlockText(With(0, TimeSpan.Zero, TimeSpan.Zero))[^1]);
        Assert.Equal("Powiadomienia dziś: 1, wysłane 2 min 12 s po wykryciu",
            DiagnosticsFooter.BlockText(With(1, new TimeSpan(0, 2, 12), new TimeSpan(0, 2, 12)))[^1]);
        Assert.Equal("Powiadomienia dziś: 1, wysłane 11 min (!) po wykryciu",
            DiagnosticsFooter.BlockText(With(1, new TimeSpan(0, 11, 0), new TimeSpan(0, 11, 0)))[^1]);
    }

    [Fact]
    public void OldestBackupFromAnotherDayShowsDate()
    {
        var snapshot = Healthy() with { Backups = new BackupSummary(2, 8 * Mb, new DateTime(2026, 12, 5, 0, 5, 0), 4 * Mb) };

        Assert.Contains("kopia z 2026-12-05 00:05 (4 MB), kopie 2 (razem 8 MB)", DiagnosticsFooter.BlockText(snapshot)[3]);
    }

    [Theory]
    [InlineData(512, "512 B")]
    [InlineData(47_104, "46 KB")]
    [InlineData(4_026_532, "3,84 MB")]
    [InlineData(98_566_144, "94 MB")]
    [InlineData(22_978_928_640, "21,4 GB")]
    [InlineData(502_000_000_000, "468 GB")]
    public void SizesUsePolishDecimalComma(long bytes, string expected) => Assert.Equal(expected, DiagnosticsFooter.Size(bytes));

    [Fact]
    public void PairsUseUnitOfLargerValue()
    {
        Assert.Equal("3,1 z 3,7 GB", DiagnosticsFooter.SizePair((long)(3.1 * Gb), (long)(3.7 * Gb)));
        Assert.Equal("612 z 906 MB", DiagnosticsFooter.SizePair(612 * Mb, 906 * Mb));
        Assert.Equal("0,3 z 3,7 GB", DiagnosticsFooter.SizePair(300 * Mb, (long)(3.7 * Gb)));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, "0 s")]
    [InlineData(0, 0, 0, 24, "24 s")]
    [InlineData(0, 0, 2, 46, "2 min 46 s")]
    [InlineData(0, 0, 11, 0, "11 min")]
    [InlineData(0, 11, 59, 30, "11 h 59 min")]
    [InlineData(0, 6, 0, 0, "6 h")]
    [InlineData(1, 0, 30, 0, "1 dzień")]
    [InlineData(1, 3, 0, 0, "1 dzień 3 h")]
    [InlineData(22, 15, 10, 0, "22 dni 15 h")]
    public void DurationsShowTwoLargestUnits(int days, int hours, int minutes, int seconds, string expected) =>
        Assert.Equal(expected, DiagnosticsFooter.Duration(new TimeSpan(days, hours, minutes, seconds)));

    [Theory]
    [InlineData(69, false)]
    [InlineData(70, true)]
    public void TemperatureThreshold(int celsius, bool alert) => Assert.Equal(alert, (Healthy() with { TemperatureC = celsius }).TemperatureAlert);

    [Fact]
    public void StorageThresholdIsTenPercentOrTwoGigabytes()
    {
        Assert.False(Healthy().StorageAlert);
        Assert.True((Healthy() with { Storage = new StorageUsage(StorageKind.Disk, 9 * Gb, 100 * Gb) }).StorageAlert);
        Assert.True((Healthy() with { Storage = new StorageUsage(StorageKind.SdCard, (long)(1.9 * Gb), 10 * Gb) }).StorageAlert);
        Assert.True((Healthy() with { ProcessMemory = 301 * Mb }).ProcessMemoryAlert);
        Assert.False((Healthy() with { SystemUptime = TimeSpan.FromHours(24) }).UptimeAlert);
    }
}

/// <summary>Diagnostyka w maili: linia stanu w powiadomieniach, blok w zestawieniach, zbieranie danych i opóźnienia.</summary>
public sealed class DiagnosticsMailTests : IDisposable
{
    private static readonly SchoolCalendar Calendar = new([]);
    private readonly FakeClock _clock = new(new DateTime(2026, 12, 7, 12, 4, 27));
    private readonly string _appDirectory = Directory.CreateTempSubdirectory("librus-app-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_appDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Katalog tymczasowy.
        }
    }

    private ElementEntity Grade() => new()
    {
        Type = ElementTypes.Grade,
        Key = "k",
        DataJson = FieldJson.Serialize([new Field("Przedmiot", "Matematyka"), new Field("Ocena", "4")]),
        VisibleToParent = true,
        VisibleToStudent = true,
        FirstSeenUtc = _clock.UtcNow.UtcDateTime
    };

    [Fact]
    public void NotificationEndsWithStatusLineAfterVersion()
    {
        var mail = MailTemplates.ForElement(Grade(), ["rodzic@example.com"], _clock, diagnostics: DiagnosticsFooterTests.Healthy());
        var line = DiagnosticsFooter.StatusLineText(DiagnosticsFooterTests.Healthy());

        Assert.EndsWith($"-- {Environment.NewLine}{MailTemplates.FooterText}{Environment.NewLine}{line}{Environment.NewLine}", mail.Body);
        Assert.Contains($"<div>{MailTemplates.FooterText}</div>\n<div style=\"margin:2px 0 0;\">Stan techniczny: ", mail.HtmlBody!.Replace("\r\n", "\n"));
        Assert.EndsWith("</div>\n</div>\n</body>\n</html>\n", mail.HtmlBody!.Replace("\r\n", "\n"));

        var plain = MailTemplates.ForElement(Grade(), ["rodzic@example.com"], _clock);
        Assert.DoesNotContain(DiagnosticsFooter.StatusLabel, plain.Body);
        Assert.DoesNotContain(DiagnosticsFooter.StatusLabel, plain.HtmlBody);
    }

    [Fact]
    public void DigestEndsWithDiagnosticsBlockAfterFooter()
    {
        var digest = DigestBuilder.Build(DigestKind.Afternoon, [], _clock, Calendar);
        var mail = DigestMailTemplates.Build(digest, ["rodzic@example.com"], _clock, Calendar, diagnostics: DiagnosticsFooterTests.Healthy());
        var html = mail.HtmlBody!.Replace("\r\n", "\n");
        var text = mail.Body.Replace("\r\n", "\n");

        Assert.Contains($"{MailTemplates.FooterText}</p>\n<div style=\"margin:8px 0 0;padding:6px 0 0;border-top:1px dashed", html);
        Assert.Contains($"-- \n{MailTemplates.FooterText}\n\nDiagnostyka\nRaspberry Pi (rasp3): ", text);
        Assert.EndsWith("Powiadomienia dziś: 3, wysłane średnio 2 min 21 s po wykryciu, najdłużej 2 min 58 s\n", text);

        var plain = DigestMailTemplates.Build(digest, ["rodzic@example.com"], _clock, Calendar);
        Assert.DoesNotContain(DiagnosticsFooter.BlockTitle, plain.Body);
    }

    [Fact]
    public async Task CollectorReadsSystemProcessDatabaseAndDay()
    {
        var paths = new AppPaths(_appDirectory);
        Directory.CreateDirectory(paths.DataDirectory);
        await using (var db = NotifierDbContext.Create(paths.DatabaseFile))
            await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
        Directory.CreateDirectory(paths.BackupDirectory);
        File.WriteAllBytes(Path.Combine(paths.BackupDirectory, "librus-2026-12-06_0005.db"), new byte[300]);
        File.WriteAllBytes(Path.Combine(paths.BackupDirectory, "librus-2026-12-07_0005.db"), new byte[200]);
        File.WriteAllBytes(Path.Combine(paths.BackupDirectory, "librus-2026-12-07_0006.db.tmp"), new byte[5000]);
        File.WriteAllBytes(Path.Combine(paths.BackupDirectory, "notatka.txt"), new byte[5000]);

        var log = new ListLog();
        var stats = new DailyStats(_clock.Today, new DateTime(2026, 12, 7, 0, 5, 0));
        stats.RecordPing(fullReview: true);
        stats.RecordRequest(AccountKind.Parent, failed: false);
        stats.RecordRequest(AccountKind.Student, failed: true);
        stats.RecordLogin(AccountKind.Parent);
        stats.RecordProblem(new LogEntry(_clock.Now, LogLevel.Error, "Błąd"));
        stats.RecordNotificationDelay(TimeSpan.FromMinutes(1));
        stats.RecordNotificationDelay(TimeSpan.FromMinutes(3));
        int sendingId;
        await using (var db = NotifierDbContext.Create(paths.DatabaseFile))
        {
            var element = Grade();
            db.Elements.Add(element);
            db.Notifications.AddRange(
                new NotificationEntity { Element = element, Group = RecipientGroup.Parents, Status = NotificationStatus.Pending, Attempts = 1 },
                new NotificationEntity { Element = element, Group = RecipientGroup.Student, Status = NotificationStatus.Pending, Attempts = 2 },
                new NotificationEntity { Element = element, Group = RecipientGroup.Parents, Kind = NotificationKind.Removed, Status = NotificationStatus.Pending });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            sendingId = (await db.Notifications.FirstAsync(n => n.Attempts == 2, TestContext.Current.CancellationToken)).Id;
        }
        using var root = FakeSystemRoot.HealthyPi().With("sys/class/thermal/thermal_zone0/temp", "brak\n");
        var collector = new DiagnosticsCollector(paths, _clock, new DateTime(2026, 12, 7, 0, 5, 0), stats, new SystemProbe(root.Root), log);

        DiagnosticsSnapshot snapshot;
        await using (var db = NotifierDbContext.Create(paths.DatabaseFile))
        {
            snapshot = await collector.CaptureAsync(db, sendingId, TestContext.Current.CancellationToken);
            await collector.CaptureAsync(db, sendingId, TestContext.Current.CancellationToken);
        }

        Assert.Equal(_clock.Now, snapshot.CapturedLocal);
        Assert.Equal(Environment.MachineName, snapshot.Host);
        Assert.True(snapshot.RaspberryPi);
        Assert.Null(snapshot.TemperatureC); // nieczytelna wartość jest pomijana
        Assert.Equal(new ThrottleFlags(0), snapshot.Throttle);
        Assert.NotNull(snapshot.Storage);
        Assert.True(snapshot.ProcessMemory > 0);
        Assert.NotNull(snapshot.Runtime);
        Assert.True(snapshot.DatabaseSize > 0);
        Assert.Equal(0, snapshot.DatabaseGrowth);
        Assert.Equal(1, snapshot.Elements);
        Assert.Equal(1, snapshot.FailedQueue); // bez wysyłanego i bez czekającego na pierwszą próbę
        Assert.Equal(new BackupSummary(2, 500, new DateTime(2026, 12, 7, 0, 5, 0), 200), snapshot.Backups);
        Assert.Equal(new DayActivity(1, 2, 1, 1, 1, 0, 2, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(3)), snapshot.Day);
        Assert.Equal(new TimeSpan(11, 59, 27), snapshot.ProcessRunning);
        // Nieudany odczyt trafia do logu raz na proces.
        Assert.Single(log.Messages(LogLevel.Warning), m => m.Contains("temperatura procesora"));
    }

    [Fact]
    public async Task NotificationsCarryStatusLineAndRecordDelay()
    {
        using var h = new CycleHarness();
        await h.BaselineAsync();
        var paths = new AppPaths(_appDirectory);
        using var root = FakeSystemRoot.HealthyPi();
        var collector = new DiagnosticsCollector(paths, h.Clock, h.Clock.Now, h.Stats, new SystemProbe(root.Root), h.Log);
        var dispatcher = new NotificationDispatcher(h.Mail, [CycleHarness.ParentAddress], [CycleHarness.StudentAddress], h.Admin, h.Clock, h.Log, h.Stats,
            diagnostics: collector);
        var cycle = new NotifierCycle([h.Parent, h.Student], h.Db.Create, dispatcher, h.Mail, h.Admin, h.Clock, h.Log, h.Stats, true);
        h.Parent.Lists[ModuleKind.Announcements].Add(Items.Announcement("Zebranie"));

        await cycle.RunAsync(forceFullReview: true, CancellationToken.None);

        var mail = Assert.Single(h.ParentMails);
        Assert.Contains("Stan techniczny: ", mail.Body);
        Assert.Contains(" · CPU 49 °C · zasilanie OK · dysk ", mail.Body);
        Assert.Contains(" · błędy dziś 0", mail.Body);
        Assert.Equal(h.Mail.Sent.Count(m => m.Subject.Contains("Zebranie")), h.Stats.Snapshot().NotificationDelays.Count);
    }

    [Fact]
    public async Task DigestCarriesDiagnosticsBlock()
    {
        using var database = new TestDatabase();
        await using (var db = database.Create())
        {
            var fetched = _clock.UtcNow.UtcDateTime;
            foreach (var account in new[] { AccountKind.Parent, AccountKind.Student })
                db.Baselines.Add(new BaselineEntity { Account = account, Module = ModuleKind.Schedule, CompletedUtc = fetched, LastFetchUtc = fetched });
            db.Elements.Add(DigestElements.Schedule("2026-12-09", "Kartkówka", "Język angielski", "3", "X"));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        _clock.SetLocal(new DateTime(2026, 12, 7, 15, 0, 0));
        var log = new ListLog();
        var mails = new FakeMailSender();
        var stats = new DailyStats(_clock.Today, new DateTime(2026, 12, 7, 0, 5, 0));
        var admin = new AdminReporter(mails, [CycleHarness.AdminAddress], log, stats);
        using var root = FakeSystemRoot.HealthyPi();
        var collector = new DiagnosticsCollector(new AppPaths(_appDirectory), _clock, new DateTime(2026, 12, 7, 0, 5, 0), stats, new SystemProbe(root.Root), log);
        var service = new DigestService(mails, ["rodzic@example.com"], [], database.Create, Calendar, _clock, log, admin, stats, collector);

        await service.RunDueAsync(CancellationToken.None);

        var digest = Assert.Single(mails.Sent);
        Assert.Contains("\nDiagnostyka\nRaspberry Pi (", digest.Body.Replace("\r\n", "\n"));
        Assert.Contains("Proces: od 00:05 (14 h 55 min)", digest.Body);
        Assert.Contains("Powiadomienia dziś: 0", digest.Body);
        Assert.Contains(DiagnosticsFooter.BlockTitle, digest.HtmlBody);
    }
}
