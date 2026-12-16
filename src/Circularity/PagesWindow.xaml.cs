using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Circularity.Engine;

namespace Circularity;

/// <summary>
/// Lets the user reorder, rotate, delete, extract and split pages of a single unlocked PDF
/// without touching the original file. Thumbnails render lazily on a background thread through
/// PDFium so large PDFs open quickly.
/// </summary>
internal partial class PagesWindow : Window
{
    private const double AutoScrollMargin = 48;
    private const double MaxAutoScrollStep = 20;

    private readonly string _pdfPath;
    private readonly Color _accent;
    private readonly PageArrangement _arrangement;
    private readonly HashSet<int> _selected = new();
    private readonly DispatcherTimer _autoScrollTimer;

    private PageThumbnailLoader? _loader;
    private PdfiumDocument? _pendingDocument;
    private int _focusIndex = -1;
    private int _anchorIndex = -1;

    // Drag-to-reorder state.
    private bool _pointerDownOnTile;
    private int _pressedIndex = -1;
    private int _pendingCollapseIndex = -1;
    private Point _dragStartPoint;
    private bool _isDragging;
    private int _dragInsertionGap = -1;

    /// <summary>The operation chosen by Save, Extract or Split when the window closes with true.</summary>
    public Operation? Result { get; private set; }

    internal PageArrangement Arrangement => _arrangement;

    internal IReadOnlyCollection<int> SelectedIndices => _selected;

    internal bool AreVisibleThumbnailsLoaded => _loader?.ArePrioritizedLoaded ?? false;

    public PagesWindow(string pdfPath, Color? accent = null)
    {
        _pdfPath = pdfPath;
        _accent = accent ?? (Color)ColorConverter.ConvertFromString(Settings.DefaultAccent);

        // Open once up front to validate readability and get the page count immediately.
        var document = PdfiumDocument.Open(pdfPath);
        int pageCount;
        try
        {
            pageCount = document.PageCount;
            if (pageCount < 1)
                throw new InvalidOperationException("This PDF doesn't have any pages.");
        }
        catch
        {
            document.Dispose();
            throw;
        }

        _pendingDocument = document;
        _arrangement = new PageArrangement(pageCount);

        InitializeComponent();

        string fileName = Path.GetFileName(pdfPath);
        Title = $"Pages - {fileName}";
        Heading.Text = fileName;
        if (pageCount == 1)
            EveryNBox.Text = "1";

        _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _autoScrollTimer.Tick += AutoScroll_Tick;

        ThumbGrid.VisibleRangeChanged += (_, _) => UpdateThumbnailPriorities();
        ThumbGrid.TileMouseDown += OnTileMouseDown;
        ThumbGrid.TileMouseUp += OnTileMouseUp;
        ThumbGrid.TileGotFocus += OnTileGotFocus;
        ThumbGrid.MouseLeftButtonDown += OnGridBackgroundMouseDown;
        ThumbGrid.MouseMove += OnGridMouseMove;
        ThumbGrid.MouseLeftButtonUp += OnGridMouseUp;
        ThumbGrid.LostMouseCapture += (_, _) => CancelDrag();

        PreviewKeyDown += OnWindowPreviewKeyDown;
        Loaded += OnWindowLoaded;
        Closed += OnWindowClosed;

        RefreshUi();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ApplySurfaceTheme();

        if (_pendingDocument != null)
        {
            double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int thumbMaxSide = (int)Math.Ceiling(160 * Math.Clamp(dpiScale, 1.0, 2.5));
            var doc = _pendingDocument;
            _pendingDocument = null;
            _loader = new PageThumbnailLoader(doc, thumbMaxSide, OnThumbnailRendered);
            UpdateThumbnailPriorities();
        }

        WindowHelpers.ForceForeground(this);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _autoScrollTimer.Stop();
        _loader?.Dispose();
        _loader = null;
        _pendingDocument?.Dispose();
        _pendingDocument = null;
    }

    private void ApplySurfaceTheme()
    {
        bool isDark = ThemeMode == ThemeMode.Dark
            || (ThemeMode == ThemeMode.System && Theme.IsDark(AppTheme.System));

        ThumbGrid.ConfigureTheme(isDark, _accent);

        GridSurface.Background = new SolidColorBrush(isDark
            ? Color.FromArgb(0x24, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x0A, 0x00, 0x00, 0x00));
        GridSurface.BorderBrush = new SolidColorBrush(isDark
            ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x20, 0x00, 0x00, 0x00));

        SplitPopupBorder.Background = new SolidColorBrush(isDark
            ? Color.FromRgb(0x2C, 0x2C, 0x2C)
            : Color.FromRgb(0xFF, 0xFF, 0xFF));
        SplitPopupBorder.BorderBrush = new SolidColorBrush(isDark
            ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x26, 0x00, 0x00, 0x00));

        SplitSeparator.Background = new SolidColorBrush(isDark
            ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x1E, 0x00, 0x00, 0x00));
    }

    private void OnThumbnailRendered(int sourceIndex, System.Windows.Media.Imaging.BitmapSource bitmap)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (_loader == null)
                return;
            ThumbGrid.NotifyThumbnailReady(sourceIndex, bitmap);
        });
    }

    private void UpdateThumbnailPriorities()
    {
        if (_loader == null || _arrangement.Count == 0)
            return;

        var (first, last) = ThumbGrid.VisibleRange;
        if (first < 0 || last < first)
        {
            first = 0;
            last = Math.Min(_arrangement.Count - 1, 15);
        }

        // Visible tiles first, then one buffer row below and above so scrolling feels instant.
        int cols = Math.Max(1, ThumbGrid.Columns);
        int bufferBefore = Math.Max(0, first - cols);
        int bufferAfter = Math.Min(_arrangement.Count - 1, last + cols);

        var order = new List<int>(bufferAfter - bufferBefore + 1);
        for (int i = first; i <= last && i < _arrangement.Count; i++)
            order.Add(_arrangement.Pages[i].SourceIndex);
        for (int i = last + 1; i <= bufferAfter; i++)
            order.Add(_arrangement.Pages[i].SourceIndex);
        for (int i = first - 1; i >= bufferBefore; i--)
            order.Add(_arrangement.Pages[i].SourceIndex);

        _loader.SetPriority(order);
    }

    private void RefreshUi()
    {
        // Prune any out-of-range selection or focus indices after deletes/undo.
        _selected.RemoveWhere(i => i < 0 || i >= _arrangement.Count);
        if (_focusIndex >= _arrangement.Count)
            _focusIndex = _arrangement.Count - 1;
        if (_anchorIndex >= _arrangement.Count)
            _anchorIndex = _arrangement.Count - 1;

        SummaryText.Text = _arrangement.SummaryText();

        int selectedCount = _selected.Count;
        bool hasSelection = selectedCount > 0;
        bool canDelete = hasSelection && selectedCount < _arrangement.Count;

        RotateLeftButton.IsEnabled = hasSelection;
        RotateRightButton.IsEnabled = hasSelection;
        DeleteButton.IsEnabled = canDelete;
        DeleteButton.ToolTip = hasSelection && !canDelete
            ? "Keep at least one page"
            : "Delete (Del)";
        UndoButton.IsEnabled = _arrangement.CanUndo;
        ResetButton.IsEnabled = _arrangement.HasChanges;
        SaveButton.IsEnabled = _arrangement.HasChanges;

        SelectionHint.Text = selectedCount switch
        {
            0 => "Drag to reorder, or Alt+Left / Alt+Right",
            1 => "1 page selected",
            _ => $"{selectedCount} pages selected",
        };

        ExtractSelectedButton.IsEnabled = hasSelection;
        ExtractSelectedLabel.Text = selectedCount > 0
            ? $"Just the selected pages ({selectedCount})"
            : "Just the selected pages";
        UpdateEveryNValidation();

        ThumbGrid.SetData(
            _arrangement.Pages,
            _selected,
            _focusIndex,
            sourceIndex => _loader?.TryGet(sourceIndex));

        UpdateThumbnailPriorities();
    }

    // --- Mouse selection and drag-to-reorder ---

    private void OnTileMouseDown(int index, MouseButtonEventArgs e)
    {
        if (index < 0 || index >= _arrangement.Count)
            return;

        if (SplitPopup.IsOpen)
            SplitPopup.IsOpen = false;

        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0;
        bool shift = (mods & ModifierKeys.Shift) != 0;

        _pendingCollapseIndex = -1;

        if (shift)
        {
            int anchor = _anchorIndex >= 0 ? _anchorIndex : 0;
            if (!ctrl)
                _selected.Clear();
            int from = Math.Min(anchor, index);
            int to = Math.Max(anchor, index);
            for (int i = from; i <= to; i++)
                _selected.Add(i);
            _focusIndex = index;
        }
        else if (ctrl)
        {
            if (!_selected.Remove(index))
                _selected.Add(index);
            _anchorIndex = index;
            _focusIndex = index;
        }
        else if (_selected.Contains(index))
        {
            // Keep multi-selection intact in case the user is starting a drag; collapse on MouseUp if not.
            _pendingCollapseIndex = index;
            _focusIndex = index;
        }
        else
        {
            _selected.Clear();
            _selected.Add(index);
            _anchorIndex = index;
            _focusIndex = index;
        }

        _pointerDownOnTile = true;
        _pressedIndex = index;
        _dragStartPoint = e.GetPosition(ThumbGrid);

        RefreshUi();
        ThumbGrid.FocusTile(index);
        e.Handled = true;
    }

    private void OnTileMouseUp(int index, MouseButtonEventArgs e)
    {
        if (_isDragging)
        {
            FinishDrag();
            e.Handled = true;
            return;
        }

        if (_pointerDownOnTile && _pendingCollapseIndex == index)
        {
            _selected.Clear();
            _selected.Add(index);
            _anchorIndex = index;
            _focusIndex = index;
            RefreshUi();
        }

        _pointerDownOnTile = false;
        _pendingCollapseIndex = -1;
        _pressedIndex = -1;
        e.Handled = true;
    }

    private void OnGridBackgroundMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SplitPopup.IsOpen)
            SplitPopup.IsOpen = false;

        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0 && _selected.Count > 0)
        {
            _selected.Clear();
            _anchorIndex = -1;
            RefreshUi();
        }
    }

    private void OnGridMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pointerDownOnTile || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point current = e.GetPosition(ThumbGrid);
        if (!_isDragging)
        {
            if (_selected.Count == 0 || !_selected.Contains(_pressedIndex))
                return;
            if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            _isDragging = true;
            _pendingCollapseIndex = -1;
            ThumbGrid.CaptureMouse();
            ThumbGrid.SetDraggingVisual(true);
            _autoScrollTimer.Start();
        }

        _dragInsertionGap = ThumbGrid.ShowInsertionAt(current);
    }

    private void OnGridMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDragging)
        {
            FinishDrag();
            e.Handled = true;
            return;
        }

        _pointerDownOnTile = false;
        _pendingCollapseIndex = -1;
        _pressedIndex = -1;
    }

    private void FinishDrag()
    {
        int gap = _dragInsertionGap;
        EndDragState();

        if (gap >= 0 && _selected.Count > 0)
        {
            var (changed, newSelection) = _arrangement.Move(_selected, gap);
            if (changed)
            {
                ApplySelection(newSelection, focusIndex: newSelection[0]);
                return;
            }
        }
        RefreshUi();
    }

    private void CancelDrag()
    {
        if (!_isDragging && !_pointerDownOnTile)
            return;
        EndDragState();
        RefreshUi();
    }

    private void EndDragState()
    {
        _autoScrollTimer.Stop();
        _isDragging = false;
        _pointerDownOnTile = false;
        _pendingCollapseIndex = -1;
        _pressedIndex = -1;
        _dragInsertionGap = -1;
        ThumbGrid.HideInsertion();
        ThumbGrid.SetDraggingVisual(false);
        if (ThumbGrid.IsMouseCaptured)
            ThumbGrid.ReleaseMouseCapture();
    }

    private void AutoScroll_Tick(object? sender, EventArgs e)
    {
        if (!_isDragging)
        {
            _autoScrollTimer.Stop();
            return;
        }

        Point inScroll = Mouse.GetPosition(GridScroll);
        double viewportHeight = GridScroll.ViewportHeight;
        double delta = 0;

        if (inScroll.Y < AutoScrollMargin)
            delta = -MaxAutoScrollStep * Math.Clamp((AutoScrollMargin - inScroll.Y) / AutoScrollMargin, 0.15, 1.0);
        else if (inScroll.Y > viewportHeight - AutoScrollMargin)
            delta = MaxAutoScrollStep * Math.Clamp((inScroll.Y - (viewportHeight - AutoScrollMargin)) / AutoScrollMargin, 0.15, 1.0);

        if (Math.Abs(delta) > 0.5)
        {
            ThumbGrid.SetVerticalOffset(ThumbGrid.VerticalOffset + delta);
            _dragInsertionGap = ThumbGrid.ShowInsertionAt(Mouse.GetPosition(ThumbGrid));
        }
    }

    private void OnTileGotFocus(int index)
    {
        if (index >= 0 && index < _arrangement.Count)
            _focusIndex = index;
    }

    // --- Keyboard handling ---

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            if (_isDragging)
            {
                CancelDrag();
                e.Handled = true;
                return;
            }
            if (SplitPopup.IsOpen)
            {
                SplitPopup.IsOpen = false;
                SplitButton.Focus();
                e.Handled = true;
                return;
            }
            // Otherwise let CancelButton (IsCancel="True") close the window.
            return;
        }

        // Let the user edit the "Every N pages" box normally without grid shortcuts interfering.
        if (EveryNBox.IsKeyboardFocusWithin)
            return;

        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0;
        bool shift = (mods & ModifierKeys.Shift) != 0;
        bool alt = (mods & ModifierKeys.Alt) != 0;

        if (ctrl && !alt)
        {
            switch (key)
            {
                case Key.A:
                    SelectAll();
                    e.Handled = true;
                    return;
                case Key.L:
                    RotateSelected(-90);
                    e.Handled = true;
                    return;
                case Key.R:
                    RotateSelected(+90);
                    e.Handled = true;
                    return;
                case Key.Z:
                    UndoLast();
                    e.Handled = true;
                    return;
            }
        }

        if (alt && !ctrl && !shift)
        {
            if (key == Key.Left)
            {
                MoveSelectedBy(-1);
                e.Handled = true;
                return;
            }
            if (key == Key.Right)
            {
                MoveSelectedBy(+1);
                e.Handled = true;
                return;
            }
        }

        if (key == Key.Delete && !ctrl && !alt)
        {
            DeleteSelected();
            e.Handled = true;
            return;
        }

        if (!alt && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
        {
            if (HandleArrowNavigation(key, ctrl, shift))
                e.Handled = true;
            return;
        }

        if (key == Key.Space && !alt && ThumbGrid.IsKeyboardFocusWithin && _focusIndex >= 0 && _focusIndex < _arrangement.Count)
        {
            if (ctrl)
            {
                if (!_selected.Remove(_focusIndex))
                    _selected.Add(_focusIndex);
            }
            else
            {
                _selected.Clear();
                _selected.Add(_focusIndex);
                _anchorIndex = _focusIndex;
            }
            RefreshUi();
            e.Handled = true;
        }
    }

    private bool HandleArrowNavigation(Key key, bool ctrl, bool shift)
    {
        if (_arrangement.Count == 0)
            return false;

        int cols = Math.Max(1, ThumbGrid.Columns);
        int current = _focusIndex >= 0 ? _focusIndex : 0;
        int next = key switch
        {
            Key.Left => Math.Max(0, current - 1),
            Key.Right => Math.Min(_arrangement.Count - 1, current + 1),
            Key.Up => Math.Max(0, current - cols),
            Key.Down => Math.Min(_arrangement.Count - 1, current + cols),
            Key.Home => 0,
            Key.End => _arrangement.Count - 1,
            _ => current,
        };

        if (shift)
        {
            int anchor = _anchorIndex >= 0 ? _anchorIndex : current;
            _anchorIndex = anchor;
            if (!ctrl)
                _selected.Clear();
            int from = Math.Min(anchor, next);
            int to = Math.Max(anchor, next);
            for (int i = from; i <= to; i++)
                _selected.Add(i);
        }
        else if (!ctrl)
        {
            _selected.Clear();
            _selected.Add(next);
            _anchorIndex = next;
        }

        _focusIndex = next;
        RefreshUi();
        ThumbGrid.FocusTile(next);
        return true;
    }

    // --- Actions (internal for InteractionTest / Previews as well as UI handlers) ---

    internal void SelectIndices(params int[] indices)
    {
        _selected.Clear();
        foreach (int i in indices)
        {
            if (i >= 0 && i < _arrangement.Count)
                _selected.Add(i);
        }
        _focusIndex = _selected.Count > 0 ? _selected.Min() : -1;
        _anchorIndex = _focusIndex;
        RefreshUi();
    }

    internal void SelectAll()
    {
        _selected.Clear();
        for (int i = 0; i < _arrangement.Count; i++)
            _selected.Add(i);
        if (_focusIndex < 0 && _arrangement.Count > 0)
            _focusIndex = 0;
        _anchorIndex = _focusIndex;
        RefreshUi();
    }

    internal void RotateSelected(int deltaDegrees)
    {
        if (_selected.Count == 0)
            return;
        if (_arrangement.Rotate(_selected, deltaDegrees))
            RefreshUi();
    }

    internal void DeleteSelected()
    {
        if (_selected.Count == 0 || _selected.Count >= _arrangement.Count)
            return;
        int firstRemoved = _selected.Min();
        if (_arrangement.Delete(_selected))
        {
            _selected.Clear();
            _focusIndex = Math.Min(firstRemoved, _arrangement.Count - 1);
            _anchorIndex = _focusIndex;
            RefreshUi();
            if (_focusIndex >= 0)
                ThumbGrid.FocusTile(_focusIndex);
        }
    }

    internal void MoveSelectedBy(int delta)
    {
        if (_selected.Count == 0)
            return;
        var (changed, newSelection) = _arrangement.MoveBy(_selected, delta);
        if (changed)
            ApplySelection(newSelection, focusIndex: delta < 0 ? newSelection[0] : newSelection[^1]);
    }

    internal void UndoLast()
    {
        if (!_arrangement.Undo())
            return;
        _selected.RemoveWhere(i => i >= _arrangement.Count);
        RefreshUi();
    }

    internal void ResetAll()
    {
        if (!_arrangement.Reset())
            return;
        _selected.Clear();
        _focusIndex = _arrangement.Count > 0 ? 0 : -1;
        _anchorIndex = _focusIndex;
        RefreshUi();
    }

    internal void CommitSave()
    {
        if (!_arrangement.HasChanges)
            return;
        Result = new ArrangePages(_arrangement.Pages.ToArray(), Extract: false);
        CloseWithResult();
    }

    internal void CommitExtractSelected()
    {
        if (_selected.Count == 0)
            return;
        SplitPopup.IsOpen = false;
        Result = new ArrangePages(_arrangement.SelectionInOrder(_selected), Extract: true);
        CloseWithResult();
    }

    internal void CommitSplit(int pagesPerFile)
    {
        if (pagesPerFile < 1 || pagesPerFile > _arrangement.Count)
            return;
        SplitPopup.IsOpen = false;
        Result = new SplitPages(_arrangement.Pages.ToArray(), pagesPerFile);
        CloseWithResult();
    }

    private void CloseWithResult()
    {
        // DialogResult can only be set when shown via ShowDialog(); off-screen tests use Show().
        try
        {
            DialogResult = true;
        }
        catch (InvalidOperationException)
        {
            Close();
        }
    }

    private void ApplySelection(int[] newSelection, int focusIndex)
    {
        _selected.Clear();
        foreach (int i in newSelection)
            _selected.Add(i);
        _focusIndex = focusIndex;
        _anchorIndex = focusIndex;
        RefreshUi();
        if (focusIndex >= 0)
            ThumbGrid.FocusTile(focusIndex);
    }

    // --- Toolbar & button handlers ---

    private void RotateLeft_Click(object sender, RoutedEventArgs e) => RotateSelected(-90);
    private void RotateRight_Click(object sender, RoutedEventArgs e) => RotateSelected(+90);
    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected();
    private void Undo_Click(object sender, RoutedEventArgs e) => UndoLast();
    private void Reset_Click(object sender, RoutedEventArgs e) => ResetAll();
    private void Save_Click(object sender, RoutedEventArgs e) => CommitSave();

    private void SplitButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateEveryNValidation();
        SplitPopup.IsOpen = !SplitPopup.IsOpen;
    }

    private void SplitPerPage_Click(object sender, RoutedEventArgs e) => CommitSplit(1);

    private void SplitEveryN_Click(object sender, RoutedEventArgs e)
    {
        if (TryParseEveryN(out int n))
            CommitSplit(n);
    }

    private void ExtractSelected_Click(object sender, RoutedEventArgs e) => CommitExtractSelected();

    private void EveryNBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateEveryNValidation();

    private void EveryNBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (TryParseEveryN(out int n))
                CommitSplit(n);
            e.Handled = true;
        }
    }

    private bool TryParseEveryN(out int value)
    {
        if (int.TryParse(EveryNBox?.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && value >= 1
            && value <= _arrangement.Count)
        {
            return true;
        }
        value = 0;
        return false;
    }

    private void UpdateEveryNValidation()
    {
        if (EveryNBox == null || SplitEveryNButton == null || EveryNError == null)
            return;

        if (TryParseEveryN(out _))
        {
            SplitEveryNButton.IsEnabled = true;
            EveryNError.Visibility = Visibility.Collapsed;
        }
        else
        {
            SplitEveryNButton.IsEnabled = false;
            EveryNError.Text = _arrangement.Count == 1
                ? "Enter 1 (this PDF has 1 page)."
                : $"Enter a number from 1 to {_arrangement.Count}.";
            EveryNError.Visibility = Visibility.Visible;
        }
    }
}
