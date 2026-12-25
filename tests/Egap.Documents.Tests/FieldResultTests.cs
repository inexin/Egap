namespace Egap.Documents.Tests;

/// <summary>What updating IF and DOCPROPERTY fields shows.</summary>
public class FieldResultTests
{
    private static string Updated(Document document, string code, string stored = "stored")
    {
        Field field = document.AddSection().Body.AddParagraph().AddField(code, stored);
        document.UpdateFields();
        return field.Start.GetField()!.Result;
    }

    [Theory]
    [InlineData("abc", "a?c", "yes")]
    [InlineData("abc", "a?", "no")]
    [InlineData("abc", "*", "yes")]
    [InlineData("", "*", "yes")]
    [InlineData("", "?", "no")]
    [InlineData("abcabd", "*ab?", "yes")]
    [InlineData("abcabd", "*abc", "no")]
    [InlineData("a.c", "a.c", "yes")]
    [InlineData("abc", "a.c", "no")]
    [InlineData("mississippi", "m*iss*pi", "yes")]
    public void IfComparesTextWithWildcards(string left, string right, string result)
    {
        Assert.Equal(result, Updated(new Document(), $"IF \"{left}\" = \"{right}\" \"yes\" \"no\""));
    }

    [Fact]
    public void IfWithManyWildcardsIsAnswered()
    {
        string left = new('a', 3000);
        Assert.Equal("no", Updated(new Document(), $"IF \"{left}\" = \"*a*a*a*a*a*a*a*a*b\" \"yes\" \"no\""));
    }

    [Theory]
    [InlineData("Company")]
    [InlineData("Manager")]
    [InlineData("Pages")]
    [InlineData("CreateTime")]
    public void ADocPropertyTheDocumentDoesNotHaveKeepsItsResult(string name)
    {
        Assert.Equal("stored", Updated(new Document(), "DOCPROPERTY " + name));
    }

    [Theory]
    [InlineData("CreateTime")]
    [InlineData("LastSavedTime")]
    [InlineData("LastPrinted")]
    public void DocPropertyShowsTheDates(string name)
    {
        Document document = new();
        DateTimeOffset date = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        document.Properties.Created = date;
        document.Properties.Saved = date;
        document.Properties.Printed = date;

        Assert.Equal("2026-03-04", Updated(document, $"DOCPROPERTY {name} \\@ \"yyyy-MM-dd\""));
    }

    [Fact]
    public void AnUnsetCorePropertyStillShowsEmpty()
    {
        Assert.Equal("", Updated(new Document(), "DOCPROPERTY Title"));
    }
}
