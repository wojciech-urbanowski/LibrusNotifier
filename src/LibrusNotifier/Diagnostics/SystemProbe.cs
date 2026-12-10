using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LibrusNotifier.Diagnostics;

/// <summary>
/// Flagi firmware Raspberry Pi z <c>get_throttled</c>: bity 0-3 to stan bieżący (niedobór napięcia, ograniczona częstotliwość,
/// dławienie, miękki limit temperatury), bity 16-19 to te same zdarzenia „od startu systemu”.
/// </summary>
public readonly record struct ThrottleFlags(int Value)
{
    private const int UnderVoltageNow = 1 << 0;
    private const int ThrottlingNow = (1 << 1) | (1 << 2) | (1 << 3);
    private const int UnderVoltageSinceBoot = 1 << 16;
    private const int ThrottlingSinceBoot = (1 << 17) | (1 << 18) | (1 << 19);

    /// <summary>Niedobór napięcia teraz albo od startu systemu.</summary>
    public bool UnderVoltage => (Value & (UnderVoltageNow | UnderVoltageSinceBoot)) != 0;

    public bool UnderVoltageNowActive => (Value & UnderVoltageNow) != 0;

    /// <summary>Ograniczenie taktowania (częstotliwość, dławienie, limit temperatury) teraz albo od startu systemu.</summary>
    public bool Throttling => (Value & (ThrottlingNow | ThrottlingSinceBoot)) != 0;

    public bool ThrottlingNowActive => (Value & ThrottlingNow) != 0;

    /// <summary>Wartość z <c>get_throttled</c> (szesnastkowo, z „0x” albo bez) lub z <c>vcgencmd get_throttled</c> („throttled=0x50000”).</summary>
    public static ThrottleFlags? Parse(string? text)
    {
        if (text is null) return null;
        var value = text.Trim();
        var eq = value.IndexOf('=');
        if (eq >= 0) value = value[(eq + 1)..].Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value[2..];
        return int.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var flags)
            ? new ThrottleFlags(flags)
            : throw new FormatException($"Nieoczekiwana wartość get_throttled: „{text.Trim()}”.");
    }
}

public sealed record LoadAverage(double One, double Five, double Fifteen);

/// <summary>Pamięć systemu: dostępna (MemAvailable) i całkowita, w bajtach.</summary>
public sealed record MemoryUsage(long Available, long Total);

public enum StorageKind
{
    Disk,
    SdCard
}

/// <summary>Miejsce na systemie plików z danymi aplikacji, w bajtach.</summary>
public sealed record StorageUsage(StorageKind Kind, long Free, long Total);

/// <summary>
/// Odczyty stanu systemu z plików Linuksa (<c>/proc</c>, <c>/sys</c>) względem katalogu głównego <paramref name="root"/> (w testach
/// katalog z przygotowanymi plikami). Brak pliku to brak danej (<c>null</c>), np. poza Raspberry Pi albo na Windows; inne błędy
/// (uprawnienia, nieczytelna zawartość) są zgłaszane wyjątkiem, który obsługuje <see cref="DiagnosticsCollector"/>.
/// </summary>
/// <param name="root">Katalog główny; <c>null</c> - system bez tych plików (Windows), wszystkie odczyty są puste.</param>
/// <param name="throttledCommand">Zapasowe źródło flag zasilania, gdy firmware nie udostępnia pliku <c>get_throttled</c>.</param>
public sealed class SystemProbe(string? root, Func<string?>? throttledCommand = null)
{
    private const string ThrottledFile = "get_throttled";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);
    private bool _commandFailed;
    private bool _throttledFileSearched;
    private string? _throttledFile;

    /// <summary>Odczyty systemu, na którym działa aplikacja (na Windows puste).</summary>
    public static SystemProbe Current { get; } = OperatingSystem.IsLinux() ? new SystemProbe("/", RunVcgencmd) : new SystemProbe(null);

    /// <summary>Model z drzewa urządzeń, np. „Raspberry Pi 4 Model B Rev 1.4”.</summary>
    public string? Model() => Read("proc/device-tree/model")?.TrimEnd('\0', '\n', ' ');

    public bool IsRaspberryPi() => Model()?.Contains("Raspberry Pi", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Temperatura procesora w stopniach Celsjusza (zaokrąglona), z tysięcznych stopnia w <c>thermal_zone0</c>.</summary>
    public int? TemperatureC()
    {
        var text = Read("sys/class/thermal/thermal_zone0/temp");
        if (text is null) return null;
        return long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var milli)
            ? (int)Math.Round(milli / 1000.0, MidpointRounding.AwayFromZero)
            : throw new FormatException($"Nieoczekiwana temperatura: „{text.Trim()}”.");
    }

    /// <summary>
    /// Flagi zasilania z pliku firmware (na Raspberry Pi 4 <c>/sys/devices/platform/soc/soc:firmware/get_throttled</c>; szukany jest każdy
    /// węzeł <c>/sys/devices/platform/*/*firmware</c>); gdy go nie ma lub nie wolno go czytać, z polecenia <c>vcgencmd get_throttled</c>
    /// (tylko na Raspberry Pi).
    /// </summary>
    public ThrottleFlags? Throttle()
    {
        if (root is null) return null;
        string? text = null;
        try
        {
            if (!_throttledFileSearched)
            {
                _throttledFile = FindThrottledFile();
                _throttledFileSearched = true;
            }
            text = _throttledFile is { } file ? File.ReadAllText(file) : null;
        }
        catch (UnauthorizedAccessException)
        {
            // Spróbujemy polecenia.
        }
        if (text is null && throttledCommand is not null && !_commandFailed && IsRaspberryPi())
        {
            text = throttledCommand();
            _commandFailed = text is null;
        }
        return ThrottleFlags.Parse(text);
    }

    private string? FindThrottledFile()
    {
        var platform = Path.Combine(root!, "sys", "devices", "platform");
        if (!Directory.Exists(platform)) return null;
        return Directory.EnumerateDirectories(platform)
            .SelectMany(bus => Directory.EnumerateDirectories(bus, "*firmware"))
            .Select(dir => Path.Combine(dir, ThrottledFile))
            .FirstOrDefault(File.Exists);
    }

    public LoadAverage? Load()
    {
        var text = Read("proc/loadavg");
        if (text is null) return null;
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) throw new FormatException($"Nieoczekiwana zawartość loadavg: „{text.Trim()}”.");
        return new LoadAverage(Number(parts[0]), Number(parts[1]), Number(parts[2]));
    }

    public MemoryUsage? Memory()
    {
        var text = Read("proc/meminfo");
        if (text is null) return null;
        long? total = null, available = null;
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) total = Kilobytes(line);
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) available = Kilobytes(line);
        }
        return total is { } t && available is { } a ? new MemoryUsage(a, t) : throw new FormatException("W meminfo brak MemTotal lub MemAvailable.");
    }

    /// <summary>Czas od startu systemu (<c>/proc/uptime</c>).</summary>
    public TimeSpan? Uptime()
    {
        var text = Read("proc/uptime");
        if (text is null) return null;
        return TimeSpan.FromSeconds(Number(text.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]));
    }

    /// <summary>
    /// Rodzaj nośnika z danymi: urządzenie systemu plików (najdłuższy pasujący punkt montowania w <c>/proc/mounts</c>) <c>/dev/mmcblk…</c>
    /// to karta SD, każde inne (np. dysk SSD na USB, a także cały Windows) to dysk.
    /// </summary>
    /// <param name="path">Pełna ścieżka katalogu (jak w <see cref="AppPaths"/>).</param>
    public StorageKind StorageKindOf(string path)
    {
        var text = Read("proc/mounts");
        if (text is null) return StorageKind.Disk;
        var full = path.Replace('\\', '/');
        string? device = null;
        var best = -1;
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split(' ');
            if (parts.Length < 2) continue;
            var mount = Unescape(parts[1]);
            var prefix = mount.EndsWith('/') ? mount : mount + "/";
            if ((full == mount || full.StartsWith(prefix, StringComparison.Ordinal)) && mount.Length > best)
            {
                best = mount.Length;
                device = parts[0];
            }
        }
        return device?.StartsWith("/dev/mmcblk", StringComparison.Ordinal) == true ? StorageKind.SdCard : StorageKind.Disk;
    }

    private string? Read(string relative)
    {
        if (root is null) return null;
        var path = Path.Combine(root, relative);
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new FormatException($"Nieoczekiwana liczba: „{text}”.");

    private static long Kilobytes(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var kb)
            ? kb * 1024
            : throw new FormatException($"Nieoczekiwana linia meminfo: „{line.Trim()}”.");
    }

    /// <summary>Punkty montowania w <c>/proc/mounts</c> mają spacje i inne znaki zapisane ósemkowo, np. <c>\040</c>.</summary>
    private static string Unescape(string text)
    {
        if (!text.Contains('\\')) return text;
        var result = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 3 < text.Length && text.Substring(i + 1, 3) is var octal && octal.All(c => c is >= '0' and <= '7'))
            {
                result.Append((char)Convert.ToInt32(octal, 8));
                i += 3;
            }
            else
            {
                result.Append(text[i]);
            }
        }
        return result.ToString();
    }

    /// <summary><c>vcgencmd get_throttled</c> z limitem czasu; brak programu lub błąd to <c>null</c>.</summary>
    private static string? RunVcgencmd()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("vcgencmd", "get_throttled")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            });
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(CommandTimeout))
            {
                process.Kill();
                return null;
            }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
