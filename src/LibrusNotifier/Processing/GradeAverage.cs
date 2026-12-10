using System.Globalization;

namespace LibrusNotifier.Processing;

/// <summary>
/// Średnia ważona ocen, liczona tak jak domyślnie w Librusie: suma (wartość × waga) / suma wag. Do średniej wchodzi ocena
/// oznaczona w Librusie jako liczona do średniej, z wagą większą od zera i wartością ze skali 1 - 6; plus przy cyfrze dodaje 0,5
/// („5+” = 5,5), minus odejmuje 0,25 („5-” = 4,75). Same znaki „+” i „-”, oznaczenia spoza skali (np. „nb”, „np”, „zw”)
/// i oceny opisowe do średniej nie wchodzą. Średnia jest pokazywana z dwoma miejscami po przecinku (połówki w górę).
/// </summary>
public static class GradeAverage
{
    /// <summary>Ocena w postaci potrzebnej do średniej: pola „Ocena”, „Waga” i „Liczona do średniej” z Librusa.</summary>
    public readonly record struct Entry(string? Mark, string? Weight, bool Counts)
    {
        /// <summary>Pola oceny z bazy; brak pola „Liczona do średniej” znaczy „tak” (tak jak w raporcie ocen).</summary>
        public static Entry From(IReadOnlyDictionary<string, string> fields) =>
            new(fields.GetValueOrDefault("Ocena"), fields.GetValueOrDefault("Waga"), fields.GetValueOrDefault("Liczona do średniej", "tak") != "nie");
    }

    /// <summary>Wartość oceny do średniej: „5” = 5, „5+” = 5,5, „5-” = 4,75; <c>null</c> dla oznaczeń spoza skali 1 - 6.</summary>
    public static decimal? ValueOf(string? mark)
    {
        var text = mark?.Trim();
        if (string.IsNullOrEmpty(text) || text[0] is < '1' or > '6' || text.Length > 2) return null;
        decimal digit = text[0] - '0';
        if (text.Length == 1) return digit;
        if (text[1] == '+') return digit + 0.5m;
        return IsMinus(text[1]) ? digit - 0.25m : null;
    }

    /// <summary>Czy ocena wchodzi do średniej (liczona do średniej, waga większa od zera, wartość ze skali).</summary>
    public static bool IsIncluded(Entry entry) => TryTerm(entry, out _, out _);

    /// <summary>Średnia ważona; <c>null</c>, gdy żadna ocena nie wchodzi do średniej.</summary>
    public static decimal? Of(IEnumerable<Entry> entries)
    {
        decimal sum = 0, weights = 0;
        foreach (var entry in entries)
        {
            if (!TryTerm(entry, out var value, out var weight)) continue;
            sum += value * weight;
            weights += weight;
        }
        return weights > 0 ? sum / weights : null;
    }

    /// <summary>Zaokrąglenie do dwóch miejsc, połówki w górę (5,625 → 5,63), tak jak średnia jest pokazywana w mailach.</summary>
    public static decimal Round(decimal average) => Math.Round(average, 2, MidpointRounding.AwayFromZero);

    /// <summary>Średnia do maila: dwa miejsca po przecinku dziesiętnym, np. „5,61”.</summary>
    public static string Format(decimal average) =>
        Round(average).ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    private static bool TryTerm(Entry entry, out decimal value, out decimal weight)
    {
        value = 0;
        weight = 0;
        if (!entry.Counts || ValueOf(entry.Mark) is not { } markValue) return false;
        if (!decimal.TryParse(entry.Weight?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0) return false;
        value = markValue;
        weight = parsed;
        return true;
    }

    // Librus zapisuje minus zwykłym myślnikiem, ale tolerujemy też minus matematyczny i półpauzę (jak GradePalette).
    private static bool IsMinus(char c) => c is '-' or '−' or '–' or '‐';
}
