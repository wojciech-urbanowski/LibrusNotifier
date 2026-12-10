using System.Globalization;
using System.Net;
using System.Text;
using LibrusNotifier.Diagnostics;

namespace LibrusNotifier.Mail;

/// <summary>
/// Diagnostyka w stopce maila. Powiadomienia mają jedną linię „Stan techniczny: rasp3 · CPU 49 °C · …” (<see cref="StatusLineHtml"/>),
/// zestawienia blok „Diagnostyka” z wierszami Raspberry Pi, Proces, Baza, Dziś i Powiadomienia dziś (<see cref="BlockHtml"/>).
/// Wartość ponad progiem (<see cref="DiagnosticsThresholds"/>) jest w HTML-u pomarańczowa i pogrubiona, a w wersji tekstowej ma dopisek „(!)”;
/// w linii stanu dochodzą wtedy pozycje, których normalnie w niej nie ma (mało wolnej pamięci, restart systemu, kolejka).
/// Wartości, których nie odczytano, są pomijane. Liczby mają przecinek dziesiętny, jak średnie ocen.
/// </summary>
public static class DiagnosticsFooter
{
    public const string StatusLabel = "Stan techniczny";
    public const string BlockTitle = "Diagnostyka";
    public const string AlertMark = " (!)";
    public const string AlertStyle = "color:#c4570f;font-weight:600;";

    private const string StatusSeparator = " · ";
    private const string BlockStyle = "margin:8px 0 0;padding:6px 0 0;border-top:1px dashed rgba(128,128,128,0.4);font-size:12px;color:#777777;";

    private static readonly NumberFormatInfo Comma = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "" };

    /// <summary>Fragment pozycji; <see cref="Alert"/> - wartość ponad progiem.</summary>
    private readonly record struct Segment(string Text, bool Alert = false);

    // ---------- linia stanu (powiadomienia) ----------

    public static string StatusLineText(DiagnosticsSnapshot snapshot) =>
        $"{StatusLabel}: " + string.Join(StatusSeparator, StatusItems(snapshot).Select(ItemText));

    public static string StatusLineHtml(DiagnosticsSnapshot snapshot) =>
        $"{StatusLabel}: " + string.Join(StatusSeparator, StatusItems(snapshot).Select(ItemHtml));

    private static List<Segment[]> StatusItems(DiagnosticsSnapshot s)
    {
        var items = new List<Segment[]> { Plain(s.Host) };
        if (s.TemperatureC is { } temperature) items.Add(Labeled("CPU", Temperature(temperature), s.TemperatureAlert));
        if (s.Throttle is { } flags)
        {
            items.Add(Labeled("zasilanie", Power(flags), s.PowerAlert));
            if (flags.Throttling) items.Add(Whole(Throttling(flags)));
        }
        if (s.Storage is { } storage)
            items.Add([new($"{StorageName(storage.Kind)} "), new(Percent(storage.Free, storage.Total), s.StorageAlert), new($" {FreeAdjective(storage.Kind)}")]);
        if (s.DatabaseSize is { } database) items.Add(Plain($"baza {Size(database)}"));
        if (s.ProcessMemory is { } processMemory) items.Add(Labeled("proces", Size(processMemory), s.ProcessMemoryAlert));
        items.Add(Labeled("błędy dziś", Count(s.Day.Errors), s.ErrorsAlert));
        if (s is { MemoryAlert: true, Memory: { } memory }) items.Add(Whole($"RAM wolne {SizePair(memory.Available, memory.Total)}"));
        if (s is { UptimeAlert: true, SystemUptime: { } uptime }) items.Add(Whole($"restart systemu {Duration(uptime)} temu"));
        if (s is { QueueAlert: true, FailedQueue: { } queue }) items.Add(Whole($"w kolejce {Count(queue)}"));
        return items;
    }

    // ---------- blok (zestawienia) ----------

    /// <summary>Blok „Diagnostyka” pod stopką zestawienia: przerywana kreska, tytuł i wiersze „Etykieta: pozycja, pozycja, …”.</summary>
    public static string BlockHtml(DiagnosticsSnapshot snapshot)
    {
        var html = new StringBuilder();
        html.AppendLine($"<div style=\"{BlockStyle}\">")
            .AppendLine($"<div style=\"font-weight:600;\">{BlockTitle}</div>");
        foreach (var (label, items) in BlockRows(snapshot))
            html.AppendLine($"<div style=\"margin:2px 0 0;\"><span style=\"font-weight:600;\">{Encode(label)}:</span> " +
                            string.Join(", ", items.Select(ItemHtml)) + "</div>");
        html.AppendLine("</div>");
        return html.ToString();
    }

    /// <summary>Wiersze bloku w wersji tekstowej: tytuł i „Etykieta: pozycja, pozycja, …”.</summary>
    public static IReadOnlyList<string> BlockText(DiagnosticsSnapshot snapshot) =>
        [BlockTitle, .. BlockRows(snapshot).Select(row => $"{row.Label}: " + string.Join(", ", row.Items.Select(ItemText)))];

    private static List<(string Label, List<Segment[]> Items)> BlockRows(DiagnosticsSnapshot s)
    {
        var rows = new List<(string, List<Segment[]>)>();

        var machine = new List<Segment[]>();
        if (s.TemperatureC is { } temperature) machine.Add(Labeled("CPU", Temperature(temperature), s.TemperatureAlert));
        if (s.Throttle is { } flags)
        {
            machine.Add(Labeled("zasilanie", Power(flags), s.PowerAlert));
            if (flags.Throttling) machine.Add(Whole(Throttling(flags)));
        }
        if (s.Load is { } load) machine.Add(Plain($"obciążenie {Decimal(load.One)} / {Decimal(load.Five)} / {Decimal(load.Fifteen)}"));
        if (s.Memory is { } memory) machine.Add(Labeled("RAM wolne", SizePair(memory.Available, memory.Total), s.MemoryAlert));
        if (s.Storage is { } storage)
            machine.Add(Labeled($"{StorageName(storage.Kind)} wolne",
                $"{SizePair(storage.Free, storage.Total)} ({Percent(storage.Free, storage.Total)})", s.StorageAlert));
        if (s.SystemUptime is { } uptime) machine.Add(Labeled("system działa", Duration(uptime), s.UptimeAlert));
        if (machine.Count > 0) rows.Add(($"{(s.RaspberryPi ? "Raspberry Pi" : "Komputer")} ({s.Host})", machine));

        var process = new List<Segment[]> { Plain($"od {s.ProcessStartedLocal:HH:mm} ({Duration(s.ProcessRunning)})") };
        if (s.ProcessMemory is { } processMemory)
            process.Add([new("pamięć "), new(Size(processMemory), s.ProcessMemoryAlert),
                new(s.ManagedHeap is { } heap ? $" (sterta {Size(heap)})" : "")]);
        if (s.ProcessorTime is { } cpu) process.Add(Plain($"CPU {Duration(cpu)}"));
        if (s.Runtime is { } runtime) process.Add(Plain(runtime));
        rows.Add(("Proces", process));

        var database = new List<Segment[]>();
        if (s.DatabaseSize is { } size)
            database.Add(Plain(Size(size) + (s.DatabaseGrowth is { } growth ? $" ({Signed(growth)} dziś)" : "")));
        if (s.Elements is { } elements) database.Add(Plain($"elementy {Count(elements)}"));
        if (s.FailedQueue is { } queue) database.Add(Labeled("w kolejce", Count(queue), s.QueueAlert));
        if (s.Backups is { } backups)
        {
            if (backups is { Count: > 0, NewestLocal: { } newest })
            {
                var when = DateOnly.FromDateTime(newest) == DateOnly.FromDateTime(s.CapturedLocal) ? $"{newest:HH:mm}" : $"{newest:yyyy-MM-dd HH:mm}";
                database.Add(Plain($"kopia z {when} ({Size(backups.NewestSize)})"));
                database.Add(Plain($"kopie {Count(backups.Count)} (razem {Size(backups.TotalSize)})"));
            }
            else
            {
                database.Add(Plain("brak kopii"));
            }
        }
        if (database.Count > 0) rows.Add(("Baza", database));

        var day = s.Day;
        rows.Add(("Dziś",
        [
            Plain($"pingi {Count(day.Pings)}"), Plain($"żądania {Count(day.Requests)} (nieudane {Count(day.FailedRequests)})"),
            Plain($"logowania {Count(day.Logins)}"), Labeled("błędy", Count(day.Errors), s.ErrorsAlert), Plain($"ostrzeżenia {Count(day.Warnings)}")
        ]));

        rows.Add(("Powiadomienia dziś", day.Notifications switch
        {
            0 => [Plain("0")],
            1 => [Plain("1"), [new("wysłane "), new(Duration(day.MaxDelay), s.DelayAlert), new(" po wykryciu")]],
            _ => [Plain(Count(day.Notifications)), Plain($"wysłane średnio {Duration(day.AverageDelay)} po wykryciu"),
                Labeled("najdłużej", Duration(day.MaxDelay), s.DelayAlert)]
        }));
        return rows;
    }

    // ---------- składanie ----------

    private static Segment[] Plain(string text) => [new(text)];

    private static Segment[] Whole(string text) => [new(text, true)];

    private static Segment[] Labeled(string label, string value, bool alert) => [new(label + " "), new(value, alert)];

    private static string ItemText(Segment[] item) => string.Concat(item.Select(s => s.Alert ? s.Text + AlertMark : s.Text));

    /// <summary>Pozycja się nie łamie (łamią się odstępy między pozycjami), więc „49 °C” czy „karta SD 74% wolna” zostają w jednej linii.</summary>
    private static string ItemHtml(Segment[] item) =>
        "<span style=\"white-space:nowrap;\">" +
        string.Concat(item.Select(s => s.Alert ? $"<span style=\"{AlertStyle}\">{Encode(s.Text)}</span>" : Encode(s.Text))) + "</span>";

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    // ---------- formaty ----------

    private static string Power(ThrottleFlags flags) =>
        !flags.UnderVoltage ? "OK" : flags.UnderVoltageNowActive ? "niedobór napięcia teraz" : "niedobór napięcia od startu";

    private static string Throttling(ThrottleFlags flags) =>
        flags.ThrottlingNowActive ? "ograniczenie taktowania teraz" : "ograniczenie taktowania od startu";

    private static string StorageName(StorageKind kind) => kind == StorageKind.SdCard ? "karta SD" : "dysk";

    private static string FreeAdjective(StorageKind kind) => kind == StorageKind.SdCard ? "wolna" : "wolny";

    private static string Temperature(int celsius) => $"{Count(celsius)} °C";

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Decimal(double value) => value.ToString("0.00", Comma);

    internal static string Percent(long part, long total) =>
        total <= 0 ? "0%" : $"{Math.Round(part * 100.0 / total, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)}%";

    private enum Unit
    {
        B,
        KB,
        MB,
        GB
    }

    private static Unit UnitFor(long bytes) => bytes switch
    {
        < 1024 => Unit.B,
        < 1024 * 1024 => Unit.KB,
        < 1024L * 1024 * 1024 => Unit.MB,
        _ => Unit.GB
    };

    /// <summary>Liczba w jednostce: GB z jednym miejscem po przecinku (od 100 GB całe), MB z dwoma do 10 MB, potem całe; KB i B całe.</summary>
    private static string Scaled(long bytes, Unit unit)
    {
        var value = bytes / Math.Pow(1024, (int)unit);
        var format = unit switch
        {
            Unit.GB => value < 100 ? "0.#" : "0",
            Unit.MB => value < 10 ? "0.##" : "0",
            _ => "0"
        };
        return value.ToString(format, Comma);
    }

    /// <summary>Rozmiar w czytelnej jednostce, np. „3,84 MB”, „94 MB”, „46 KB”, „21,4 GB”.</summary>
    internal static string Size(long bytes)
    {
        var unit = UnitFor(bytes);
        return $"{Scaled(bytes, unit)} {unit}";
    }

    /// <summary>Dwie wielkości w jednostce większej, np. „3,1 z 3,7 GB”.</summary>
    internal static string SizePair(long part, long total)
    {
        var unit = UnitFor(Math.Max(part, total));
        return $"{Scaled(part, unit)} z {Scaled(total, unit)} {unit}";
    }

    private static string Signed(long bytes) => bytes >= 0 ? "+" + Size(bytes) : "-" + Size(-bytes);

    /// <summary>„22 dni 15 h”, „1 dzień”, „11 h 59 min”, „2 min 46 s”, „24 s”; dwie największe jednostki, bez zerowej drugiej.</summary>
    internal static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        static string Pair(string first, int second, string unit) => second == 0 ? first : $"{first} {second} {unit}";
        if (span.Days >= 1) return Pair(span.Days == 1 ? "1 dzień" : $"{span.Days} dni", span.Hours, "h");
        if (span.TotalHours >= 1) return Pair($"{span.Hours} h", span.Minutes, "min");
        if (span.TotalMinutes >= 1) return Pair($"{span.Minutes} min", span.Seconds, "s");
        return $"{span.Seconds} s";
    }
}
