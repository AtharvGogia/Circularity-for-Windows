using System;
using System.Linq;
using Circularity;
using Circularity.Engine;
using Xunit;

namespace Circularity.UnitTests;

public class PagesTests
{
    private static Func<string, Operation, bool> FakePdfQueue(bool isLockedPdf = false, bool hasQpdf = true) => (file, op) =>
    {
        string ext = Formats.NormalizedExtension(file);
        return op switch
        {
            UnlockPdf => hasQpdf && ext == "pdf" && isLockedPdf,
            ProtectPdf => hasQpdf && ((ext == "pdf" && !isLockedPdf) || ext != "pdf"),
            ArrangePages or SplitPages => hasQpdf && ext == "pdf" && !isLockedPdf,
            ConvertTo { Target: "png" or "jpg" or "txt" } or CompressTo => ext == "pdf",
            CombineIntoPdf combine => combine.Files.All(f => Formats.NormalizedExtension(f) == "pdf" || Formats.KindOf(f) == FileKind.Image),
            ConvertTo { Target: "pdf" } => ext != "pdf",
            _ => false,
        };
    };

    // --- PageArrangement ---

    [Fact]
    public void PageArrangement_InitialState_HasNoChanges()
    {
        var model = new PageArrangement(4);
        Assert.Equal(4, model.Count);
        Assert.Equal(4, model.SourcePageCount);
        Assert.False(model.HasChanges);
        Assert.False(model.CanUndo);
        Assert.Equal(0, model.RotatedCount);
        Assert.Equal(0, model.DeletedCount);
        Assert.Equal(new[] { 0, 1, 2, 3 }, model.Pages.Select(p => p.SourceIndex).ToArray());
        Assert.Equal("4 pages", model.SummaryText());
    }

    [Fact]
    public void PageArrangement_MoveMultiSelection_ForwardBackwardAndToEnds()
    {
        var model = new PageArrangement(6); // [0, 1, 2, 3, 4, 5]

        // Move {1, 3} forward to gap 5 (before index 5 -> [0, 2, 4, 1, 3, 5])
        var (changed1, sel1) = model.Move(new[] { 1, 3 }, insertBeforeIndex: 5);
        Assert.True(changed1);
        Assert.Equal(new[] { 0, 2, 4, 1, 3, 5 }, model.Pages.Select(p => p.SourceIndex).ToArray());
        Assert.Equal(new[] { 3, 4 }, sel1);

        // Move {3, 4} (pages 1 and 3) backward to start (gap 0 -> [1, 3, 0, 2, 4, 5])
        var (changed2, sel2) = model.Move(sel1, insertBeforeIndex: 0);
        Assert.True(changed2);
        Assert.Equal(new[] { 1, 3, 0, 2, 4, 5 }, model.Pages.Select(p => p.SourceIndex).ToArray());
        Assert.Equal(new[] { 0, 1 }, sel2);

        // Move {0, 1} to the very end (gap 6 -> [0, 2, 4, 5, 1, 3])
        var (changed3, sel3) = model.Move(sel2, insertBeforeIndex: 6);
        Assert.True(changed3);
        Assert.Equal(new[] { 0, 2, 4, 5, 1, 3 }, model.Pages.Select(p => p.SourceIndex).ToArray());
        Assert.Equal(new[] { 4, 5 }, sel3);

        // Dropping at same position is a no-op and doesn't add an undo step
        var (changed4, sel4) = model.Move(sel3, insertBeforeIndex: 6);
        Assert.False(changed4);
        Assert.Equal(new[] { 4, 5 }, sel4);
    }

    [Fact]
    public void PageArrangement_MoveBy_ShiftsSelectionAndStopsAtEnds()
    {
        var model = new PageArrangement(5); // [0, 1, 2, 3, 4]

        // Contiguous selection shifted left
        var (changed1, sel1) = model.MoveBy(new[] { 2, 3 }, -1);
        Assert.True(changed1);
        Assert.Equal(new[] { 0, 2, 3, 1, 4 }, model.Pages.Select(p => p.SourceIndex).ToArray());
        Assert.Equal(new[] { 1, 2 }, sel1);

        // Shift left to start
        var (changed2, sel2) = model.MoveBy(sel1, -1);
        Assert.True(changed2);
        Assert.Equal(new[] { 2, 3, 0, 1, 4 }, model.Pages.Select(p => p.SourceIndex).ToArray());
        Assert.Equal(new[] { 0, 1 }, sel2);

        // Already at start -> refused
        var (changed3, sel3) = model.MoveBy(sel2, -1);
        Assert.False(changed3);
        Assert.Equal(new[] { 0, 1 }, sel3);

        // Non-contiguous selection {0, 2} shifted right -> {1, 3}
        var (changed4, sel4) = model.MoveBy(new[] { 0, 2 }, +1);
        Assert.True(changed4);
        Assert.Equal(new[] { 3, 2, 1, 0, 4 }, model.Pages.Select(p => p.SourceIndex).ToArray());
        Assert.Equal(new[] { 1, 3 }, sel4);

        // Already at right end -> {3, 4} refused
        var (changed5, sel5) = model.MoveBy(new[] { 3, 4 }, +1);
        Assert.False(changed5);
        Assert.Equal(new[] { 3, 4 }, sel5);
    }

    [Fact]
    public void PageArrangement_Rotate_WrapsAroundBothWays()
    {
        var model = new PageArrangement(3);

        Assert.True(model.Rotate(new[] { 1 }, +90));
        Assert.Equal(90, model.Pages[1].Rotation);
        Assert.True(model.Rotate(new[] { 1 }, +90));
        Assert.Equal(180, model.Pages[1].Rotation);
        Assert.True(model.Rotate(new[] { 1 }, +90));
        Assert.Equal(270, model.Pages[1].Rotation);
        Assert.True(model.Rotate(new[] { 1 }, +90));
        Assert.Equal(0, model.Pages[1].Rotation);
        Assert.False(model.HasChanges);

        // Counter-clockwise wrap
        Assert.True(model.Rotate(new[] { 0, 2 }, -90));
        Assert.Equal(270, model.Pages[0].Rotation);
        Assert.Equal(270, model.Pages[2].Rotation);
        Assert.Equal(2, model.RotatedCount);
        Assert.Equal("3 pages, 2 rotated", model.SummaryText());
    }

    [Fact]
    public void PageArrangement_Delete_RefusesDeletingLastOrAllPages()
    {
        var model = new PageArrangement(3);

        // Refuses deleting every page
        Assert.False(model.Delete(new[] { 0, 1, 2 }));
        Assert.Equal(3, model.Count);
        Assert.False(model.CanUndo);

        // Deleting 2 of 3 succeeds
        Assert.True(model.Delete(new[] { 0, 2 }));
        Assert.Equal(new[] { 1 }, model.Pages.Select(p => p.SourceIndex).ToArray());
        Assert.Equal("1 of 3 pages", model.SummaryText());

        // Refuses deleting the last remaining page
        Assert.False(model.Delete(new[] { 0 }));
        Assert.Equal(1, model.Count);
    }

    [Fact]
    public void PageArrangement_UndoAndReset_RestoreStatesMultiStep()
    {
        var model = new PageArrangement(4);

        model.Rotate(new[] { 0 }, +90);
        model.Move(new[] { 3 }, 0);
        model.Delete(new[] { 2 });
        Assert.Equal(3, model.Count);
        Assert.Equal("3 of 4 pages, 1 rotated", model.SummaryText());

        // Reset restores initial state, and Reset itself can be undone
        Assert.True(model.Reset());
        Assert.False(model.HasChanges);
        Assert.Equal(4, model.Count);
        Assert.Equal(0, model.RotatedCount);

        // Undo Reset
        Assert.True(model.Undo());
        Assert.Equal(3, model.Count);
        Assert.Equal(1, model.RotatedCount);

        // Undo Delete, Move, Rotate
        Assert.True(model.Undo());
        Assert.Equal(4, model.Count);
        Assert.True(model.Undo());
        Assert.Equal(new[] { 0, 1, 2, 3 }, model.Pages.Select(p => p.SourceIndex).ToArray());
        Assert.True(model.Undo());
        Assert.False(model.HasChanges);
        Assert.False(model.CanUndo);
        Assert.False(model.Undo());
    }

    [Fact]
    public void PageArrangement_SelectionInOrder_KeepsCurrentOrderAndRotations()
    {
        var model = new PageArrangement(5);
        model.Move(new[] { 4 }, 0); // [4, 0, 1, 2, 3]
        model.Rotate(new[] { 0, 3 }, +90);

        // Passed unsorted with duplicates -> returned in current display order
        var extracted = model.SelectionInOrder(new[] { 3, 0, 3 });
        Assert.Equal(new[] { new PageRef(4, 90), new PageRef(2, 90) }, extracted);
    }

    [Fact]
    public void PageArrangement_SplitRanges_ChunksCorrectly()
    {
        var perPage = PageArrangement.SplitRanges(3, 1);
        Assert.Equal(new[] { (0, 1), (1, 1), (2, 1) }, perPage);

        var everyFour = PageArrangement.SplitRanges(6, 4);
        Assert.Equal(new[] { (0, 4), (4, 2) }, everyFour);

        var singleChunk = PageArrangement.SplitRanges(4, 10);
        Assert.Equal(new[] { (0, 4) }, singleChunk);
    }

    // --- Range text & converter helpers ---

    [Fact]
    public void PdfPagesConverter_BuildPageRangeText_CollapsesConsecutiveRuns()
    {
        Assert.Equal("1-5", PdfPagesConverter.BuildPageRangeText(Enumerable.Range(0, 5).Select(i => new PageRef(i)).ToArray()));
        Assert.Equal("3,1,5-7", PdfPagesConverter.BuildPageRangeText(new[] { 2, 0, 4, 5, 6 }.Select(i => new PageRef(i)).ToArray()));
        Assert.Equal("4,3,2,1", PdfPagesConverter.BuildPageRangeText(new[] { 3, 2, 1, 0 }.Select(i => new PageRef(i)).ToArray()));
        Assert.Equal("2", PdfPagesConverter.BuildPageRangeText(new[] { new PageRef(1) }));
    }

    [Fact]
    public void PdfPagesConverter_BuildRotateArguments_UsesOutputPositionsAndCollapsesRuns()
    {
        var pages = new[]
        {
            new PageRef(5, 90),  // out 1: +90
            new PageRef(2, 90),  // out 2: +90
            new PageRef(0, 0),   // out 3: none
            new PageRef(1, 180), // out 4: +180
            new PageRef(3, 90),  // out 5: +90
            new PageRef(4, 270), // out 6: +270
        };

        var args = PdfPagesConverter.BuildRotateArguments(pages);
        Assert.Equal(new[] { "--rotate=+90:1-2,5", "--rotate=+180:4", "--rotate=+270:6" }, args);
    }

    [Fact]
    public void PdfPagesConverter_FormatSplitFileName_PadsAndFormatsRanges()
    {
        Assert.Equal("report 01.pdf", PdfPagesConverter.FormatSplitFileName("report", 1, 1, 2));
        Assert.Equal("report 01-04.pdf", PdfPagesConverter.FormatSplitFileName("report", 1, 4, 2));
        Assert.Equal("report 05-06.pdf", PdfPagesConverter.FormatSplitFileName("report", 5, 6, 2));
        Assert.Equal("report 009-012.pdf", PdfPagesConverter.FormatSplitFileName("report", 9, 12, 3));
    }

    [Fact]
    public void PdfPagesConverter_TimeoutScalesUpFromTwoMinutes()
    {
        Assert.True(PdfPagesConverter.TimeoutFor(10_000, 5) >= TimeSpan.FromMinutes(2));
        Assert.True(PdfPagesConverter.TimeoutFor(200L * 1024 * 1024, 1000) > PdfPagesConverter.TimeoutFor(10_000, 5));
        Assert.True(PdfPagesConverter.TimeoutFor(10L * 1024 * 1024 * 1024, 50_000) <= TimeSpan.FromMinutes(10));
    }

    // --- Formats & Wheel integration ---

    [Fact]
    public void Formats_OffersPagesOnlyForSingleUnlockedPdfWhenQpdfAvailable()
    {
        // Single unlocked PDF with qpdf -> offered
        var (_, onePdf) = Formats.ActionsFor(new[] { "report.pdf" }, FakePdfQueue(isLockedPdf: false, hasQpdf: true));
        Assert.Contains("pages", onePdf.Select(a => a.Id));

        // Two unlocked PDFs -> NOT offered (Combine is offered instead)
        var (_, twoPdfs) = Formats.ActionsFor(new[] { "a.pdf", "b.pdf" }, FakePdfQueue(isLockedPdf: false, hasQpdf: true));
        Assert.DoesNotContain("pages", twoPdfs.Select(a => a.Id));
        Assert.Contains("combine", twoPdfs.Select(a => a.Id));

        // Locked PDF -> ONLY Unlock
        var (_, locked) = Formats.ActionsFor(new[] { "secret.pdf" }, FakePdfQueue(isLockedPdf: true, hasQpdf: true));
        Assert.Equal(new[] { "unlock" }, locked.Select(a => a.Id).ToArray());

        // DOCX -> NOT offered (even with permissive stub)
        var (_, docx) = Formats.ActionsFor(new[] { "doc.docx" }, FakePdfQueue(isLockedPdf: false, hasQpdf: true));
        Assert.DoesNotContain("pages", docx.Select(a => a.Id));
        var (_, docxPermissive) = Formats.ActionsFor(new[] { "doc.docx" }, (_, _) => true);
        Assert.DoesNotContain("pages", docxPermissive.Select(a => a.Id));

        // No qpdf -> NOT offered
        var (_, noQpdf) = Formats.ActionsFor(new[] { "report.pdf" }, FakePdfQueue(isLockedPdf: false, hasQpdf: false));
        Assert.DoesNotContain("pages", noQpdf.Select(a => a.Id));
    }

    [Fact]
    public void Formats_PagesIsDialogToolInSettingsAndNeverWatchedFolderAction()
    {
        var all = Formats.AllButtonsFor(FileKind.Document, new Settings());
        var pages = Assert.Single(all, a => a.Kind == WheelActionKind.Pages);
        Assert.True(pages.OpensDialog);
        Assert.Equal("pages", pages.Id);
        Assert.Equal("Pages", pages.Label);

        Assert.False(Formats.Suits("report.pdf", new ArrangePages(new[] { new PageRef(0) }), null));
        Assert.False(Formats.Suits("report.pdf", new SplitPages(new[] { new PageRef(0) }, 1), null));

        // Single PDF stays well within the 16-button wheel cap.
        int maxWheel = WheelView.MaxRingButtons - 1 + WheelView.MaxArcButtons;
        var (_, singlePdfActions) = Formats.ActionsFor(new[] { "report.pdf" }, FakePdfQueue());
        Assert.True(singlePdfActions.Length <= maxWheel);
    }

    [Fact]
    public void Operations_ArrangeAndSplitSuffixesMatchSpec()
    {
        var edited = new ArrangePages(new[] { new PageRef(0) });
        var extracted = new ArrangePages(new[] { new PageRef(0) }, Extract: true);
        var split = new SplitPages(new[] { new PageRef(0), new PageRef(1) }, 1);

        Assert.Equal("edited", edited.NameSuffix);
        Assert.Equal("pages", extracted.NameSuffix);
        Assert.Equal("split", split.NameSuffix);
    }
}
