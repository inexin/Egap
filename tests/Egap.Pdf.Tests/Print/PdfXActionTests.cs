namespace Egap.Pdf.Tests.Print;

/// <summary>Where PDF/X looks for actions.</summary>
public sealed class PdfXActionTests
{
    [Fact]
    public void TheActionsOfOutlineItemsAreRemoved()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfDictionary script = new() { ["S"] = PdfName.Get("JavaScript"), ["JS"] = PdfString.FromText("app.alert(1)") };
        PdfDictionary child = new() { ["Title"] = PdfString.FromText("Child"), ["A"] = script };
        PdfDictionary item = new() { ["Title"] = PdfString.FromText("Item"), ["First"] = pdf.Objects.Add(child) };
        PdfReference first = pdf.Objects.Add(item);
        item["Next"] = first;
        pdf.Catalog["Outlines"] = pdf.Objects.Add(new PdfDictionary { ["First"] = first });

        Assert.Contains(PdfXConverter.Check(pdf, PdfXConformance.PdfX4, TestContext.Current.CancellationToken).Issues, i => i.Clause == "Actions");
        PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(child.ContainsKey("A"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [Trait("Category", "Timing")]
    public void ANextArrayThatHoldsItselfEnds(int times)
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfArray chained = [];
        PdfReference reference = pdf.Objects.Add(chained);
        for (int i = 0; i < times; i++)
        {
            chained.Add(reference);
        }

        pdf.Catalog["OpenAction"] = new PdfDictionary { ["S"] = PdfName.Get("GoTo"), ["Next"] = reference };

        Bounded.Ends(() => PdfXConverter.Check(pdf, PdfXConformance.PdfX4));
    }

    [Fact]
    public void AChainThatManyBookmarksShareIsWalkedOnce()
    {
        using PdfDocument pdf = Outline(2000, "GoTo", out PdfDictionary head);

        long before = GC.GetAllocatedBytesForCurrentThread();
        PdfAReport report = PdfXConverter.Check(pdf, PdfXConformance.PdfX4, TestContext.Current.CancellationToken);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.DoesNotContain(report.Issues, i => i.Clause == "Actions");

        // Walked again for every bookmark, the chain alone allocates over 100 MB.
        Assert.True(allocated < 40_000_000, $"{allocated} bytes allocated");
    }

    [Fact]
    public void AScriptAtTheEndOfASharedChainIsFoundForEveryHolder()
    {
        using PdfDocument pdf = Outline(5, "JavaScript", out PdfDictionary head);
        PdfDictionary other = new() { ["S"] = PdfName.Get("GoTo"), ["Next"] = head["Next"] };
        pdf.Catalog["OpenAction"] = pdf.Objects.Add(other);

        // A holder looked at later, whose chain joins the one already walked a step before it.
        PdfDictionary step = new() { ["S"] = PdfName.Get("GoTo"), ["Next"] = head["Next"] };
        PdfDictionary late = new() { ["S"] = PdfName.Get("GoTo"), ["Next"] = pdf.Objects.Add(step) };
        pdf.Pages[0].Dictionary["Annots"] = new PdfArray
        {
            new PdfDictionary { ["Type"] = PdfName.Get("Annot"), ["Subtype"] = PdfName.Get("Link"), ["Rect"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(9), new PdfInteger(9) }, ["A"] = late },
        };

        Assert.Equal(7, PdfXConverter.Check(pdf, PdfXConformance.PdfX4, TestContext.Current.CancellationToken).Issues.Count(i => i.Clause == "Actions"));
        PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(head.ContainsKey("Next"));
        Assert.False(other.ContainsKey("Next"));
        Assert.False(late.ContainsKey("Next"));
    }

    /// <summary>A document whose bookmarks all run one chain of actions as long as they are many, ending in the last kind.</summary>
    private static PdfDocument Outline(int count, string last, out PdfDictionary head)
    {
        PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfDictionary action = new() { ["S"] = PdfName.Get(last) };
        for (int i = 1; i < count; i++)
        {
            action = new PdfDictionary { ["S"] = PdfName.Get("GoTo"), ["Next"] = pdf.Objects.Add(action) };
        }

        head = action;
        PdfReference shared = pdf.Objects.Add(head);
        PdfReference? next = null;
        for (int i = 0; i < count; i++)
        {
            PdfDictionary item = new() { ["Title"] = PdfString.FromText("Item"), ["A"] = shared };
            if (next is not null)
            {
                item["Next"] = next;
            }

            next = pdf.Objects.Add(item);
        }

        pdf.Catalog["Outlines"] = pdf.Objects.Add(new PdfDictionary { ["First"] = next! });
        return pdf;
    }

    [Fact]
    public void AChainThatNoLongerLeadsToAScriptIsKept()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfDictionary script = new() { ["S"] = PdfName.Get("JavaScript"), ["JS"] = PdfString.FromText("app.alert(1)") };
        PdfDictionary first = new() { ["S"] = PdfName.Get("GoTo"), ["Next"] = pdf.Objects.Add(script) };
        PdfReference shared = pdf.Objects.Add(first);
        PdfDictionary second = new() { ["S"] = PdfName.Get("GoTo"), ["Next"] = shared };
        PdfReference tail = pdf.Objects.Add(new PdfDictionary { ["Title"] = PdfString.FromText("Second"), ["A"] = pdf.Objects.Add(second) });
        PdfReference head = pdf.Objects.Add(new PdfDictionary { ["Title"] = PdfString.FromText("First"), ["A"] = shared, ["Next"] = tail });
        pdf.Catalog["Outlines"] = pdf.Objects.Add(new PdfDictionary { ["First"] = head });
        // Walks the chain while it still leads to the script.
        pdf.Catalog["OpenAction"] = pdf.Objects.Add(new PdfDictionary { ["S"] = PdfName.Get("GoTo"), ["Next"] = shared });

        PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(first.ContainsKey("Next"));
        Assert.True(second.ContainsKey("Next"));
    }

    [Fact]
    public void ALongArrayManyActionsShareCountsAgainstTheLimitOnWalkingAgain()
    {
        const int many = 2000;
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfReference script = pdf.Objects.Add(new PdfDictionary { ["S"] = PdfName.Get("JavaScript"), ["JS"] = PdfString.FromText("app.alert(1)") });
        PdfReference plain = pdf.Objects.Add(new PdfDictionary { ["S"] = PdfName.Get("GoTo") });
        PdfArray shared = [script];
        for (int i = 0; i < 5000; i++)
        {
            shared.Add(plain);
        }

        PdfReference array = pdf.Objects.Add(shared);
        PdfReference? next = null;
        for (int i = 0; i < many; i++)
        {
            PdfDictionary item = new() { ["Title"] = PdfString.FromText("Item"), ["A"] = pdf.Objects.Add(new PdfDictionary { ["S"] = PdfName.Get("GoTo"), ["Next"] = array }) };
            if (next is not null)
            {
                item["Next"] = next;
            }

            next = pdf.Objects.Add(item);
        }

        pdf.Catalog["Outlines"] = pdf.Objects.Add(new PdfDictionary { ["First"] = next! });

        long before = GC.GetAllocatedBytesForCurrentThread();
        PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: TestContext.Current.CancellationToken);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 80_000_000, $"{allocated} bytes allocated");
    }
}
