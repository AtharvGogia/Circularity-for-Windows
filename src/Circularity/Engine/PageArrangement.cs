using System;
using System.Collections.Generic;
using System.Linq;

namespace Circularity.Engine;

/// <summary>
/// UI-free model of a PDF's page order, per-page rotations, deletions and undo history.
/// Every mutation keeps at least one page and records a snapshot so Undo restores prior steps.
/// </summary>
internal sealed class PageArrangement
{
    private readonly Stack<PageRef[]> _undo = new();
    private List<PageRef> _pages;

    public PageArrangement(int sourcePageCount)
    {
        if (sourcePageCount < 1)
            throw new ArgumentOutOfRangeException(nameof(sourcePageCount), "A PDF must have at least one page.");

        SourcePageCount = sourcePageCount;
        _pages = InitialPages(sourcePageCount);
    }

    public int SourcePageCount { get; }

    public IReadOnlyList<PageRef> Pages => _pages;

    public int Count => _pages.Count;

    public bool CanUndo => _undo.Count > 0;

    public int RotatedCount => _pages.Count(p => p.Rotation != 0);

    public int DeletedCount => SourcePageCount - _pages.Count;

    /// <summary>True when pages have been reordered, rotated or deleted compared to the original PDF.</summary>
    public bool HasChanges
    {
        get
        {
            if (_pages.Count != SourcePageCount)
                return true;
            for (int i = 0; i < _pages.Count; i++)
            {
                if (_pages[i].SourceIndex != i || _pages[i].Rotation != 0)
                    return true;
            }
            return false;
        }
    }

    /// <summary>Folds any multiple-of-90 rotation into 0, 90, 180 or 270 degrees clockwise.</summary>
    public static int NormalizeRotation(int degrees)
    {
        int snapped = ((degrees % 360) + 360) % 360;
        if (snapped % 90 != 0)
            throw new ArgumentOutOfRangeException(nameof(degrees), "Page rotation must be a multiple of 90 degrees.");
        return snapped;
    }

    /// <summary>Rotates the pages at <paramref name="positions"/> clockwise by <paramref name="deltaDegrees"/>.</summary>
    public bool Rotate(IEnumerable<int> positions, int deltaDegrees)
    {
        int delta = NormalizeRotation(deltaDegrees);
        if (delta == 0)
            return false;

        int[] valid = ValidSortedUnique(positions);
        if (valid.Length == 0)
            return false;

        PushUndo();
        foreach (int index in valid)
            _pages[index] = _pages[index].RotatedBy(delta);
        return true;
    }

    /// <summary>Deletes the pages at <paramref name="positions"/>. Refuses if that would leave no pages.</summary>
    public bool Delete(IEnumerable<int> positions)
    {
        int[] valid = ValidSortedUnique(positions);
        if (valid.Length == 0 || valid.Length >= _pages.Count)
            return false;

        PushUndo();
        var toRemove = new HashSet<int>(valid);
        var kept = new List<PageRef>(_pages.Count - valid.Length);
        for (int i = 0; i < _pages.Count; i++)
        {
            if (!toRemove.Contains(i))
                kept.Add(_pages[i]);
        }
        _pages = kept;
        return true;
    }

    /// <summary>
    /// Moves the pages at <paramref name="selectedPositions"/> (keeping their relative order) to sit
    /// before gap <paramref name="insertBeforeIndex"/> (0 .. Count). Returns whether the order changed
    /// and the moved pages' new positions.
    /// </summary>
    public (bool Changed, int[] NewSelection) Move(IEnumerable<int> selectedPositions, int insertBeforeIndex)
    {
        int[] selected = ValidSortedUnique(selectedPositions);
        if (selected.Length == 0)
            return (false, Array.Empty<int>());

        int gap = Math.Clamp(insertBeforeIndex, 0, _pages.Count);
        var selectedSet = new HashSet<int>(selected);
        var moved = new List<PageRef>(selected.Length);
        var remaining = new List<PageRef>(_pages.Count - selected.Length);
        int removedBeforeGap = 0;

        for (int i = 0; i < _pages.Count; i++)
        {
            if (selectedSet.Contains(i))
            {
                moved.Add(_pages[i]);
                if (i < gap)
                    removedBeforeGap++;
            }
            else
            {
                remaining.Add(_pages[i]);
            }
        }

        int insertAt = Math.Clamp(gap - removedBeforeGap, 0, remaining.Count);
        var next = new List<PageRef>(_pages.Count);
        next.AddRange(remaining.Take(insertAt));
        next.AddRange(moved);
        next.AddRange(remaining.Skip(insertAt));

        if (next.SequenceEqual(_pages))
            return (false, selected);

        PushUndo();
        _pages = next;
        int[] newSelection = new int[moved.Count];
        for (int i = 0; i < moved.Count; i++)
            newSelection[i] = insertAt + i;
        return (true, newSelection);
    }

    /// <summary>
    /// Shifts selected pages one or more positions left (negative <paramref name="delta"/>) or right
    /// (positive), stopping at the ends. Used for Alt+Left and Alt+Right.
    /// </summary>
    public (bool Changed, int[] NewSelection) MoveBy(IEnumerable<int> selectedPositions, int delta)
    {
        int[] selected = ValidSortedUnique(selectedPositions);
        if (selected.Length == 0 || delta == 0)
            return (false, selected);

        int count = _pages.Count;
        var next = new List<PageRef>(_pages);
        var isSelected = new bool[count];
        foreach (int index in selected)
            isSelected[index] = true;

        bool changed = false;
        int steps = Math.Abs(delta);
        if (delta < 0)
        {
            for (int step = 0; step < steps; step++)
            {
                for (int i = 1; i < count; i++)
                {
                    if (isSelected[i] && !isSelected[i - 1])
                    {
                        (next[i - 1], next[i]) = (next[i], next[i - 1]);
                        (isSelected[i - 1], isSelected[i]) = (true, false);
                        changed = true;
                    }
                }
            }
        }
        else
        {
            for (int step = 0; step < steps; step++)
            {
                for (int i = count - 2; i >= 0; i--)
                {
                    if (isSelected[i] && !isSelected[i + 1])
                    {
                        (next[i + 1], next[i]) = (next[i], next[i + 1]);
                        (isSelected[i + 1], isSelected[i]) = (true, false);
                        changed = true;
                    }
                }
            }
        }

        if (!changed)
            return (false, selected);

        PushUndo();
        _pages = next;
        var newSelection = new List<int>(selected.Length);
        for (int i = 0; i < count; i++)
        {
            if (isSelected[i])
                newSelection.Add(i);
        }
        return (true, newSelection.ToArray());
    }

    /// <summary>Restores the previous arrangement from the undo stack.</summary>
    public bool Undo()
    {
        if (_undo.Count == 0)
            return false;
        _pages = _undo.Pop().ToList();
        return true;
    }

    /// <summary>Restores the original page order and clears all rotations. Can itself be undone.</summary>
    public bool Reset()
    {
        if (!HasChanges)
            return false;
        PushUndo();
        _pages = InitialPages(SourcePageCount);
        return true;
    }

    /// <summary>Returns the pages at <paramref name="selectedPositions"/> in their current display order.</summary>
    public IReadOnlyList<PageRef> SelectionInOrder(IEnumerable<int> selectedPositions)
    {
        int[] valid = ValidSortedUnique(selectedPositions);
        var result = new PageRef[valid.Length];
        for (int i = 0; i < valid.Length; i++)
            result[i] = _pages[valid[i]];
        return result;
    }

    /// <summary>Splits the current pages into consecutive parts of at most <paramref name="pagesPerFile"/> pages.</summary>
    public IReadOnlyList<IReadOnlyList<PageRef>> Split(int pagesPerFile) => Split(_pages, pagesPerFile);

    /// <summary>Splits <paramref name="pages"/> into consecutive parts of at most <paramref name="pagesPerFile"/> pages.</summary>
    public static IReadOnlyList<IReadOnlyList<PageRef>> Split(IReadOnlyList<PageRef> pages, int pagesPerFile)
    {
        var ranges = SplitRanges(pages.Count, pagesPerFile);
        var parts = new List<IReadOnlyList<PageRef>>(ranges.Count);
        foreach (var (start, count) in ranges)
        {
            var chunk = new PageRef[count];
            for (int i = 0; i < count; i++)
                chunk[i] = pages[start + i];
            parts.Add(chunk);
        }
        return parts;
    }

    /// <summary>Computes 0-based (Start, Count) chunks for splitting <paramref name="pageCount"/> pages into groups of <paramref name="pagesPerFile"/>.</summary>
    public static IReadOnlyList<(int Start, int Count)> SplitRanges(int pageCount, int pagesPerFile)
    {
        if (pageCount < 1)
            throw new ArgumentOutOfRangeException(nameof(pageCount), "Page count must be at least 1.");
        if (pagesPerFile < 1)
            throw new ArgumentOutOfRangeException(nameof(pagesPerFile), "Pages per file must be at least 1.");

        var ranges = new List<(int Start, int Count)>((pageCount + pagesPerFile - 1) / pagesPerFile);
        for (int start = 0; start < pageCount; start += pagesPerFile)
            ranges.Add((start, Math.Min(pagesPerFile, pageCount - start)));
        return ranges;
    }

    /// <summary>Live header summary, e.g. "12 pages" or "10 of 12 pages, 2 rotated".</summary>
    public string SummaryText()
    {
        string baseText = _pages.Count == SourcePageCount
            ? (SourcePageCount == 1 ? "1 page" : $"{SourcePageCount} pages")
            : $"{_pages.Count} of {SourcePageCount} pages";

        int rotated = RotatedCount;
        if (rotated > 0)
            return $"{baseText}, {rotated} rotated";
        if (_pages.Count == SourcePageCount && HasChanges)
            return $"{baseText}, reordered";
        return baseText;
    }

    private void PushUndo() => _undo.Push(_pages.ToArray());

    private int[] ValidSortedUnique(IEnumerable<int> positions) =>
        positions.Where(i => i >= 0 && i < _pages.Count).Distinct().OrderBy(i => i).ToArray();

    private static List<PageRef> InitialPages(int count)
    {
        var list = new List<PageRef>(count);
        for (int i = 0; i < count; i++)
            list.Add(new PageRef(i, 0));
        return list;
    }
}
