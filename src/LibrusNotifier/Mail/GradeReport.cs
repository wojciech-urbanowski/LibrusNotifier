using System.Globalization;
using LibrusNotifier.Data;
using LibrusNotifier.Librus;
using LibrusNotifier.Processing;

namespace LibrusNotifier.Mail;

/// <summary>Wiersz raportu ocen z przedmiotu.</summary>
/// <param name="Date">Data oceny (<c>rrrr-mm-dd</c>, gdy da się ją odczytać, inaczej tekst z Librusa).</param>
/// <param name="InAverage">Czy ocena wchodzi do średniej ważonej (<see cref="GradeAverage"/>); ocena spoza średniej ma w raporcie „-” zamiast wagi.</param>
/// <param name="IsCurrent">Ocena, której dotyczy powiadomienie.</param>
public sealed record GradeReportRow(string Date, string Mark, string Category, string Weight, bool InAverage, bool IsCurrent);

/// <summary>
/// Raport pod powiadomieniem o nowej ocenie: oceny z tego samego przedmiotu i semestru, od najnowszej do najstarszej
/// (po dacie oceny, przy tej samej dacie – od ostatnio wykrytej).
/// </summary>
/// <param name="Semester">Semestr nowej oceny (1 albo 2); <c>null</c>, gdy go nie ma w danych oceny.</param>
/// <param name="Average">Średnia ważona ocen z raportu (<see cref="GradeAverage"/>); <c>null</c>, gdy żadna nie wchodzi do średniej.</param>
/// <param name="PreviousAverage">Średnia ważona bez oceny z powiadomienia (czyli sprzed niej); <c>null</c>, gdy bez niej nie ma ocen w średniej.</param>
public sealed record GradeReport(string Subject, int? Semester, IReadOnlyList<GradeReportRow> Rows, decimal? Average = null, decimal? PreviousAverage = null)
{
    /// <summary>Czy ocena z powiadomienia wchodzi do średniej (od tego zależy opis przy średniej).</summary>
    public bool CurrentInAverage => Rows.Any(r => r.IsCurrent && r.InAverage);

    /// <param name="current">Ocena, której dotyczy powiadomienie; jest w raporcie zawsze, także gdy brak jej na liście <paramref name="grades"/>.</param>
    /// <param name="grades">Oceny z tego przedmiotu i okresu (wybór: <see cref="GradeHistory.ForSubject"/>).</param>
    /// <returns><c>null</c>, gdy ocena nie ma przedmiotu.</returns>
    public static GradeReport? Build(ElementEntity current, IEnumerable<ElementEntity> grades)
    {
        var currentFields = TrackedElements.Fields(current);
        var subject = currentFields.GetValueOrDefault("Przedmiot", "");
        if (subject.Length == 0) return null;

        var all = grades.Where(g => g.Key != current.Key).Append(current)
            .Select(g => (Element: g, Fields: TrackedElements.Fields(g)))
            .Select(x => (x.Element, x.Fields, Entry: GradeAverage.Entry.From(x.Fields), IsCurrent: x.Element.Key == current.Key))
            .ToList();
        var rows = all
            .Select(x => (x.Element, x.Fields, x.Entry, x.IsCurrent,
                Date: TrackedElements.TryGetDate(ElementTypes.Grade, x.Fields, out var date) ? date : (DateOnly?)null))
            .OrderByDescending(x => x.Date ?? DateOnly.MinValue)
            .ThenByDescending(x => x.Element.FirstSeenUtc)
            .ThenByDescending(x => x.Element.Id)
            .Select(x => new GradeReportRow(
                x.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? x.Fields.GetValueOrDefault("Data", ""),
                x.Fields.GetValueOrDefault("Ocena", ""),
                x.Fields.GetValueOrDefault("Kategoria", ""),
                x.Fields.GetValueOrDefault("Waga", ""),
                GradeAverage.IsIncluded(x.Entry),
                x.IsCurrent))
            .ToList();
        return new GradeReport(subject, GradeTerm.Of(currentFields).Semester, rows,
            GradeAverage.Of(all.Select(x => x.Entry)),
            GradeAverage.Of(all.Where(x => !x.IsCurrent).Select(x => x.Entry)));
    }
}
