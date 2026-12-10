using LibrusNotifier.Processing;
using Entry = LibrusNotifier.Processing.GradeAverage.Entry;

namespace LibrusNotifier.Tests;

public sealed class GradeAverageTests
{
    [Theory]
    [InlineData("5", "5")]
    [InlineData("5+", "5.5")]
    [InlineData("5-", "4.75")]
    [InlineData("1+", "1.5")]
    [InlineData("6-", "5.75")]
    [InlineData(" 4 ", "4")]
    [InlineData("3−", "2.75")] // minus matematyczny
    [InlineData("3–", "2.75")] // półpauza
    public void MarkValueAddsHalfForPlusAndSubtractsQuarterForMinus(string mark, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), GradeAverage.ValueOf(mark));

    [Theory]
    [InlineData("+")]
    [InlineData("-")]
    [InlineData("np")]
    [InlineData("nb")]
    [InlineData("zw")]
    [InlineData("0")]
    [InlineData("7")]
    [InlineData("5++")]
    [InlineData("4/5")]
    [InlineData("celujący")]
    [InlineData("")]
    [InlineData(null)]
    public void MarksOutsideTheScaleHaveNoValue(string? mark) => Assert.Null(GradeAverage.ValueOf(mark));

    [Fact]
    public void AverageIsWeighted()
    {
        // Matematyka: (6·3 + 6·5 + 4,75·5 + 6·2 + 6·5 + 5,5·10 + 5,5·5) / 35 = 196,25 / 35.
        Entry[] grades =
        [
            new("6", "3", true), new("6", "5", true), new("5-", "5", true), new("6", "2", true), new("6", "5", true),
            new("5+", "10", true), new("5+", "5", true), new("+", "0", false), new("+", "0", false)
        ];

        Assert.Equal(196.25m / 35, GradeAverage.Of(grades));
        Assert.Equal("5,61", GradeAverage.Format(GradeAverage.Of(grades)!.Value));
        Assert.Equal("5,63", GradeAverage.Format(GradeAverage.Of(grades[..6])!.Value)); // 168,75 / 30 = 5,625: połówka w górę
    }

    [Fact]
    public void OnlyCountedGradesWithPositiveWeightAndValueOnTheScaleAreIncluded()
    {
        Entry[] grades =
        [
            new("6", "1", Counts: false), // „Liczona do średniej: nie”
            new("1", "0", Counts: true), // waga 0
            new("1", "", Counts: true), // brak wagi
            new("1", "x", Counts: true), // waga nieczytelna
            new("np", "1", Counts: true), // spoza skali
            new("+", "1", Counts: true), // sam plus
            new("4", "2", Counts: true),
            new("2", "1.5", Counts: true) // waga ułamkowa też działa
        ];

        Assert.Equal((4m * 2 + 2m * 1.5m) / 3.5m, GradeAverage.Of(grades));
        Assert.Equal([false, false, false, false, false, false, true, true], grades.Select(GradeAverage.IsIncluded));
    }

    [Fact]
    public void WithoutIncludedGradesThereIsNoAverage()
    {
        Assert.Null(GradeAverage.Of([]));
        Assert.Null(GradeAverage.Of([new("+", "0", false), new("np", "1", true)]));
    }

    [Theory]
    [InlineData("5.625", "5,63")]
    [InlineData("5.6249", "5,62")]
    [InlineData("6", "6,00")]
    [InlineData("4.995", "5,00")]
    [InlineData("3.5", "3,50")]
    public void FormatHasTwoDecimalPlacesAndAComma(string value, string expected) =>
        Assert.Equal(expected, GradeAverage.Format(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void EntryFromFieldsTreatsAMissingCountsFieldAsCounted()
    {
        var counted = Entry.From(new Dictionary<string, string> { ["Ocena"] = "5", ["Waga"] = "2" });
        var notCounted = Entry.From(new Dictionary<string, string> { ["Ocena"] = "5", ["Waga"] = "2", ["Liczona do średniej"] = "nie" });

        Assert.Equal(new Entry("5", "2", true), counted);
        Assert.False(notCounted.Counts);
    }
}
