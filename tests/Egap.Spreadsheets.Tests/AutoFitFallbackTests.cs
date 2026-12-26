using Egami.Fonts;

using Egap.Documents.Layout;
using Egap.Spreadsheets.Printing;

namespace Egap.Spreadsheets.Tests;

/// <summary>AutoFit of text the cell's font has no glyphs for.</summary>
public sealed class AutoFitFallbackTests
{
    [Fact]
    public void CharactersPastTheBasicPlaneTakeRoom()
    {
        TextMeter meter = new(Workbook.Create(), FontSettings.Portable);

        int one = meter.Width("\U0001F600", CellFont.Default);

        Assert.True(one > 4, $"{one} pixels");
        Assert.Equal(10 * one, meter.Width(string.Concat(Enumerable.Repeat("\U0001F600", 10)), CellFont.Default));
        Assert.True(meter.Exact("\U0001F600\U00020000", CellFont.Default) > one);
    }

    [Fact]
    public void ACharacterTheFontLacksIsMeasuredInTheFontThatStandsIn()
    {
        FontCollection fonts = new();
        fonts.AddFile(Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSansThai-Regular.ttf"));
        const string Thai = "กขคงจฉชซ";

        TextMeter with = new(Workbook.Create(), new FontSettings { UseSystemFonts = false, Collections = [fonts] });
        TextMeter without = new(Workbook.Create(), new FontSettings { UseSystemFonts = false });

        // Without a font for them the characters are the missing glyph, each as wide as the next.
        Assert.NotEqual(without.Width(Thai, CellFont.Default), with.Width(Thai, CellFont.Default));
    }

    [Fact]
    public void AColumnFitsEmoji()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet["A1"].Value = string.Concat(Enumerable.Repeat("\U0001F600", 20));

        double? width = sheet.Columns[0].AutoFit();

        Assert.True(width > 15, $"{width} characters");
    }
}
