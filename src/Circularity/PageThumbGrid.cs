using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Circularity.Engine;

namespace Circularity;

/// <summary>
/// Virtualized wrapping grid of fixed-size PDF page thumbnail tiles. Only visible rows (plus a small
/// buffer) exist in the visual tree, so a 500-page PDF opens immediately and stays responsive.
/// </summary>
internal sealed class PageThumbGrid : Panel, IScrollInfo
{
    public const double CellWidth = 160;
    public const double CellHeight = 200;
    private const double GridPadding = 12;

    private readonly Dictionary<int, PageTile> _realized = new();
    private readonly Stack<PageTile> _pool = new();
    private readonly Border _insertionLine;

    private IReadOnlyList<PageRef> _pages = Array.Empty<PageRef>();
    private IReadOnlySet<int> _selected = new HashSet<int>();
    private Func<int, BitmapSource?> _getThumbnail = _ => null;
    private int _focusIndex = -1;
    private int _insertionGap = -1;
    private int _insertionRow = -1;
    private TilePalette _palette;

    private int _columns = 1;
    private double _viewportWidth;
    private double _viewportHeight;
    private double _extentHeight;
    private double _verticalOffset;
    private (int First, int Last) _visibleRange = (-1, -1);

    public event Action<int, int>? VisibleRangeChanged;
    public event Action<int, MouseButtonEventArgs>? TileMouseDown;
    public event Action<int, MouseButtonEventArgs>? TileMouseUp;
    public event Action<int>? TileGotFocus;

    public PageThumbGrid()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;

        _palette = TilePalette.Create(isDark: false, (Color)ColorConverter.ConvertFromString(Settings.DefaultAccent));
        _insertionLine = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Background = _palette.Accent,
        };
        InternalChildren.Add(_insertionLine);
    }

    public int Columns => _columns;

    public (int First, int Last) VisibleRange => _visibleRange;

    public bool CanVerticallyScroll { get; set; } = true;
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _viewportWidth;
    public double ExtentHeight => _extentHeight;
    public double ViewportWidth => _viewportWidth;
    public double ViewportHeight => _viewportHeight;
    public double HorizontalOffset => 0;
    public double VerticalOffset => _verticalOffset;
    public ScrollViewer? ScrollOwner { get; set; }

    public void ConfigureTheme(bool isDark, Color accent)
    {
        _palette = TilePalette.Create(isDark, accent);
        _insertionLine.Background = _palette.Accent;
        RefreshRealizedTiles();
    }

    public void SetData(
        IReadOnlyList<PageRef> pages,
        IReadOnlySet<int> selected,
        int focusIndex,
        Func<int, BitmapSource?> getThumbnail)
    {
        _pages = pages;
        _selected = selected;
        _focusIndex = focusIndex;
        _getThumbnail = getThumbnail;

        RefreshRealizedTiles();
        InvalidateMeasure();
        InvalidateArrange();
    }

    /// <summary>Updates just the bitmap of any realized tile showing <paramref name="sourceIndex"/>.</summary>
    public void NotifyThumbnailReady(int sourceIndex, BitmapSource bitmap)
    {
        foreach (var (displayIndex, tile) in _realized)
        {
            if (displayIndex < _pages.Count && _pages[displayIndex].SourceIndex == sourceIndex)
                tile.SetBitmap(bitmap);
        }
    }

    /// <summary>Moves keyboard focus to the tile at <paramref name="displayIndex"/> once realized.</summary>
    public void FocusTile(int displayIndex)
    {
        _focusIndex = displayIndex;
        if (displayIndex < 0 || displayIndex >= _pages.Count)
            return;

        ScrollIntoView(displayIndex);
        UpdateLayout();
        if (_realized.TryGetValue(displayIndex, out var tile))
            tile.Focus();
    }

    public void ScrollIntoView(int displayIndex)
    {
        if (displayIndex < 0 || displayIndex >= _pages.Count || _viewportHeight <= 0)
            return;

        int row = displayIndex / _columns;
        double top = GridPadding + row * CellHeight;
        double bottom = top + CellHeight;

        if (top < _verticalOffset)
            SetVerticalOffset(top - GridPadding);
        else if (bottom > _verticalOffset + _viewportHeight)
            SetVerticalOffset(bottom - _viewportHeight + GridPadding);
    }

    /// <summary>
    /// Maps a mouse point (relative to this panel) to a drag-drop insertion gap (0 .. Count) and
    /// shows the vertical accent bar at that gap. Returns the gap index.
    /// </summary>
    private double HorizontalInset => Math.Max(GridPadding, (_viewportWidth - _columns * CellWidth) / 2.0);

    public int ShowInsertionAt(Point point)
    {
        if (_pages.Count == 0)
        {
            HideInsertion();
            return 0;
        }

        int totalRows = (_pages.Count + _columns - 1) / _columns;
        double contentY = point.Y + _verticalOffset - GridPadding;
        int row = Math.Clamp((int)Math.Floor(contentY / CellHeight), 0, totalRows - 1);
        int rowStart = row * _columns;
        int itemsInRow = Math.Min(_columns, _pages.Count - rowStart);

        double colFloat = (point.X - HorizontalInset) / CellWidth;
        int colGap = Math.Clamp((int)Math.Round(colFloat), 0, itemsInRow);
        int gap = Math.Clamp(rowStart + colGap, 0, _pages.Count);

        _insertionGap = gap;
        _insertionRow = row;
        _insertionLine.Visibility = Visibility.Visible;
        PositionInsertionLine();
        return gap;
    }

    public void HideInsertion()
    {
        _insertionGap = -1;
        _insertionRow = -1;
        _insertionLine.Visibility = Visibility.Collapsed;
    }

    public void SetDraggingVisual(bool dragging)
    {
        foreach (var (index, tile) in _realized)
            tile.Opacity = dragging && _selected.Contains(index) ? 0.45 : 1.0;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 840 : Math.Max(CellWidth + GridPadding * 2, availableSize.Width);
        double height = double.IsInfinity(availableSize.Height) ? 440 : Math.Max(CellHeight, availableSize.Height);

        _viewportWidth = width;
        _viewportHeight = height;
        _columns = Math.Max(1, (int)Math.Floor((width - GridPadding * 2) / CellWidth));

        int totalRows = _pages.Count == 0 ? 0 : (_pages.Count + _columns - 1) / _columns;
        _extentHeight = totalRows == 0 ? 0 : totalRows * CellHeight + GridPadding * 2;

        double maxOffset = Math.Max(0, _extentHeight - _viewportHeight);
        if (_verticalOffset > maxOffset)
            _verticalOffset = maxOffset;

        RealizeVisibleRange(totalRows);

        var cellSize = new Size(CellWidth, CellHeight);
        foreach (var tile in _realized.Values)
            tile.Measure(cellSize);
        _insertionLine.Measure(new Size(3, CellHeight - 16));

        ScrollOwner?.InvalidateScrollInfo();
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double inset = HorizontalInset;
        foreach (var (index, tile) in _realized)
        {
            int row = index / _columns;
            int col = index % _columns;
            double x = inset + col * CellWidth;
            double y = GridPadding + row * CellHeight - _verticalOffset;
            tile.Arrange(new Rect(x, y, CellWidth, CellHeight));
        }

        PositionInsertionLine();
        return finalSize;
    }

    private void PositionInsertionLine()
    {
        if (_insertionGap < 0 || _insertionRow < 0 || _insertionLine.Visibility != Visibility.Visible)
        {
            _insertionLine.Arrange(new Rect(0, 0, 0, 0));
            return;
        }

        int rowStart = _insertionRow * _columns;
        int colGap = Math.Clamp(_insertionGap - rowStart, 0, _columns);
        double x = HorizontalInset + colGap * CellWidth - 1.5;
        double y = GridPadding + _insertionRow * CellHeight - _verticalOffset + 8;
        _insertionLine.Arrange(new Rect(x, y, 3, CellHeight - 16));
    }

    private void RealizeVisibleRange(int totalRows)
    {
        if (_pages.Count == 0 || totalRows == 0)
        {
            RecycleAllExcept(-1, -1);
            NotifyVisibleRange(-1, -1);
            return;
        }

        int firstVisibleRow = Math.Max(0, (int)Math.Floor((_verticalOffset - GridPadding) / CellHeight));
        int lastVisibleRow = Math.Min(totalRows - 1, (int)Math.Floor((_verticalOffset + _viewportHeight - GridPadding) / CellHeight));

        int firstBufferRow = Math.Max(0, firstVisibleRow - 1);
        int lastBufferRow = Math.Min(totalRows - 1, lastVisibleRow + 1);

        int firstIndex = firstBufferRow * _columns;
        int lastIndex = Math.Min(_pages.Count - 1, (lastBufferRow + 1) * _columns - 1);

        RecycleAllExcept(firstIndex, lastIndex);

        for (int i = firstIndex; i <= lastIndex; i++)
        {
            if (!_realized.TryGetValue(i, out var tile))
            {
                tile = AcquireTile();
                _realized[i] = tile;
            }
            BindTile(tile, i);
        }

        // Keep the insertion line on top of every tile.
        int lineIndex = InternalChildren.IndexOf(_insertionLine);
        if (lineIndex >= 0 && lineIndex != InternalChildren.Count - 1)
        {
            InternalChildren.RemoveAt(lineIndex);
            InternalChildren.Add(_insertionLine);
        }

        int firstVisibleIndex = firstVisibleRow * _columns;
        int lastVisibleIndex = Math.Min(_pages.Count - 1, (lastVisibleRow + 1) * _columns - 1);
        NotifyVisibleRange(firstVisibleIndex, lastVisibleIndex);
    }

    private void NotifyVisibleRange(int first, int last)
    {
        if (_visibleRange == (first, last))
            return;
        _visibleRange = (first, last);
        VisibleRangeChanged?.Invoke(first, last);
    }

    private void RecycleAllExcept(int firstIndex, int lastIndex)
    {
        var toRecycle = new List<int>();
        foreach (int key in _realized.Keys)
        {
            if (key < firstIndex || key > lastIndex)
                toRecycle.Add(key);
        }
        foreach (int key in toRecycle)
        {
            var tile = _realized[key];
            _realized.Remove(key);
            InternalChildren.Remove(tile);
            tile.ResetForPool();
            _pool.Push(tile);
        }
    }

    private PageTile AcquireTile()
    {
        PageTile tile;
        if (_pool.Count > 0)
        {
            tile = _pool.Pop();
        }
        else
        {
            tile = new PageTile();
            tile.MouseLeftButtonDown += (s, e) => TileMouseDown?.Invoke(((PageTile)s).DisplayIndex, e);
            tile.MouseLeftButtonUp += (s, e) => TileMouseUp?.Invoke(((PageTile)s).DisplayIndex, e);
            tile.GotKeyboardFocus += (s, _) => TileGotFocus?.Invoke(((PageTile)s).DisplayIndex);
        }
        InternalChildren.Add(tile);
        return tile;
    }

    private void RefreshRealizedTiles()
    {
        var outOfRange = new List<int>();
        foreach (var (index, tile) in _realized)
        {
            if (index >= _pages.Count)
                outOfRange.Add(index);
            else
                BindTile(tile, index);
        }
        foreach (int index in outOfRange)
        {
            var tile = _realized[index];
            _realized.Remove(index);
            InternalChildren.Remove(tile);
            tile.ResetForPool();
            _pool.Push(tile);
        }
    }

    private void BindTile(PageTile tile, int displayIndex)
    {
        var page = _pages[displayIndex];
        bool selected = _selected.Contains(displayIndex);
        tile.Bind(displayIndex, page, selected, _getThumbnail(page.SourceIndex), _palette);
    }

    // --- IScrollInfo ---

    public void LineUp() => SetVerticalOffset(_verticalOffset - 48);
    public void LineDown() => SetVerticalOffset(_verticalOffset + 48);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageUp() => SetVerticalOffset(_verticalOffset - Math.Max(CellHeight, _viewportHeight - 40));
    public void PageDown() => SetVerticalOffset(_verticalOffset + Math.Max(CellHeight, _viewportHeight - 40));
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelUp() => SetVerticalOffset(_verticalOffset - 68);
    public void MouseWheelDown() => SetVerticalOffset(_verticalOffset + 68);
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void SetHorizontalOffset(double offset) { }

    public void SetVerticalOffset(double offset)
    {
        double clamped = Math.Clamp(offset, 0, Math.Max(0, _extentHeight - _viewportHeight));
        if (Math.Abs(clamped - _verticalOffset) < 0.5)
            return;
        _verticalOffset = clamped;
        InvalidateMeasure();
        InvalidateArrange();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual is PageTile tile && tile.DisplayIndex >= 0)
            ScrollIntoView(tile.DisplayIndex);
        return rectangle;
    }

    /// <summary>Builds a descriptive screen-reader label for a page tile.</summary>
    internal static string FormatAutomationName(PageRef page, bool selected)
    {
        string text = $"Page {page.SourceIndex + 1}";
        if (page.Rotation != 0)
            text += $", rotated {page.Rotation} degrees";
        if (selected)
            text += ", selected";
        return text;
    }

    private sealed class TilePalette
    {
        public required Brush Accent { get; init; }
        public required Brush SelectedFill { get; init; }
        public required Brush HoverFill { get; init; }
        public required Brush PaperBorder { get; init; }
        public required Brush FocusBorder { get; init; }

        public static TilePalette Create(bool isDark, Color accent)
        {
            static SolidColorBrush Frozen(Color c)
            {
                var brush = new SolidColorBrush(c);
                brush.Freeze();
                return brush;
            }

            return new TilePalette
            {
                Accent = Frozen(accent),
                SelectedFill = Frozen(Color.FromArgb(isDark ? (byte)0x38 : (byte)0x26, accent.R, accent.G, accent.B)),
                HoverFill = Frozen(isDark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x12, 0x00, 0x00, 0x00)),
                PaperBorder = Frozen(isDark ? Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x45, 0x00, 0x00, 0x00)),
                FocusBorder = Frozen(isDark ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xAA, 0x00, 0x00, 0x00)),
            };
        }
    }

    /// <summary>One realized page tile: framed rotatable thumbnail plus original page number underneath.</summary>
    private sealed class PageTile : Border
    {
        private readonly Border _focusRing;
        private readonly Border _paperFrame;
        private readonly RotateTransform _rotate = new(0);
        private readonly Image _image;
        private readonly Border _placeholder;
        private readonly TextBlock _numberText;
        private readonly TextBlock _rotationText;

        private bool _selected;
        private TilePalette? _palette;

        public int DisplayIndex { get; private set; } = -1;

        public PageTile()
        {
            Focusable = true;
            FocusVisualStyle = null;
            Margin = new Thickness(6);
            CornerRadius = new CornerRadius(8);
            BorderThickness = new Thickness(2);
            Padding = new Thickness(6);
            Background = Brushes.Transparent;
            BorderBrush = Brushes.Transparent;
            Cursor = Cursors.Hand;

            _image = new Image
            {
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true,
            };
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

            _placeholder = new Border
            {
                Width = 104,
                Height = 136,
                Background = Brushes.White,
            };

            var paperContent = new Grid();
            paperContent.Children.Add(_placeholder);
            paperContent.Children.Add(_image);

            _paperFrame = new Border
            {
                Background = Brushes.White,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true,
                LayoutTransform = _rotate,
                Child = paperContent,
            };

            var stage = new Grid
            {
                Width = 132,
                Height = 144,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            stage.Children.Add(_paperFrame);

            _numberText = new TextBlock
            {
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
            };

            _rotationText = new TextBlock
            {
                FontSize = 11.5,
                Opacity = 0.65,
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };

            var labelRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0),
            };
            labelRow.Children.Add(_numberText);
            labelRow.Children.Add(_rotationText);

            var layout = new DockPanel();
            DockPanel.SetDock(labelRow, Dock.Bottom);
            layout.Children.Add(labelRow);
            layout.Children.Add(stage);

            _focusRing = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1.5),
                BorderBrush = Brushes.Transparent,
                Padding = new Thickness(2),
                Child = layout,
            };

            Child = _focusRing;

            MouseEnter += (_, _) => UpdateVisualState();
            MouseLeave += (_, _) => UpdateVisualState();
            IsKeyboardFocusedChanged += (_, _) => UpdateVisualState();
        }

        public void Bind(int displayIndex, PageRef page, bool selected, BitmapSource? bitmap, TilePalette palette)
        {
            DisplayIndex = displayIndex;
            _selected = selected;
            _palette = palette;

            _rotate.Angle = page.Rotation;
            _numberText.Text = (page.SourceIndex + 1).ToString(CultureInfo.InvariantCulture);
            _numberText.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;

            if (page.Rotation != 0)
            {
                _rotationText.Text = $"{page.Rotation}°";
                _rotationText.Visibility = Visibility.Visible;
            }
            else
            {
                _rotationText.Visibility = Visibility.Collapsed;
            }

            SetBitmap(bitmap);
            AutomationProperties.SetName(this, FormatAutomationName(page, selected));
            UpdateVisualState();
        }

        public void SetBitmap(BitmapSource? bitmap)
        {
            if (bitmap != null)
            {
                _image.Source = bitmap;
                _image.Visibility = Visibility.Visible;
                _placeholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                _image.Source = null;
                _image.Visibility = Visibility.Collapsed;
                _placeholder.Visibility = Visibility.Visible;
            }
        }

        public void ResetForPool()
        {
            DisplayIndex = -1;
            Opacity = 1.0;
            SetBitmap(null);
        }

        private void UpdateVisualState()
        {
            if (_palette == null)
                return;

            // Thin neutral border so white pages stay visible in both light and dark modes.
            _paperFrame.BorderBrush = _palette.PaperBorder;

            if (_selected)
            {
                Background = _palette.SelectedFill;
                BorderBrush = _palette.Accent;
            }
            else if (IsMouseOver)
            {
                Background = _palette.HoverFill;
                BorderBrush = Brushes.Transparent;
            }
            else
            {
                Background = Brushes.Transparent;
                BorderBrush = Brushes.Transparent;
            }

            _focusRing.BorderBrush = IsKeyboardFocused ? _palette.FocusBorder : Brushes.Transparent;
        }
    }
}
