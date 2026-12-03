using System.Diagnostics;
using System.Globalization;
using LibrusNotifier.Logging;
using Microsoft.Data.Sqlite;

namespace LibrusNotifier.Data;

/// <summary>Vacuum wykonany.</summary>
public sealed record VacuumDone(DateOnly Day, long SizeBefore, long SizeAfter, TimeSpan Duration)
{
    /// <summary>Ile bajtów zwolniono (ujemne, gdy plik urósł).</summary>
    public long Freed => SizeBefore - SizeAfter;

    public string DurationText => string.Create(CultureInfo.InvariantCulture, $"{Duration.TotalSeconds:0.##} s");
}

/// <summary>Vacuum nie powiódł się: brak pliku bazy, błąd SQLite albo dostępu do pliku.</summary>
public sealed record VacuumFailed(DateOnly Day, string Error);

/// <summary>Wynik vacuum bazy; trafia na koniec podsumowania dnia dla administratorów.</summary>
public union VacuumReport(VacuumDone, VacuumFailed)
{
    public DateOnly Day => this switch
    {
        VacuumDone done => done.Day,
        VacuumFailed failed => failed.Day
    };
}

/// <summary>
/// Vacuum bazy (zwolnienie miejsca po usuniętych danych) na zakończenie działania, w dni roku podzielne przez
/// <see cref="DayOfYearDivisor"/> (10., 20., 30. … dzień roku).
/// </summary>
public static class DatabaseVacuum
{
    public const int DayOfYearDivisor = 10;

    public static bool IsDue(DateOnly day) => day.DayOfYear % DayOfYearDivisor == 0;

    /// <summary>
    /// Wykonuje vacuum, jeśli dla danego dnia jest zaplanowane. Baza nie może być w tym czasie otwarta przez inne połączenie.
    /// Błąd trafia do logu i do raportu; aplikacja działa dalej.
    /// </summary>
    /// <returns><c>null</c>, gdy vacuum nie jest zaplanowany na ten dzień.</returns>
    public static VacuumReport? RunIfDue(DateOnly day, string databaseFile, IAppLog log)
    {
        if (!IsDue(day)) return null;

        var started = Stopwatch.GetTimestamp();
        try
        {
            if (!File.Exists(databaseFile))
            {
                log.Warn("Vacuum bazy pominięty: brak pliku bazy.");
                return new VacuumFailed(day, "brak pliku bazy");
            }
            var before = new FileInfo(databaseFile).Length;
            Vacuum(databaseFile);
            var done = new VacuumDone(day, before, new FileInfo(databaseFile).Length, Stopwatch.GetElapsedTime(started));
            log.Info($"Vacuum bazy: {ByteSize.Format(done.SizeBefore)} → {ByteSize.Format(done.SizeAfter)} w {done.DurationText}.");
            return done;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            log.Error($"Vacuum bazy nie powiódł się: {e.Message}");
            return new VacuumFailed(day, e.Message);
        }
    }

    private static void Vacuum(string databaseFile)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = databaseFile, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "VACUUM";
        command.ExecuteNonQuery();
    }
}
