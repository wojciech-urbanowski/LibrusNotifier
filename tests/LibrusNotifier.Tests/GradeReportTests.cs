using LibrusNotifier.Data;
using LibrusNotifier.Librus;
using LibrusNotifier.Mail;
using LibrusNotifier.Processing;

namespace LibrusNotifier.Tests;

public sealed class GradePaletteTests
{
    [Theory]
    [InlineData("6", "#57cf7f")]
    [InlineData("5", "#8fe0a1")]
    [InlineData("4", "#cdeccf")]
    [InlineData("3", "#fff0a8")]
    [InlineData("2", "#ffc78a")]
    [InlineData("1", "#f28b82")]
    [InlineData("+", "#8fdcc9")]
    [InlineData("-", "#f9a986")]
    public void EachMarkHasItsOwnColor(string mark, string expected) => Assert.Equal(expected, GradePalette.Background(mark));

    [Fact]
    public void ColorsAreDistinctAndEveryClassIsColored()
    {
        var colors = GradePalette.Classes.Select(c => GradePalette.Background(c)).ToList();
        Assert.All(colors, color => Assert.NotNull(color));
        Assert.Equal(colors.Count, colors.Distinct().Count());
    }

    [Theory]
    [InlineData("4+", "4")]
    [InlineData("3-", "3")]
    [InlineData("6-", "6")]
    [InlineData("1+", "1")]
    [InlineData(" 5 ", "5")]
    [InlineData("3\u2212", "3")] // minus matematyczny
    [InlineData("\u2212", "-")]
    [InlineData("\u2013", "-")]
    public void PlusAndMinusAfterDigitKeepsTheDigitColor(string mark, string sameAs) =>
        Assert.Equal(GradePalette.Background(sameAs), GradePalette.Background(mark));

    [Theory]
    [InlineData("nb")]
    [InlineData("np")]
    [InlineData("bz")]
    [InlineData("zw")]
    [InlineData("0")]
    [InlineData("7")]
    [InlineData("5++")]
    [InlineData("4/5")]
    [InlineData("celujący")]
    public void MarksOutsideTheScaleAreGray(string mark)
    {
        Assert.Equal("#e2e2e2", GradePalette.Background(mark));
        Assert.Equal("background:#e2e2e2;color:#1f1f1f;font-weight:600;", GradePalette.CellStyle(mark));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void EmptyMarkHasNoColor(string? mark)
    {
        Assert.Null(GradePalette.Background(mark));
        Assert.Equal("", GradePalette.CellStyle(mark));
        Assert.Equal("", GradePalette.CellStyle(mark, descriptive: true));
    }

    [Theory]
    [InlineData("5")]
    [InlineData("celujący")]
    [InlineData("bardzo dobry")]
    public void DescriptiveGradeIsAlwaysGray(string mark) =>
        Assert.Equal("background:#e2e2e2;color:#1f1f1f;font-weight:600;", GradePalette.CellStyle(mark, descriptive: true));

    [Fact]
    public void GrayIsDistinctFromEveryGradeColor() =>
        Assert.DoesNotContain(GradePalette.OtherBackground, GradePalette.Classes.Select(c => GradePalette.Background(c)));

    [Fact]
    public void PlusIsAGreenCloseToFiveAndMinusSitsBetweenTwoAndOne()
    {
        // „plus” jest odcieniem zieleni (G dominuje) różnym od piątki; „minus” leży między dwójką a jedynką.
        var (r5, g5, b5) = Rgb(GradePalette.Background("5")!);
        var (rp, gp, bp) = Rgb(GradePalette.Background("+")!);
        Assert.True(gp > rp && gp > bp);
        Assert.NotEqual((r5, g5, b5), (rp, gp, bp));

        var (_, g2, b2) = Rgb(GradePalette.Background("2")!);
        var (_, gm, bm) = Rgb(GradePalette.Background("-")!);
        var (_, g1, b1) = Rgb(GradePalette.Background("1")!);
        Assert.InRange(gm, g1, g2);
        Assert.InRange(bm, Math.Min(b1, b2), Math.Max(b1, b2));
    }

    [Fact]
    public void CellStyleSetsBackgroundAndDarkText() =>
        Assert.Equal("background:#8fe0a1;color:#1f1f1f;font-weight:600;", GradePalette.CellStyle("5"));

    private static (int R, int G, int B) Rgb(string hex) =>
        (Convert.ToInt32(hex[1..3], 16), Convert.ToInt32(hex[3..5], 16), Convert.ToInt32(hex[5..7], 16));
}

public sealed class GradeMailTests
{
    private static readonly string[] Parent = ["rodzic@example.com"];
    private readonly FakeClock _clock = new(new DateTime(2026, 11, 12, 10, 0, 0));

    [Fact]
    public void MarkCellInTheMailIsColoredAndPlainTextIsNot()
    {
        var mail = Mail(GradeElement("Matematyka", "5", "2026-11-12"));

        var html = mail.HtmlBody!;
        var main = html[..html.IndexOf("<h2", StringComparison.Ordinal)];

        Assert.Matches(@"Ocena:</span> <span style=""[^""]*background:#8fe0a1;color:#1f1f1f;font-weight:600;[^""]*"">5</span>", main);
        // Kolorowane jest tylko pole z oceną.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(main, "background:"));
        Assert.DoesNotContain("background:#8fe0a1", mail.Body);
    }

    [Theory]
    [InlineData("6", "#57cf7f")]
    [InlineData("4+", "#cdeccf")]
    [InlineData("3-", "#fff0a8")]
    [InlineData("+", "#8fdcc9")]
    [InlineData("-", "#f9a986")]
    [InlineData("1", "#f28b82")]
    public void MarkCellUsesTheColorOfTheMark(string mark, string color) =>
        Assert.Contains($"background:{color};", Mail(GradeElement("Fizyka", mark, "2026-11-12")).HtmlBody);

    [Theory]
    [InlineData("zw")]
    [InlineData("np")]
    [InlineData("nb")]
    public void MarkOutsideTheScaleIsGray(string mark)
    {
        var mail = Mail(GradeElement("Wychowanie fizyczne", mark, "2026-11-12"));

        Assert.Matches($@"Ocena:</span> <span style=""[^""]*background:#e2e2e2;color:#1f1f1f;font-weight:600;[^""]*"">{mark}</span>", mail.HtmlBody);
        Assert.DoesNotContain("background:#8fe0a1", mail.HtmlBody); // żaden kolor ze skali
    }

    [Fact]
    public void DescriptiveGradeIsGrayWhateverTheMarkAndHasNoReport()
    {
        var element = new ElementEntity
        {
            Type = ElementTypes.DescriptiveGrade,
            Key = "d",
            DataJson = FieldJson.Serialize([new Field("Przedmiot", "Plastyka"), new Field("Ocena", "5"), new Field("Data", "2026-11-12")]),
            VisibleToParent = true,
            FirstSeenUtc = _clock.UtcNow.UtcDateTime
        };

        var mail = MailTemplates.ForElement(element, Parent, _clock, change: new NewElement([element]));

        Assert.Matches(@"Ocena:</span> <span style=""[^""]*background:#e2e2e2;color:#1f1f1f;font-weight:600;[^""]*"">5</span>", mail.HtmlBody);
        Assert.DoesNotContain("background:#8fe0a1", mail.HtmlBody); // piątka z opisowej nie jest zielona
        Assert.DoesNotContain("Oceny z przedmiotu", mail.HtmlBody);
    }

    [Fact]
    public void OtherFieldsAndOtherElementTypesAreNotColored()
    {
        var attendance = new ElementEntity
        {
            Type = ElementTypes.Attendance,
            Key = "a",
            DataJson = FieldJson.Serialize([new Field("Rodzaj", "nieobecność"), new Field("Ocena", "5")]),
            VisibleToParent = true,
            FirstSeenUtc = _clock.UtcNow.UtcDateTime
        };

        Assert.DoesNotContain("background:#", MailTemplates.ForElement(attendance, Parent, _clock).HtmlBody);
    }

    [Fact]
    public void UnrecognizedMarkInTheReportIsGrayAndEmptyMarkHasNoBackground()
    {
        var np = GradeElement("Matematyka", "np", "2026-11-10", "Nieprzygotowanie", "0", counts: false);
        var current = GradeElement("Matematyka", "5", "2026-11-12");
        var empty = GradeElement("Matematyka", "", "2026-11-01");

        var html = Mail(current, np, empty).HtmlBody!;
        var report = html[html.IndexOf("<h2", StringComparison.Ordinal)..];

        Assert.Matches(@"background:#e2e2e2;color:#1f1f1f;font-weight:600;[^>]*>np</td>", report);
        Assert.Matches(@"<td style=""[^""]*""></td>", report); // pusta ocena: komórka bez tła
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(report, "background:#e2e2e2"));
    }

    [Fact]
    public void WeightIsGrayInTheMailSoItIsNotMistakenForTheGrade()
    {
        var mail = Mail(GradeElement("Matematyka", "5", "2026-11-12", "Sprawdzian", "3"));
        var html = mail.HtmlBody!;
        var main = html[..html.IndexOf("<h2", StringComparison.Ordinal)];

        // Cała linia wagi jest szara (etykieta i wartość).
        Assert.Matches(@"<div style=""[^""]*color:#777777;""><span style=""color:#777777;"">Waga:</span> 3</div>", main);
        // Szare są tylko etykieta i wartość wagi, nie reszta linii ani sama ocena (etykiety są szare w każdej linii).
        Assert.DoesNotMatch(@"<div style=""[^""]*color:#777777;""><span[^>]*>(Przedmiot|Ocena|Kategoria|Data|Nauczyciel):</span>", main);
        Assert.Matches(@"Ocena:</span> <span style=""[^""]*color:#1f1f1f;[^""]*"">5</span>", main);
    }

    [Fact]
    public void WeightColumnInTheReportIsGrayAndNeverBold()
    {
        var mail = Mail(GradeElement("Matematyka", "5", "2026-11-12", "Sprawdzian", "3"),
            GradeElement("Matematyka", "4", "2026-10-01", "Kartkówka", "2"));
        var html = mail.HtmlBody!;
        var report = html[html.IndexOf("<h2", StringComparison.Ordinal)..];

        Assert.Matches(@"<th scope=""col""[^>]*color:#777777;[^>]*>Waga</th>", report);
        Assert.DoesNotMatch(@"<th scope=""col""[^>]*color:#777777;[^>]*>(Data|Ocena|Kategoria)</th>", report);
        Assert.Matches(@"<td style=""[^""]*color:#777777;[^""]*"">3</td>", report);
        Assert.Matches(@"<td style=""[^""]*color:#777777;[^""]*"">2</td>", report);
        Assert.DoesNotMatch(@"font-weight:700;[^>]*>3</td>", report); // także w wierszu „(nowa)”
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(report, "<td style=\"[^\"]*color:#777777;").Count);
    }

    [Fact]
    public void MailWithoutSubjectGradesHasNoReport()
    {
        var mail = MailTemplates.ForElement(GradeElement("Matematyka", "5", "2026-11-12"), Parent, _clock);

        Assert.DoesNotContain("Oceny z przedmiotu", mail.HtmlBody);
        Assert.DoesNotContain("Oceny z przedmiotu", mail.Body);
    }

    [Fact]
    public void ReportListsSubjectGradesNewestFirstAndMarksTheNewOne()
    {
        var oldest = GradeElement("Matematyka", "3", "2026-09-20", "Kartkówka", "2");
        var middle = GradeElement("Matematyka", "4+", "2026-10-15", "Sprawdzian", "3");
        var current = GradeElement("Matematyka", "5", "2026-11-12", "Sprawdzian", "3");

        var mail = Mail(current, oldest, middle, current); // kolejność wejścia nie ma znaczenia

        var html = mail.HtmlBody!;
        var report = html[html.IndexOf("<h2", StringComparison.Ordinal)..];
        Assert.Contains("Oceny z przedmiotu Matematyka, semestr 1 (od najnowszej)", report);
        AssertInOrder(report, ">2026-11-12 (nowa)<", ">2026-10-15<", ">2026-09-20<");
        // Kolory ocen w raporcie takie jak w treści maila: piątka, 4+ jak czwórka, trójka.
        AssertInOrder(report, "background:#8fe0a1;color:#1f1f1f;font-weight:600;\">5<", "background:#cdeccf;color:#1f1f1f;font-weight:600;\">4+<",
            "background:#fff0a8;color:#1f1f1f;font-weight:600;\">3<");
        Assert.Matches(@"<td[^>]*font-weight:700;[^>]*>2026-11-12 \(nowa\)</td>", report);
        Assert.DoesNotMatch(@"<td[^>]*font-weight:700;[^>]*>2026-10-15</td>", report);
        // Wiersze raportu leżą przed stopką „Widoczne na koncie”.
        Assert.True(html.IndexOf("Widoczne na koncie", StringComparison.Ordinal) > html.IndexOf("<h2", StringComparison.Ordinal));
    }

    [Fact]
    public void ReportInPlainTextIsAListNewestFirst()
    {
        var mail = Mail(GradeElement("Matematyka", "5", "2026-11-12", "Sprawdzian", "3"),
            GradeElement("Matematyka", "3", "2026-09-20", "Kartkówka", "2"));

        var lines = mail.Body.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var start = lines.IndexOf("Oceny z przedmiotu Matematyka, semestr 1 (od najnowszej):");
        Assert.True(start > 0);
        Assert.Matches(@"^2026-11-12\s+5\s+Sprawdzian, waga 3 \(nowa\)$", lines[start + 1]);
        Assert.Matches(@"^2026-09-20\s+3\s+Kartkówka, waga 2$", lines[start + 2]);
        Assert.True(lines.IndexOf("Widoczne na koncie: rodzica i ucznia") > start + 2);
        Assert.DoesNotContain("<h2", mail.Body); // wersja tekstowa bez znaczników
    }

    [Fact]
    public void SameDateIsOrderedByDetectionTimeNewestFirst()
    {
        var first = GradeElement("Matematyka", "4", "2026-11-12", "Kartkówka", "1", firstSeen: new DateTime(2026, 11, 12, 7, 0, 0, DateTimeKind.Utc));
        var second = GradeElement("Matematyka", "5", "2026-11-12", "Sprawdzian", "3", firstSeen: new DateTime(2026, 11, 12, 8, 0, 0, DateTimeKind.Utc));
        var third = GradeElement("Matematyka", "2", "2026-11-12", "Odpowiedź", "1", firstSeen: new DateTime(2026, 11, 12, 6, 0, 0, DateTimeKind.Utc));

        var mail = Mail(second, first, third);

        var html = mail.HtmlBody!;
        var report = html[html.IndexOf("<h2", StringComparison.Ordinal)..];
        AssertInOrder(report, ">Sprawdzian<", $">{System.Net.WebUtility.HtmlEncode("Kartkówka")}<", ">Odpowiedź<");
    }

    [Fact]
    public void GradeWithUnreadableDateGoesLast()
    {
        var undated = GradeElement("Matematyka", "2", "brak daty", "Kartkówka", "1");
        var dated = GradeElement("Matematyka", "5", "2026-11-12", "Sprawdzian", "3");

        var report = Mail(dated, undated).HtmlBody!;

        AssertInOrder(report[report.IndexOf("<h2", StringComparison.Ordinal)..], ">2026-11-12 (nowa)<", ">brak daty<");
    }

    [Fact]
    public void GradeOutsideTheAverageHasADashInsteadOfTheWeight()
    {
        var plus = GradeElement("Język angielski", "+", "2026-11-09", "Aktywność", "1", counts: false);
        var zeroWeight = GradeElement("Język angielski", "6", "2026-11-10", "Konkurs", "0");
        var current = GradeElement("Język angielski", "5", "2026-11-12", "Sprawdzian", "3");

        var mail = Mail(current, plus, zeroWeight);
        var tbody = Between(mail.HtmlBody!, "<tbody>", "</tbody>");

        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(tbody, @"color:#777777;"">-</td>").Count);
        Assert.Matches(@"color:#777777;"">3</td>", tbody);
        Assert.DoesNotContain("poza średnią", tbody);
        Assert.DoesNotContain(">1</td>", tbody);
        Assert.Matches(@"2026-11-09\s+\+\s+Aktywność, poza średnią\r?$", mail.Body.Split('\n').Single(l => l.StartsWith("2026-11-09")));
        Assert.Contains("Konkurs, poza średnią", mail.Body);
        Assert.Contains("Sprawdzian, waga 3 (nowa)", mail.Body);
        Assert.Contains("background:#8fdcc9;", tbody); // plus w raporcie
    }

    [Fact]
    public void ReportEndsWithTheWeightedAverageAndTheAverageBeforeTheNewGrade()
    {
        // Matematyka: nowe 5+ z kartkówki (waga 5) obniża średnią z 5,63 do 5,61; plusy nie wchodzą do średniej.
        var current = GradeElement("Matematyka", "5+", "2026-11-05", "kartkówka", "5");
        var mail = Mail(current,
            GradeElement("Matematyka", "6", "2026-09-17", "praca na lekcji", "3"), GradeElement("Matematyka", "6", "2026-09-28", "kartkówka", "5"),
            GradeElement("Matematyka", "+", "2026-10-01", "aktywność", "0", counts: false), GradeElement("Matematyka", "5-", "2026-10-12", "kartkówka", "5"),
            GradeElement("Matematyka", "6", "2026-10-15", "aktywność", "2"), GradeElement("Matematyka", "6", "2026-10-19", "kartkówka", "5"),
            GradeElement("Matematyka", "5+", "2026-10-22", "Sprawdzian", "10"), current);

        var html = mail.HtmlBody!;
        var foot = Between(html, "<tfoot>", "</tfoot>");
        var cells = System.Text.RegularExpressions.Regex.Matches(foot, @"<td[^>]*>([^<]*)</td>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(["Średnia ważona", "5,61", "przed nową oceną 5,63"], cells);
        Assert.Contains("<td colspan=\"2\"", foot); // opis zajmuje kolumny „Kategoria” i „Waga”
        Assert.True(html.IndexOf("</tbody>", StringComparison.Ordinal) < html.IndexOf("<tfoot>", StringComparison.Ordinal));
        Assert.True(html.IndexOf("</tfoot>", StringComparison.Ordinal) < html.IndexOf("Widoczne na koncie", StringComparison.Ordinal));

        var lines = mail.Body.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var average = lines.IndexOf("Średnia ważona: 5,61 (przed nową oceną 5,63)");
        Assert.True(average > lines.FindIndex(l => l.StartsWith("2026-09-17", StringComparison.Ordinal)), "średnia pod ostatnią oceną");
        Assert.True(average < lines.IndexOf("Widoczne na koncie: rodzica i ucznia"));
    }

    [Theory]
    [InlineData("+", "0", false, "5,00", "bez zmian, nowa ocena poza średnią")]
    [InlineData("np", "1", true, "5,00", "bez zmian, nowa ocena poza średnią")]
    [InlineData("3", "1", true, "4,50", "przed nową oceną 5,00")]
    public void AverageNoteSaysWhatTheNewGradeChanged(string mark, string weight, bool counts, string average, string note)
    {
        var current = GradeElement("Fizyka", mark, "2026-11-12", "Kartkówka", weight, counts);

        var mail = Mail(current, GradeElement("Fizyka", "5", "2026-10-01", "Sprawdzian", "3"), current);

        Assert.Contains($"Średnia ważona: {average} ({note})", mail.Body);
        Assert.Contains($">{average}</td>", Between(mail.HtmlBody!, "<tfoot>", "</tfoot>"));
    }

    [Fact]
    public void FirstGradeInTheAverageAndNoGradesInTheAverageHaveTheirOwnNotes()
    {
        var first = GradeElement("Fizyka", "4+", "2026-11-12", "Kartkówka", "2");
        var plusOnly = GradeElement("Fizyka", "+", "2026-11-12", "Aktywność", "0", counts: false);

        var firstMail = Mail(first, GradeElement("Fizyka", "+", "2026-10-01", "Aktywność", "0", counts: false), first);
        var plusMail = Mail(plusOnly);

        Assert.Contains("Średnia ważona: 4,50 (pierwsza ocena liczona do średniej)", firstMail.Body);
        Assert.Contains("Średnia ważona: - (brak ocen liczonych do średniej)", plusMail.Body);
        Assert.Contains(">-</td>", Between(plusMail.HtmlBody!, "<tfoot>", "</tfoot>"));
    }

    [Fact]
    public void GradeAndWeightColumnsAreCenteredAndEveryCellIsMiddleAligned()
    {
        var mail = Mail(GradeElement("Matematyka", "5", "2026-11-12", "Sprawdzian domowy z długą kategorią", "3"),
            GradeElement("Matematyka", "+", "2026-10-01", "Aktywność", "0", counts: false));
        var table = Between(mail.HtmlBody!, "<table", "</table>");

        var heads = System.Text.RegularExpressions.Regex.Matches(table, @"<th [^>]*style=""([^""]*)""[^>]*>([^<]*)</th>")
            .ToDictionary(m => m.Groups[2].Value, m => m.Groups[1].Value);
        Assert.Contains("text-align:center;", heads["Ocena"]);
        Assert.Contains("text-align:center;", heads["Waga"]);
        Assert.Contains("text-align:left;", heads["Data"]);
        Assert.Contains("text-align:left;", heads["Kategoria"]);

        var rows = System.Text.RegularExpressions.Regex.Matches(Between(table, "<tbody>", "</tbody>"), "<tr>(.*?)</tr>");
        Assert.Equal(2, rows.Count);
        foreach (System.Text.RegularExpressions.Match row in rows)
        {
            var aligns = System.Text.RegularExpressions.Regex.Matches(row.Value, @"text-align:(\w+);").Select(m => m.Groups[1].Value);
            Assert.Equal(["left", "center", "left", "center"], aligns);
        }
        var cells = System.Text.RegularExpressions.Regex.Matches(table, @"<t[hd] [^>]*style=""([^""]*)""").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(4 + 2 * 4 + 3, cells.Count);
        Assert.All(cells, style => Assert.Contains("vertical-align:middle;", style));
        Assert.DoesNotContain("vertical-align:top", table);
    }

    [Fact]
    public void CurrentGradeIsInTheReportEvenWhenMissingFromTheList()
    {
        var current = GradeElement("Matematyka", "5", "2026-11-12");

        var mail = Mail(current, GradeElement("Matematyka", "3", "2026-09-20"));
        var onlyCurrent = MailTemplates.ForElement(current, Parent, _clock, change: new NewElement([]));

        Assert.Contains("(nowa)", mail.HtmlBody);
        Assert.Contains("(nowa)", onlyCurrent.HtmlBody); // pusta lista oznacza „brak innych ocen”, a nie brak raportu
        Assert.Contains("Oceny z przedmiotu Matematyka", onlyCurrent.HtmlBody);
    }

    [Fact]
    public void ValuesInTheReportAreHtmlEncoded()
    {
        var evil = GradeElement("Matematyka", "5", "2026-11-12", "<script>alert(1)</script>", "3");

        var mail = Mail(evil);

        Assert.DoesNotContain("<script>", mail.HtmlBody);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", mail.HtmlBody);
    }

    [Fact]
    public void ReportTitleNamesTheSemesterOfTheNewGrade()
    {
        var current = GradeElements.Create("Matematyka", "5", "2027-02-10", semester: "2");

        var mail = MailTemplates.ForElement(current, Parent, _clock, change: new NewElement([current]));

        Assert.Contains("Oceny z przedmiotu Matematyka, semestr 2 (od najnowszej)", mail.HtmlBody);
        Assert.Contains("Oceny z przedmiotu Matematyka, semestr 2 (od najnowszej):", mail.Body);
    }

    [Fact]
    public void ReportTitleHasNoSemesterWhenTheGradeHasNone()
    {
        var current = GradeElements.Create("Matematyka", "5", "2026-11-12", semester: null);

        var mail = MailTemplates.ForElement(current, Parent, _clock, change: new NewElement([current]));

        Assert.Contains("Oceny z przedmiotu Matematyka (od najnowszej)", mail.HtmlBody);
        Assert.DoesNotContain("semestr", mail.HtmlBody!.Split("<h2")[1]);
    }

    [Fact]
    public void ReportIsOnlyForNewGrades()
    {
        var current = GradeElement("Matematyka", "5", "2026-11-12");

        var removed = MailTemplates.ForElement(current, Parent, _clock, change: new RemovedElement(null, _clock.UtcNow.UtcDateTime));

        Assert.DoesNotContain("Oceny z przedmiotu", removed.HtmlBody);
    }

    private OutgoingMail Mail(ElementEntity current, params ElementEntity[] others) =>
        MailTemplates.ForElement(current, Parent, _clock, change: new NewElement(others.Length == 0 ? [current] : others));

    private ElementEntity GradeElement(string subject, string mark, string date, string category = "Sprawdzian", string weight = "3",
        bool counts = true, DateTime? firstSeen = null) => GradeElements.Create(subject, mark, date, category, weight, counts,
        firstSeen ?? _clock.UtcNow.UtcDateTime);

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"Brak „{start}”");
        return text[from..(text.IndexOf(end, from, StringComparison.Ordinal) + end.Length)];
    }

    private static void AssertInOrder(string text, params string[] parts)
    {
        var position = -1;
        foreach (var part in parts)
        {
            var found = text.IndexOf(part, position + 1, StringComparison.Ordinal);
            Assert.True(found > position, $"Brak „{part}” za pozycją {position} w:\n{text}");
            position = found;
        }
    }
}

internal static class GradeElements
{
    private static int _id;

    /// <summary>Ocena jak z bazy (pola jak z <c>LibrusLists.FromGrades</c>), widoczna na obu kontach.</summary>
    public static ElementEntity Create(string subject, string mark, string date, string category = "Sprawdzian", string weight = "3",
        bool counts = true, DateTime? firstSeen = null, bool parent = true, bool student = true, DateTime? lastSeen = null,
        string type = ElementTypes.Grade, string? semester = "1")
    {
        var seen = firstSeen ?? new DateTime(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);
        return new ElementEntity
        {
            Id = Interlocked.Increment(ref _id),
            Type = type,
            Key = Guid.NewGuid().ToString("N"),
            DataJson = FieldJson.Serialize([
                new Field("Przedmiot", subject), new Field("Ocena", mark), new Field("Kategoria", category), new Field("Data", date),
                new Field("Nauczyciel", "Anna Nowak"), new Field("Waga", weight), new Field("Liczona do średniej", counts ? "tak" : "nie"),
                .. semester is null ? Array.Empty<Field>() : [new Field("Semestr", semester)]
            ]),
            VisibleToParent = parent,
            VisibleToStudent = student,
            FirstSeenUtc = seen,
            LastSeenUtc = lastSeen ?? seen
        };
    }
}

public sealed class GradeHistoryTests
{
    private static readonly DateTime Seen = new(2026, 11, 12, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Fetch = new(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);

    private static BaselineEntity Fetched(AccountKind account, DateTime utc) =>
        new() { Account = account, Module = ModuleKind.Grades, CompletedUtc = Seen, LastFetchUtc = utc };

    private static IReadOnlyList<BaselineEntity> BothFetched => [Fetched(AccountKind.Parent, Fetch), Fetched(AccountKind.Student, Fetch)];

    [Fact]
    public void OnlyGradesOfTheSameSubjectAreIncludedIgnoringCaseAndSpaces()
    {
        var current = GradeElements.Create("Matematyka", "5", "2026-11-12", lastSeen: Fetch);
        var same = GradeElements.Create("matematyka ", "3", "2026-09-20", lastSeen: Fetch);
        var other = GradeElements.Create("Fizyka", "4", "2026-10-01", lastSeen: Fetch);

        var result = GradeHistory.ForSubject(current, [current, same, other], BothFetched, RecipientGroup.Parents);

        Assert.Equal([same, current], result.OrderBy(g => g == current));
        Assert.DoesNotContain(other, result);
    }

    [Fact]
    public void CurrentGradeIsIncludedOnceAndNeverDuplicated()
    {
        var current = GradeElements.Create("Matematyka", "5", "2026-11-12", lastSeen: Fetch);
        var fromDatabase = GradeElements.Create("Matematyka", "5", "2026-11-12", lastSeen: Fetch);
        fromDatabase.Key = current.Key; // ten sam element wczytany osobnym zapytaniem

        var result = GradeHistory.ForSubject(current, [fromDatabase], BothFetched, RecipientGroup.Parents);

        Assert.Same(current, Assert.Single(result));
    }

    [Fact]
    public void GradeThatDisappearedFromTheListIsSkipped()
    {
        var current = GradeElements.Create("Historia", "4", "2026-11-12", lastSeen: Fetch);
        var corrected = GradeElements.Create("Historia", "3", "2026-11-12", lastSeen: Seen); // zniknęła z listy po poprawieniu
        var present = GradeElements.Create("Historia", "5", "2026-10-01", lastSeen: Fetch);

        var result = GradeHistory.ForSubject(current, [corrected, present], BothFetched, RecipientGroup.Parents);

        Assert.Equal(2, result.Count);
        Assert.DoesNotContain(corrected, result);
    }

    [Fact]
    public void CurrentGradeStaysEvenIfItAlreadyDisappearedBeforeTheMailWasSent()
    {
        var current = GradeElements.Create("Historia", "4", "2026-11-12", lastSeen: Seen);

        var result = GradeHistory.ForSubject(current, [current], BothFetched, RecipientGroup.Parents);

        Assert.Same(current, Assert.Single(result));
    }

    [Fact]
    public void GradeIsKeptWhenOneOfItsAccountsHasNotRefetchedTheListYet()
    {
        // Jak w wykrywaniu zniknięć: wniosek „zniknęła” wymaga, by każde konto z tą oceną pobrało listę po ostatnim jej zobaczeniu.
        var current = GradeElements.Create("Historia", "4", "2026-11-12", lastSeen: Fetch);
        var old = GradeElements.Create("Historia", "3", "2026-10-01", lastSeen: Seen);
        IReadOnlyList<BaselineEntity> baselines = [Fetched(AccountKind.Parent, Fetch), Fetched(AccountKind.Student, Seen)];

        var result = GradeHistory.ForSubject(current, [old], baselines, RecipientGroup.Parents);

        Assert.Contains(old, result);
    }

    [Fact]
    public void StudentSeesOnlyGradesFromTheStudentAccountParentsSeeAll()
    {
        var current = GradeElements.Create("Chemia", "4", "2026-11-12", lastSeen: Fetch);
        var parentOnly = GradeElements.Create("Chemia", "2", "2026-10-01", student: false, lastSeen: Fetch);
        var studentOnly = GradeElements.Create("Chemia", "5", "2026-10-05", parent: false, lastSeen: Fetch);

        var forStudent = GradeHistory.ForSubject(current, [parentOnly, studentOnly], BothFetched, RecipientGroup.Student);
        var forParents = GradeHistory.ForSubject(current, [parentOnly, studentOnly], BothFetched, RecipientGroup.Parents);

        Assert.DoesNotContain(parentOnly, forStudent);
        Assert.Contains(studentOnly, forStudent);
        Assert.Contains(parentOnly, forParents);
        Assert.Contains(studentOnly, forParents);
    }

    [Fact]
    public void OtherElementTypesAreIgnored()
    {
        var current = GradeElements.Create("Plastyka", "5", "2026-11-12", lastSeen: Fetch);
        var descriptive = GradeElements.Create("Plastyka", "", "2026-10-01", lastSeen: Fetch, type: ElementTypes.DescriptiveGrade);

        var result = GradeHistory.ForSubject(current, [descriptive], BothFetched, RecipientGroup.Parents);

        Assert.Same(current, Assert.Single(result));
    }

    [Fact]
    public void GradeWithoutSubjectHasNoHistory()
    {
        var current = GradeElements.Create("", "5", "2026-11-12", lastSeen: Fetch);

        Assert.Empty(GradeHistory.ForSubject(current, [current], BothFetched, RecipientGroup.Parents));
    }

    private static ElementEntity Grade(string mark, string date, string? semester) =>
        GradeElements.Create("Matematyka", mark, date, semester: semester, lastSeen: Fetch);

    [Fact]
    public void ReportOfASecondSemesterGradeHasNoFirstSemesterGrades()
    {
        // Lista w Librusie obejmuje oba semestry, więc po starcie drugiego wszystkie oceny z pierwszego nadal są w bazie i „widoczne”.
        var current = Grade("5", "2027-02-10", "2");
        var firstOld = Grade("3", "2026-10-01", "1");
        var firstJanuary = Grade("4", "2027-01-20", "1");
        var firstEnteredLate = Grade("2", "2027-02-02", "1"); // wpisana do pierwszego semestru już po jego zakończeniu: liczy się kolumna, nie data
        var secondEarlier = Grade("4", "2027-02-03", "2");

        var result = GradeHistory.ForSubject(current, [firstOld, firstJanuary, firstEnteredLate, secondEarlier], BothFetched, RecipientGroup.Parents);

        Assert.Equal([secondEarlier, current], result);
    }

    [Fact]
    public void ReportOfAFirstSemesterGradeAddedLateHasNoSecondSemesterGrades()
    {
        var current = Grade("5", "2027-01-25", "1");
        var first = Grade("3", "2026-10-01", "1");
        var second = Grade("4", "2027-02-03", "2");

        var result = GradeHistory.ForSubject(current, [first, second], BothFetched, RecipientGroup.Parents);

        Assert.Equal([first, current], result);
    }

    [Fact]
    public void ReportOfTheFirstGradeOfANewSchoolYearHasNoGradesOfThePreviousYearStillInTheDatabase()
    {
        // Oceny sprzed wakacji mogą nie być jeszcze oznaczone jako zniknięte (konto ucznia nie pobrało listy), a semestr się powtarza.
        var current = Grade("5", "2027-09-20", "1");
        var thisYear = Grade("4", "2027-09-10", "1");
        var lastYearFirst = Grade("3", "2026-10-01", "1");
        var lastYearSecond = Grade("2", "2027-03-01", "2");

        var result = GradeHistory.ForSubject(current, [lastYearFirst, lastYearSecond, thisYear], BothFetched, RecipientGroup.Parents);

        Assert.Equal([thisYear, current], result);
    }

    [Fact]
    public void ReportOfASecondSemesterGradeHasNoSecondSemesterGradesOfThePreviousYear()
    {
        var current = Grade("5", "2028-02-10", "2");
        var lastYearSecond = Grade("2", "2027-03-01", "2");
        var thisYearSecond = Grade("4", "2028-02-03", "2");

        var result = GradeHistory.ForSubject(current, [lastYearSecond, thisYearSecond], BothFetched, RecipientGroup.Parents);

        Assert.Equal([thisYearSecond, current], result);
    }

    [Fact]
    public void SemesterOneLastsFromSeptemberToJanuaryOfTheSameSchoolYear()
    {
        var current = Grade("5", "2027-01-25", "1");
        var september = Grade("3", "2026-09-01", "1");

        Assert.Equal([september, current], GradeHistory.ForSubject(current, [september], BothFetched, RecipientGroup.Parents));
    }

    [Fact]
    public void GradeWithUnknownSemesterOrDateIsNotExcluded()
    {
        // Brak danych (niepoprawny semestr, nieczytelna data) nie może ukrywać ocen: wniosek o innym okresie wymaga znajomości obu stron.
        var current = Grade("5", "2027-02-10", "2");
        var noSemester = Grade("3", "2027-02-01", null);
        var wrongSemester = Grade("4", "2027-02-02", "3");
        var noDate = Grade("2", "brak daty", "2");
        var otherSemesterNoDate = Grade("1", "brak daty", "1"); // semestr znany i inny: wyklucza także bez daty

        var result = GradeHistory.ForSubject(current, [noSemester, wrongSemester, noDate, otherSemesterNoDate], BothFetched, RecipientGroup.Parents);

        Assert.Equal([noSemester, wrongSemester, noDate, current], result);
    }

    [Fact]
    public void GradeWithoutSemesterGetsTheReportOfAllItsSchoolYearOnly()
    {
        var current = Grade("5", "2027-02-10", null);
        var first = Grade("3", "2026-10-01", "1");
        var second = Grade("4", "2027-02-03", "2");
        var previousYear = Grade("2", "2026-03-01", "2");

        var result = GradeHistory.ForSubject(current, [first, second, previousYear], BothFetched, RecipientGroup.Parents);

        Assert.Equal([first, second, current], result);
    }

    [Theory]
    [InlineData("2026-08-31", 2025)]
    [InlineData("2026-09-01", 2026)]
    [InlineData("2026-12-31", 2026)]
    [InlineData("2027-01-01", 2026)]
    [InlineData("2027-06-30", 2026)]
    public void SchoolYearStartsInSeptember(string date, int expected) =>
        Assert.Equal(expected, GradeTerm.SchoolYearOf(DateOnly.ParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("1", "2026-10-01", 1, 2026)]
    [InlineData("2", "2027-02-10 (poniedziałek)", 2, 2026)]
    [InlineData("3", "2026-10-01", null, 2026)]
    [InlineData("x", "2026-10-01", null, 2026)]
    [InlineData(null, "2026-10-01", null, 2026)]
    [InlineData("2", "brak daty", 2, null)]
    public void TermIsReadFromTheSemesterAndDateFields(string? semester, string date, int? expectedSemester, int? expectedYear) =>
        Assert.Equal(new GradeTerm(expectedSemester, expectedYear), GradeTerm.Of(GradeElements.Create("Matematyka", "5", date, semester: semester)));
}
