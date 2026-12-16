using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Circularity;

/// <summary>
/// Draws the wheel: a translucent disc whose ring is split into curved, slightly rounded segments
/// (one per button, each with an icon and label) around a cancel button in the middle. Used by the
/// real wheel and by the live preview in Settings.
///
/// The ring holds at most six buttons so each stays big enough to aim at. When there are more, five
/// of them keep their place and the bottom slot becomes "More", which opens an arc of the rest just
/// outside the disc. Past five there, a second arc opens around the first and the buttons are shared
/// between the two, with the first always holding more; the wheel shows eleven there at most. Buttons that open a dialog (resize, crop,
/// compress) only ever sit to the left of "More": on the ring's left side, or at the left end of a row.
/// While a button is lit, the centre says in full what it does, so a long name can be shortened on
/// the button itself.
///
/// The disc and the arc's backdrop are created once and never replaced. They are the only elements
/// that take part in hit-testing, and WPF tracks drag-and-drop by element: if they were rebuilt
/// mid-drag, every mouse move would look like a new "drag enter" and the drop would go to an element
/// that no longer exists. Everything else lives on layers that can be rebuilt freely. The arc is
/// collapsed (and so not hit-tested) until it opens, which is what lets a drag out of the disc
/// dismiss the wheel as usual.
/// </summary>
internal sealed partial class WheelView : Canvas
{
    /// <summary>Space around the wheel for its drop shadow.</summary>
    public const double ShadowMargin = 20;

    /// <summary><see cref="HitTest"/> result for the cancel button in the middle.</summary>
    public const int CenterIndex = -2;

    /// <summary><see cref="HitTest"/> result for the "More" button.</summary>
    public const int MoreIndex = -3;

    /// <summary>Most buttons the ring itself will ever show, "More" included.</summary>
    public const int MaxRingButtons = 6;

    /// <summary>
    /// The ring's slots, clockwise from the top. "More" takes the bottom one (or the top one when the
    /// arc opens upwards); the two on the left are for dialog buttons; the rest fill the others in order.
    /// </summary>
    private static readonly int[] LeftSlots = { 5, 4 };
    private static readonly int[] OtherSlotsArcBelow = { 0, 1, 2 };
    private static readonly int[] OtherSlotsArcAbove = { 1, 2, 3 };

    /// <summary>The widest the opened arc may be, so it never wraps back around the disc.</summary>
    private const double MaxExpansionSpan = 200;

    /// <summary>Most buttons a single arc holds; past that, they're shared between two.</summary>
    public const int SingleArcMax = 5;

    /// <summary>Most buttons the wheel shows behind More, both arcs together (6 + 5).</summary>
    public const int MaxArcButtons = 11;

    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Duration HoverIn = TimeSpan.FromMilliseconds(130);
    private static readonly Duration HoverOut = TimeSpan.FromMilliseconds(180);
    private static readonly Duration IntroFade = TimeSpan.FromMilliseconds(120);
    private static readonly Duration IntroGrow = TimeSpan.FromMilliseconds(220);
    private static readonly Duration Outro = TimeSpan.FromMilliseconds(110);
    private static readonly Color CancelHot = Color.FromArgb(0x70, 0xE5, 0x48, 0x4D);

    /// <summary>How soft the shadow under the wheel is, and how far it drops.</summary>
    private const double ShadowBlur = 22, ShadowDepth = 4;

    private readonly Image _discShadow = new() { IsHitTestVisible = false };
    private readonly Image _arcShadow = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };

    // Most arc shadows are drawn on first use and reused until the settings change. The window can
    // also prepare a common shape at startup, while it is still hidden.
    private Geometry? _arcShadowShape;
    private string _arcShadowKey = "";
    private readonly Dictionary<string, ShadowBitmap> _arcShadows = new();
    private readonly Canvas _backdrop = new();
    private readonly Ellipse _disc;
    private readonly Path _arc;
    private readonly Path _arcOutline = new() { StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Canvas _layer = new() { IsHitTestVisible = false };
    private readonly Canvas _arcLayer = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly UIElement[] _arcElements;
    private readonly List<WheelButton> _buttons = new();
    private Settings _settings = new();
    private WheelAction[] _actions = Array.Empty<WheelAction>();
    private string _centerLabel;
    private Ellipse? _centerDisc;
    private SolidColorBrush? _centerFill;
    private TextBlock? _centerText, _centerDetailText;
    private string? _centerDetail;
    private string _centerFittedLabel = "";
    private int[] _ringTargets = Array.Empty<int>();
    private int[] _arcTargets = Array.Empty<int>();
    private double _arcSpan, _ringMid;
    // The arc's rows (one, or two when crowded): how many buttons each has, how wide each button is
    // (degrees) and how wide the row is. _arcTargets lists the inner row first, each from its right end.
    private int _arcRows = 1;
    private readonly int[] _rowCount = new int[2];
    private readonly double[] _rowStep = new double[2], _rowSpan = new double[2];
    private bool _expanded;
    private bool _arcAbove;
    private int _hot = -1;

    /// <summary>The animated parts of one button: its glow, its label colour, and where it points.</summary>
    private sealed record WheelButton(int Target, Canvas Group, Path Body, Path Glow, SolidColorBrush Text, double MidAngle, Point Center, Geometry? FocusGeometry = null, bool InArc = false);

    /// <summary>A shadow bitmap and where its cropped bounds sit in the original wheel surface.</summary>
    private readonly record struct ShadowBitmap(BitmapSource Source, int Left, int Top);

    /// <summary>Colours for one theme. Disc colours get their alpha from the opacity setting.</summary>
    private sealed record Palette(
        Color DiscCenter, Color DiscEdge, Color DiscStroke, Color Track, Color Segment, Color MoreOpen, Color Text,
        Color CenterFill, Color CenterStroke, Color CenterGlyph, Color CenterLabel, double ShadowOpacity);

    private static readonly Palette Dark = new(
        DiscCenter: Color.FromRgb(0x2C, 0x2C, 0x34), DiscEdge: Color.FromRgb(0x14, 0x14, 0x19),
        DiscStroke: Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), Track: Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF),
        Segment: Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF), MoreOpen: Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF),
        Text: Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF),
        CenterFill: Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF), CenterStroke: Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF),
        CenterGlyph: Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), CenterLabel: Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF),
        ShadowOpacity: 0.45);

    private static readonly Palette Light = new(
        DiscCenter: Color.FromRgb(0xFF, 0xFF, 0xFF), DiscEdge: Color.FromRgb(0xEC, 0xEC, 0xF1),
        DiscStroke: Color.FromArgb(0x24, 0x00, 0x00, 0x00), Track: Color.FromArgb(0x0C, 0x00, 0x00, 0x00),
        Segment: Color.FromArgb(0x12, 0x00, 0x00, 0x00), MoreOpen: Color.FromArgb(0x20, 0x00, 0x00, 0x00),
        Text: Color.FromArgb(0xE6, 0x1A, 0x1A, 0x1F),
        CenterFill: Color.FromArgb(0x0D, 0x00, 0x00, 0x00), CenterStroke: Color.FromArgb(0x1C, 0x00, 0x00, 0x00),
        CenterGlyph: Color.FromArgb(0xB0, 0x1A, 0x1A, 0x1F), CenterLabel: Color.FromArgb(0x99, 0x1A, 0x1A, 0x1F),
        ShadowOpacity: 0.22);

    private Palette _palette = Dark;

    private string? _filePath;
    private int _fileCount;
    private bool _keyboardFocus;
    private BitmapSource? _thumbnail;

    public WheelView(string centerLabel = "")
    {
        _centerLabel = centerLabel;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = new ScaleTransform(1, 1);

        _disc = new Ellipse { StrokeThickness = 1 };
        // The arc's backdrop doubles as its hit-test area, so it reaches back under the disc's edge
        // with no gap: moving out of "More" into the arc never leaves the wheel.
        _arc = new Path { Visibility = Visibility.Collapsed };
        _arcElements = new UIElement[] { _arcShadow, _arc, _arcOutline, _arcLayer };

        _backdrop.Children.Add(_arc);
        _backdrop.Children.Add(_arcOutline);
        _backdrop.Children.Add(_disc);

        // The shadows are pictures drawn once (see Shadow), under the disc and the arc.
        Children.Add(_discShadow);
        Children.Add(_arcShadow);
        Children.Add(_backdrop);
        Children.Add(_layer);
        Children.Add(_arcLayer);
        ApplySettings(_settings);
    }

    /// <summary>
    /// Width and height of the whole view, including the opened arc and the drop shadow. It leaves room
    /// for a two-row arc whatever the buttons, so the window never has to change size mid-drag.
    /// </summary>
    public double Extent => _settings.WheelSize + 2 * (ShadowMargin + MaxArcRim - Radius);

    public IReadOnlyList<WheelAction> Actions => _actions;

    /// <summary>Lets the wheel window pace transitions while embedded previews use their normal WPF clock.</summary>
    internal event Action<TimeSpan>? AnimationStarted;

    /// <summary>The highlighted button, <see cref="CenterIndex"/>, <see cref="MoreIndex"/>, or -1.</summary>
    public int HotIndex => _hot;

    /// <summary>Whether the current highlight came from keyboard navigation (shows Halo's focus ring).</summary>
    internal bool KeyboardFocus
    {
        get => _keyboardFocus;
        set
        {
            if (value == _keyboardFocus)
                return;
            _keyboardFocus = value;
            UpdateHaloFocusRing();
        }
    }

    /// <summary>Whether the "More" arc is open.</summary>
    public bool IsExpanded => _expanded;

    /// <summary>The ring's targets clockwise from the top, "More" included.</summary>
    public IReadOnlyList<int> RingOrder => _ringTargets;

    /// <summary>The arc's targets from its right end to its left end.</summary>
    public IReadOnlyList<int> ArcOrder => _arcTargets;

    /// <summary>How many of <see cref="ArcOrder"/>, from the start, sit on the arc nearest the wheel.</summary>
    public int FirstArcCount => _rowCount[0];

    /// <summary>
    /// Puts "More" at the top and opens its arc upwards, for when the wheel is too close to the bottom
    /// of the screen for the arc to fit below. Left and right stay the same way round.
    /// </summary>
    public bool ArcAbove
    {
        get => _arcAbove;
        set
        {
            if (value == _arcAbove)
                return;
            _arcAbove = value;
            Rebuild();
        }
    }

    /// <summary>
    /// How far an opened arc can reach from the wheel's centre, in device-independent pixels. The
    /// buttons aren't known yet when a drag starts, so this allows for two rows.
    /// </summary>
    public double ArcReach => MaxArcRim;

    /// <summary>Where the arc is centred: straight down, or straight up.</summary>
    private double ArcCenter => _arcAbove ? 0 : 180;

    /// <summary>+1 when going clockwise moves leftwards along the arc (below the wheel), -1 when it moves rightwards (above).</summary>
    private double ArcDirection => _arcAbove ? -1 : 1;

    private double Radius => _settings.WheelSize / 2.0;
    private double CenterRadius => _style == WheelStyle.Halo ? HaloCenterRingRadius : _settings.WheelSize * 0.17;

    /// <summary>How far buttons sit inside the edge of whatever they're on, disc or arc.</summary>
    private double Inset => _settings.WheelSize * 0.022;
    private double Gap => Math.Max(3, _settings.WheelSize * 0.018);
    private double ArcDepth => _settings.WheelSize * 0.18;

    /// <summary>
    /// A row of the arc: the first just outside the disc, the second (when crowded) on an arc of its own
    /// that starts where the first one's edge is, with the same margin inside each.
    /// </summary>
    private double RowInner(int row) => Radius + Inset + row * (ArcDepth + 2 * Inset);

    /// <summary>Where the first arc ends and, with two rows, the second begins.</summary>
    private double FirstArcEdge => RowOuter(0) + Inset;
    private double RowOuter(int row) => RowInner(row) + ArcDepth;
    private double ArcRim => RowOuter(_arcRows - 1) + Inset;
    private double MaxArcRim => RowOuter(1) + Inset;
    private double Mid => Extent / 2;

    public void ApplySettings(Settings settings)
    {
        _settings = settings.Clone();
        _style = _settings.WheelStyle;
        _motion = _style switch
        {
            WheelStyle.Facet => FacetMotion,
            WheelStyle.Halo => HaloMotion,
            _ => null,
        };
        _design = null;
        bool dark = Theme.IsDark(_settings.Theme);
        _palette = dark ? Dark : Light;
        if (_style == WheelStyle.Facet)
            ApplyFacet(dark);
        else if (_style == WheelStyle.Halo)
            ApplyHalo(dark);
        Width = Height = _backdrop.Width = _backdrop.Height = _layer.Width = _layer.Height = _arcLayer.Width = _arcLayer.Height = Extent;

        // Same elements, new size and colour: see the class comment.
        _disc.Width = _disc.Height = Radius * 2;
        SetLeft(_disc, Mid - Radius);
        SetTop(_disc, Mid - Radius);
        _arcShadows.Clear();

        if (_style == WheelStyle.Halo)
        {
            ApplyHaloBackdrop();
        }
        else
        {
            byte alpha = (byte)Math.Round(_settings.Opacity * 255);
            _disc.StrokeThickness = 1;
            _disc.Fill = new RadialGradientBrush(WithAlpha(_palette.DiscCenter, alpha), WithAlpha(_palette.DiscEdge, alpha))
            {
                GradientOrigin = new Point(0.5, 0.35),
            };
            _disc.Stroke = new SolidColorBrush(_palette.DiscStroke);
            PlaceShadow(_discShadow, Shadow(new EllipseGeometry(new Point(Mid, Mid), Radius, Radius)));

            // The very same gradient, laid out around the wheel's centre, so the arc is the disc's surface
            // carried on past its edge: same colour, same transparency.
            _arc.Fill = new RadialGradientBrush(WithAlpha(_palette.DiscCenter, alpha), WithAlpha(_palette.DiscEdge, alpha))
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(Mid, Mid),
                GradientOrigin = new Point(Mid, Mid - 0.3 * Radius),
                RadiusX = Radius,
                RadiusY = Radius,
            };
            _arcOutline.StrokeThickness = 1;
            _arcOutline.Stroke = new SolidColorBrush(_palette.DiscStroke);
        }

        // The arc and its buttons grow outward from the wheel's centre, not their own.
        foreach (var element in _arcElements)
            element.RenderTransform = new ScaleTransform(1, 1, Mid, Mid);

        Rebuild();
    }

    /// <summary>
    /// Renders just the shape and the blur around it, so the first More hover doesn't blur a window's
    /// worth of transparent pixels. The coordinates stay on the same 96 DPI grid as the wheel.
    /// </summary>
    private ShadowBitmap Shadow(Geometry shape)
    {
        int size = (int)Math.Ceiling(Extent);
        var bounds = shape.Bounds;
        bounds.Offset(0, ShadowDepth);
        bounds.Inflate(ShadowBlur + 2, ShadowBlur + 2);
        int left = Math.Max(0, (int)Math.Floor(bounds.Left));
        int top = Math.Max(0, (int)Math.Floor(bounds.Top));
        int width = Math.Min(size, (int)Math.Ceiling(bounds.Right)) - left;
        int height = Math.Min(size, (int)Math.Ceiling(bounds.Bottom)) - top;
        double strength = _settings.Opacity * _palette.ShadowOpacity;
        var path = new Path
        {
            Data = new GeometryGroup { Children = { shape }, Transform = new TranslateTransform(-left, ShadowDepth - top) },
            Fill = new SolidColorBrush(Color.FromArgb((byte)Math.Round(strength * 255), 0, 0, 0)),
            Effect = new BlurEffect { Radius = ShadowBlur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality },
        };
        path.Measure(new Size(width, height));
        path.Arrange(new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(path);
        bitmap.Freeze();
        return new ShadowBitmap(bitmap, left, top);
    }

    /// <summary>Keeps the full-size image's pixel scale and the arc's common centre of rotation.</summary>
    private void PlaceShadow(Image image, ShadowBitmap shadow)
    {
        double scale = Extent / Math.Ceiling(Extent);
        double left = shadow.Left * scale, top = shadow.Top * scale;
        image.Source = shadow.Source;
        image.Width = shadow.Source.PixelWidth * scale;
        image.Height = shadow.Source.PixelHeight * scale;
        SetLeft(image, left);
        SetTop(image, top);
        if (image.RenderTransform is ScaleTransform transform)
        {
            transform.CenterX = Mid - left;
            transform.CenterY = Mid - top;
        }
    }

    /// <param name="centerLabel">What the centre says: a file's name, or a message when there's no file to describe.</param>
    /// <param name="centerDetail">A second, smaller line under a file's name, such as its size; null for a message.</param>
    /// <param name="filePath">Representative file path (for Halo's fallback icon/extension); optional.</param>
    /// <param name="fileCount">How many files the wheel is open for; 0 when unknown.</param>
    public void SetActions(WheelAction[] actions, string centerLabel, string? centerDetail = null, string? filePath = null, int fileCount = 0)
    {
        if (actions.SequenceEqual(_actions) && centerLabel == _centerLabel && centerDetail == _centerDetail &&
            string.Equals(filePath, _filePath, StringComparison.OrdinalIgnoreCase) && fileCount == _fileCount)
            return;
        if (!actions.SequenceEqual(_actions))
            _hot = -1;
        if (!string.Equals(filePath, _filePath, StringComparison.OrdinalIgnoreCase))
            _thumbnail = null;
        _actions = actions;
        _centerLabel = centerLabel;
        _centerDetail = centerDetail;
        _filePath = filePath;
        _fileCount = fileCount;
        Rebuild();
    }

    /// <summary>
    /// The target under a point in this view's coordinates: an index into <see cref="Actions"/>,
    /// <see cref="CenterIndex"/>, <see cref="MoreIndex"/>, or -1 for nothing.
    /// </summary>
    public int HitTest(Point p)
    {
        double dx = p.X - Mid, dy = p.Y - Mid;
        double r = Math.Sqrt(dx * dx + dy * dy);
        double angle = (Math.Atan2(dy, dx) * 180 / Math.PI + 90 + 360) % 360;

        if (r < CenterRadius)
            return CenterIndex;

        if (r <= Radius)
        {
            if (_ringTargets.Length == 0)
                return -1;
            // While the arc is open, the outer half of the disc in front of it keeps meaning "More",
            // so heading out to a button at one end doesn't clip a neighbouring segment and close it.
            if (_expanded && r >= _ringMid && InArcSpan(angle, r))
                return MoreIndex;
            // Each button owns its whole slice of the ring, gaps included.
            double step = 360.0 / _ringTargets.Length;
            return _ringTargets[(int)(((angle + step / 2) % 360) / step)];
        }

        if (_expanded && r <= ArcRim && InArcSpan(angle, r))
        {
            // The row is whichever side of the gap between rows the point is; then counted from that
            // row's right end. Past a shorter row's end (still on the backdrop) is its end button.
            int row = _arcRows == 2 && r > FirstArcEdge ? 1 : 0;
            double along = ArcDirection * FromArcCenter(angle) + _rowSpan[row] / 2;
            int index = Math.Clamp((int)Math.Floor(along / _rowStep[row]), 0, _rowCount[row] - 1);
            return _arcTargets[(row == 0 ? 0 : _rowCount[0]) + index];
        }
        return -1;
    }

    /// <summary>An angle relative to the arc's centre, from -180 to 180.</summary>
    private double FromArcCenter(double angle) => ((angle - ArcCenter) % 360 + 540) % 360 - 180;

    /// <summary>Whether an angle falls within the opened arc's backdrop, at a distance from the centre.</summary>
    private bool InArcSpan(double angle, double r)
    {
        if (_arcTargets.Length == 0)
            return false;
        double margin = Math.Max(0, Inset - Gap / 2) / Math.Max(r, 1) * 180 / Math.PI;
        // With two rows, each arc is as wide as its own row.
        double span = _arcRows == 2 ? _rowSpan[r > FirstArcEdge ? 1 : 0] : _arcSpan;
        return Math.Abs(FromArcCenter(angle)) <= span / 2 + margin;
    }

    /// <summary>
    /// Highlights a target. Landing on "More" opens the arc and landing back on the ring closes it,
    /// so hovering, clicking and the arrow keys all behave the same way.
    /// </summary>
    public void SetHot(int target)
    {
        if (target == MoreIndex)
            Expand();
        else if (target == CenterIndex || _ringTargets.Contains(target))
            Collapse();
        Focus(target);
    }

    /// <summary>Closes the arc and puts the highlight back on "More", without opening it again.</summary>
    public void CollapseToMore()
    {
        Collapse();
        Focus(MoreIndex);
    }

    private void Focus(int target)
    {
        if (target == _hot)
        {
            UpdateHaloFocusRing();
            return;
        }
        Highlight(_hot, false);
        _hot = target;
        Highlight(_hot, true);
        UpdateHaloSharedState();
    }

    /// <summary>Opens the arc of buttons that don't fit on the ring, the way the wheel itself appears.</summary>
    public void Expand()
    {
        if (_expanded || _arcTargets.Length == 0)
            return;
        _expanded = true;
        PrepareArcShadow();
        HighlightMore(true);
        var fade = new DoubleAnimation(0, 1, _motion?.ArcFade ?? IntroFade) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        var grow = Growing(_motion?.ArcScale ?? 0.9, _motion?.ArcGrow ?? IntroGrow);
        AnimateArc(fade, grow);
    }

    /// <summary>The arc layers keep their own opacity, but all use the same two clocks in a transition.</summary>
    private void AnimateArc(DoubleAnimation fade, DoubleAnimation size)
    {
        AnimationClock fadeClock = fade.CreateClock(), sizeClock = size.CreateClock();
        foreach (var element in _arcElements)
        {
            element.Visibility = Visibility.Visible;
            element.ApplyAnimationClock(OpacityProperty, fadeClock);
            var scale = (ScaleTransform)element.RenderTransform;
            scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, sizeClock);
            scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty, sizeClock);
        }
        AnimationStarted?.Invoke(size.Duration.TimeSpan);
    }

    /// <summary>Closes the arc the way the wheel itself goes away: a quick fade and shrink.</summary>
    public void Collapse()
    {
        if (!_expanded)
            return;
        _expanded = false;
        HighlightMore(false);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var duration = _motion?.Exit ?? Outro;
        var fade = new DoubleAnimation(0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            // A reopen during the fade cancels the hide.
            if (_expanded)
                return;
            foreach (var element in _arcElements)
                element.Visibility = Visibility.Collapsed;
        };
        AnimateArc(fade, new DoubleAnimation(_motion?.ArcScale ?? 0.94, duration) { EasingFunction = ease });
    }

    /// <summary>Fade in and grow with a slight overshoot when the wheel appears.</summary>
    public void PlayIntro()
    {
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, _motion?.IntroFade ?? IntroFade) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        AnimateWheelSize(Growing(_motion?.IntroScale ?? 0.82, _motion?.IntroGrow ?? IntroGrow));
    }

    /// <summary>A brief flash on a button, as feedback for a click that doesn't actually do anything (previews).</summary>
    public void Flash(int target)
    {
        if (target == MoreIndex)
            return;
        var flash = new DoubleAnimation(0.45, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        ButtonFor(target)?.Glow.BeginAnimation(OpacityProperty, flash);
    }

    /// <summary>Quick fade and shrink when the wheel goes away; <paramref name="done"/> runs at the end.</summary>
    public void PlayOutro(Action done)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var duration = _motion?.Exit ?? Outro;
        var fade = new DoubleAnimation(0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) => done();
        BeginAnimation(OpacityProperty, fade);
        AnimateWheelSize(new DoubleAnimation(_motion?.ExitScale ?? 0.92, duration) { EasingFunction = ease });
    }

    /// <summary>Uses one timing clock so the two axes always scale together.</summary>
    private void AnimateWheelSize(DoubleAnimation size)
    {
        AnimationClock clock = size.CreateClock();
        var scale = (ScaleTransform)RenderTransform;
        scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, clock);
        scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty, clock);
        AnimationStarted?.Invoke(size.Duration.TimeSpan);
    }

    private WheelButton? ButtonFor(int target) => _buttons.FirstOrDefault(b => b.Target == target);

    /// <summary>Where a button's icon and label sit, in this view's coordinates; null if it has no button.</summary>
    public Point? PointFor(int target) => ButtonFor(target)?.Center;

    /// <summary>The index in <see cref="Actions"/> that converts to <paramref name="target"/> (e.g. "pdf"), or -1.</summary>
    public int IndexOfTarget(string target) => Array.FindIndex(_actions, a => a.Target == target);

    /// <summary>
    /// Hover blends rather than snaps: the accent "glow" (the button grown out to the edge of the disc
    /// or arc it sits on, with square outer corners) fades in over the resting button, the label's
    /// colour crossfades, and the button slides out a little so it pops just past that edge. Leaving
    /// reverses it, a bit slower. "More" is the exception: see <see cref="HighlightMore"/>.
    /// </summary>
    private void Highlight(int target, bool on)
    {
        if (_style == WheelStyle.Halo)
        {
            HighlightHalo(target, on);
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = HoverDuration(on);
        var detailVisibility = on
            ? (_design == null ? Visibility.Hidden : Visibility.Collapsed)
            : Visibility.Visible;

        if (target == CenterIndex && _centerFill != null)
        {
            _centerFill.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(on ? _design?.Cancel ?? CancelHot : _palette.CenterFill, duration) { EasingFunction = ease });
            // Say what letting go (or clicking) here does, rather than what the files are.
            // Keep the centre content anchored where it was laid out.
            if (_centerText != null)
                _centerText.Text = on ? "Cancel" : _centerFittedLabel;
            if (_centerDetailText != null && _centerDetail != null)
                _centerDetailText.Visibility = detailVisibility;
            AnimationStarted?.Invoke(duration.TimeSpan);
            return;
        }
        if (target == MoreIndex || ButtonFor(target) is not { } button)
            return;

        // The centre says in full what the lit button does ("Convert to WEBP", "Under 1 MB"), since a
        // long name may be shortened on the button.
        if (_centerText != null && target >= 0 && target < _actions.Length)
        {
            var action = _actions[target];
            _centerText.Text = on
                ? (_design != null && action.Kind == WheelActionKind.Convert ? $"Convert to\n{action.Label}" : Describe(action))
                : _centerFittedLabel;
            if (_centerDetailText != null && _centerDetail != null)
                _centerDetailText.Visibility = detailVisibility;
        }

        button.Glow.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, duration) { EasingFunction = ease });
        if (_design == null)
            button.Text.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(on ? ContrastText(_settings.Accent) : _palette.Text, duration) { EasingFunction = ease });

        double pushFraction = _motion?.Push ?? 0.016;
        if (pushFraction > 0)
        {
            double push = on ? _settings.WheelSize * pushFraction : 0;
            double rad = button.MidAngle * Math.PI / 180;
            var shift = (TranslateTransform)button.Group.RenderTransform;
            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(push * Math.Sin(rad), duration) { EasingFunction = ease });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-push * Math.Cos(rad), duration) { EasingFunction = ease });
        }
        AnimationStarted?.Invoke(duration.TimeSpan);
    }

    /// <summary>What a button does, in a few words, for the centre while it's lit.</summary>
    public static string Describe(WheelAction action) => action.Kind switch
    {
        WheelActionKind.Convert => $"Convert to {action.Label}",
        WheelActionKind.Combine => "Combine into one PDF",
        WheelActionKind.Searchable => "Make searchable",
        _ when action.OpensDialog => $"{action.Label}…",
        _ => action.Label,
    };

    /// <summary>
    /// "More" lights up for as long as its arc is open, in a soft neutral tint rather than the accent:
    /// it fills out to the disc's edge where the arc begins, so it reads as the tab the arc hangs from,
    /// and the accent stays for the buttons that actually do something.
    /// </summary>
    private void HighlightMore(bool on)
    {
        if (ButtonFor(MoreIndex) is not { } more)
            return;
        // The tab is translucent, so the resting tile fades out under it rather than showing through
        // as a band of a different shade.
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = HoverDuration(on);
        more.Glow.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, duration) { EasingFunction = ease });
        if (_style == WheelStyle.Halo)
            more.Text.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(on ? Colors.White : _halo!.Ink, duration) { EasingFunction = ease });
        else if (_design == null)
            more.Body.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 0 : _palette.Segment.A / 255.0, duration) { EasingFunction = ease });
        AnimationStarted?.Invoke(duration.TimeSpan);
    }

    /// <summary>
    /// Fill and stroke share one solid colour: the thick round-joined stroke is what rounds the corners.
    /// Transparency goes on the element instead of the brush, so the overlapping fill and stroke are
    /// blended as one shape rather than doubling up into a lighter band.
    /// </summary>
    private static void Paint(Path shape, Color color)
    {
        var brush = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        shape.Fill = brush;
        shape.Stroke = brush;
        shape.Opacity = color.A / 255.0;
    }

    private void Rebuild()
    {
        int hot = _hot;
        _hot = -1;
        _expanded = false;
        foreach (var element in _arcElements)
        {
            element.BeginAnimation(OpacityProperty, null);
            element.Visibility = Visibility.Collapsed;
        }
        _layer.Children.Clear();
        _arcLayer.Children.Clear();
        _buttons.Clear();
        ClearHaloVisuals();

        double outer = Radius - Inset;
        double inner = CenterRadius + Inset;
        double corner = Math.Min(_settings.WheelSize * 0.03, (outer - inner) * 0.18);
        _ringMid = _style == WheelStyle.Halo ? HaloTargetRadius : (inner + outer) / 2;

        Arrange();

        if (_style == WheelStyle.Halo)
            BuildHaloChrome();

        int ringCount = _ringTargets.Length;
        if (ringCount == 0 && _style != WheelStyle.Halo)
        {
            // Empty track until the files are known.
            _layer.Children.Add(new Path { Data = Ring(inner, outer), Fill = new SolidColorBrush(_palette.Track) });
        }

        double step = ringCount == 0 ? 360 : 360.0 / ringCount;
        double arcLength = 2 * Math.PI * _ringMid / Math.Max(ringCount, 1);
        double glyphSize = Math.Clamp(Math.Min(arcLength, outer - inner) * 0.26, 13, 24);
        double labelSize = Math.Clamp(Math.Min(arcLength, outer - inner) * 0.15, 9, 13);

        // The label sits across the middle of its button, clear of the rounded corners, so it may use
        // the button's whole width bar the gaps and a little padding.
        double ringLabelWidth = ringCount == 1 ? double.PositiveInfinity : arcLength - Gap - corner;
        double ringLabelSize = FitLabels(_ringTargets.Select(t => t == MoreIndex ? "More" : _actions[t].Label), labelSize, ringLabelWidth);
        bool wedges = _style is WheelStyle.Classic or WheelStyle.Facet;
        for (int slot = 0; slot < ringCount; slot++)
        {
            int target = _ringTargets[slot];
            bool more = target == MoreIndex;
            var action = more ? new WheelAction(WheelActionKind.More, "More", Glyphs.More) : _actions[target];
            double mid = slot * step;
            if (_style == WheelStyle.Halo)
            {
                AddHaloButton(_layer, target, action, mid, _ringMid, ringLabelWidth, inArc: false);
                continue;
            }
            var shape = !wedges ? Geometry.Empty : ringCount == 1
                ? Ring(inner + corner, outer - corner)
                : Segment(mid - step / 2, mid + step / 2, inner, outer, Gap, corner);
            var glow = _design != null ? Geometry.Empty : ringCount == 1
                ? Ring(inner, Radius)
                : Band(mid - step / 2, mid + step / 2, inner, Radius, Gap / 2, corner, 0);
            AddButton(_layer, target, action, shape, corner, glow, more ? _palette.MoreOpen : _settings.Accent,
                mid, _ringMid, glyphSize, ringLabelSize, ringLabelWidth, inArc: false);
        }

        // The arc's own buttons are shorter than the ring's, so their icons are a little smaller,
        // but the labels match.
        BuildArc(glyphSize * 0.8, labelSize);
        BuildCenter();

        if (hot != -1 && (hot == CenterIndex || _ringTargets.Contains(hot)))
            SetHot(hot);
    }

    /// <summary>
    /// Splits the buttons between the ring and the "More" arc. Without an overflow every button keeps
    /// its own slot in order. With one, "More" takes the bottom slot (or the top, see <see cref="ArcAbove"/>); the buttons that open a dialog
    /// take the two slots to its left, the rest fill the top and right; and whatever is left goes on
    /// the arc from its right end, with any dialog buttons last so they land at its left end.
    /// </summary>
    private void Arrange() => (_ringTargets, _arcTargets) = Layout(_actions, _arcAbove);

    /// <summary>
    /// Where each button goes, as indices into <paramref name="actions"/>: the ring's slots clockwise
    /// from the top (with <see cref="MoreIndex"/> for "More"), and the arc's from its right end.
    /// </summary>
    public static (int[] Ring, int[] Arc) Layout(IReadOnlyList<WheelAction> actions, bool arcAbove = false)
    {
        int n = actions.Count;
        if (n <= MaxRingButtons)
            return (Enumerable.Range(0, n).ToArray(), Array.Empty<int>());

        var dialogs = new Queue<int>(Enumerable.Range(0, n).Where(i => actions[i].OpensDialog));
        var others = new Queue<int>(Enumerable.Range(0, n).Where(i => !actions[i].OpensDialog));
        var ring = new int[MaxRingButtons];
        ring[arcAbove ? 0 : 3] = MoreIndex;
        foreach (int slot in arcAbove ? OtherSlotsArcAbove : OtherSlotsArcBelow)
            ring[slot] = others.Count > 0 ? others.Dequeue() : dialogs.Dequeue();
        foreach (int slot in LeftSlots)
            ring[slot] = dialogs.Count > 0 ? dialogs.Dequeue() : others.Dequeue();
        // The arcs hold at most MaxArcButtons. What doesn't fit is left off from the end of the
        // ordinary buttons (the least used, or last in the user's order), never a dialog button.
        var keptDialogs = dialogs.Take(MaxArcButtons).ToArray();
        return (ring, others.Take(MaxArcButtons - keptDialogs.Length).Concat(keptDialogs).ToArray());
    }

    /// <summary>
    /// Lays the overflow buttons out along an arc centred under "More", just outside the disc. The
    /// backdrop frames them the way the disc frames the ring: the same margin on every side, and the
    /// same rounded corners, edge and surface.
    /// </summary>
    private void BuildArc(double glyphSize, double labelSize)
    {
        int count = _arcTargets.Length;
        SplitRows();
        if (count == 0)
        {
            _arc.Data = _arcOutline.Data = Geometry.Empty;
            _arcShadow.Source = null;
            _arcShadowShape = null;
            return;
        }

        double corner = Math.Min(_settings.WheelSize * 0.03, ArcDepth * 0.25);
        _arcSpan = 0;
        int first = 0;
        double buttonWidth = 0;
        bool wedges = _style is WheelStyle.Classic or WheelStyle.Facet;
        for (int row = 0; row < _arcRows; row++)
        {
            int n = _rowCount[row];
            double inner = RowInner(row), outer = RowOuter(row);
            double labelRadius = (inner + outer) / 2;
            // Each button is about as wide as it is tall, until the row reaches the arc's limit. The
            // second arc's buttons are exactly as wide as the first's (in pixels, so fewer degrees).
            double wanted = row == 0
                ? _settings.WheelSize * 0.24 / labelRadius * 180 / Math.PI
                : buttonWidth / labelRadius * 180 / Math.PI;
            double step = _rowStep[row] = Math.Min(MaxExpansionSpan / n, wanted);
            double span = _rowSpan[row] = step * n;
            if (row == 0)
                buttonWidth = step * Math.PI / 180 * labelRadius;
            _arcSpan = Math.Max(_arcSpan, span);
            // A lit button grows out to the arc's edge on the outer row, and to the middle of the gap
            // between the rows on the inner one.
            double glowOuter = row == 0 ? FirstArcEdge : ArcRim;
            double labelWidth = step * Math.PI / 180 * labelRadius - Gap - corner;
            double rowLabelSize = FitLabels(_arcTargets.Skip(first).Take(n).Select(t => _actions[t].Label), labelSize, labelWidth);
            for (int i = 0; i < n; i++)
            {
                // i counts from the row's right end, which is its clockwise start below the wheel and
                // its clockwise end above it.
                double mid = ArcCenter + ArcDirection * ((i + 0.5) * step - span / 2);
                double from = mid - step / 2;
                int target = _arcTargets[first + i];
                if (_style == WheelStyle.Halo)
                {
                    AddHaloButton(_arcLayer, target, _actions[target], mid, labelRadius, labelWidth, inArc: true);
                    continue;
                }
                var shape = wedges ? Segment(from, from + step, inner, outer, Gap, corner) : Geometry.Empty;
                // Square outer corners like the ring's, the end buttons included, which pop out past the
                // arc's rounded ends a little when lit, the way ring buttons pop out past the disc's edge.
                var glow = _design == null ? Band(from, from + step, inner, glowOuter, Gap / 2, corner, 0) : Geometry.Empty;
                AddButton(_arcLayer, target, _actions[target], shape, corner, glow, _settings.Accent,
                    mid, labelRadius, glyphSize, rowLabelSize, labelWidth, inArc: true);
            }
            first += n;
        }
        double arcFrom = ArcCenter - _arcSpan / 2, to = ArcCenter + _arcSpan / 2;

        // The end buttons' sides sit half a gap inside the arc's span, so the backdrop's ends sit the
        // margin beyond those. Its inner edge tucks just under the disc's, leaving no seam to cross.
        double side = Gap / 2 - Inset;
        if (_style == WheelStyle.Halo)
        {
            if (_arcRows == 1)
            {
                _arc.Data = Frozen(Band(arcFrom, to, Radius - 1, ArcRim, side, 0, 0));
                SetArcShadow(Frozen(Band(arcFrom, to, Radius, ArcRim, side, 0, 0)));
                _arcOutline.Data = Frozen(Band(arcFrom, to, Radius, ArcRim, side, 0, 0, closed: false));
                return;
            }
            double haloEdge = FirstArcEdge;
            double haloFromA = ArcCenter - _rowSpan[0] / 2, haloToA = ArcCenter + _rowSpan[0] / 2;
            double haloFromB = ArcCenter - _rowSpan[1] / 2, haloToB = ArcCenter + _rowSpan[1] / 2;
            var haloSecond = Band(haloFromB, haloToB, haloEdge, ArcRim, side, 0, 0);
            _arc.Data = Frozen(new GeometryGroup
            {
                FillRule = FillRule.Nonzero,
                Children = { Band(haloFromA, haloToA, Radius - 1, haloEdge, side, 0, 0), Band(haloFromB, haloToB, haloEdge - 1, ArcRim, side, 0, 0) },
            });
            SetArcShadow(Frozen(new GeometryGroup
            {
                FillRule = FillRule.Nonzero,
                Children = { Band(haloFromA, haloToA, Radius, haloEdge, side, 0, 0), haloSecond },
            }));
            _arcOutline.Data = Frozen(new GeometryGroup
            {
                Children = { Band(haloFromA, haloToA, Radius, haloEdge, side, 0, 0, closed: false), haloSecond },
            });
            return;
        }
        double outerCorner = Math.Min(corner + Inset, (ArcRim - Radius) / 2);
        if (_arcRows == 1)
        {
            _arc.Data = Band(arcFrom, to, Radius - 1, ArcRim, side, 0, outerCorner);
            // Drawn from the part outside the disc only, so the two shadows meet without doubling up.
            SetArcShadow(Band(arcFrom, to, Radius, ArcRim, side, 0, outerCorner));
            // The outline follows the backdrop's sides and outer edge; along the disc, the disc's own edge does.
            _arcOutline.Data = Band(arcFrom, to, Radius, ArcRim, side, 0, outerCorner, closed: false);
            return;
        }

        // Two rows: two arcs of their own, each as wide as its buttons. The first hangs from the disc
        // as a single arc does; the second starts exactly at the first one's edge, with all four
        // corners rounded.
        double edge = FirstArcEdge;
        double firstCorner = Math.Min(corner + Inset, (edge - Radius) / 2);
        double secondCorner = Math.Min(corner + Inset, (ArcRim - edge) / 2);
        double fromA = ArcCenter - _rowSpan[0] / 2, toA = ArcCenter + _rowSpan[0] / 2;
        double fromB = ArcCenter - _rowSpan[1] / 2, toB = ArcCenter + _rowSpan[1] / 2;
        var second = Band(fromB, toB, edge, ArcRim, side, secondCorner, secondCorner);
        _arc.Data = new GeometryGroup { Children = { Band(fromA, toA, Radius - 1, edge, side, 0, firstCorner), second } };
        SetArcShadow(new GeometryGroup { Children = { Band(fromA, toA, Radius, edge, side, 0, firstCorner), second } });
        // The first arc's outline stops at the disc, like a single arc's; the second's goes all round,
        // its inner edge being the line where the two arcs meet.
        _arcOutline.Data = new GeometryGroup
        {
            Children = { Band(fromA, toA, Radius, edge, side, 0, firstCorner, closed: false), second },
        };
    }

    /// <summary>Notes the arc's shape for its shadow, which is drawn when the arc first opens.</summary>
    private void SetArcShadow(Geometry shape)
    {
        // Everything else the shape depends on comes from the settings, which clear the cache.
        _arcShadowKey = string.Join("|", _style, _arcRows, _arcSpan, _rowSpan[0], _rowSpan[1], ArcCenter);
        _arcShadowShape = shape;
    }

    /// <summary>Caches the current arc's shadow so opening it can start with the picture ready.</summary>
    internal void PrepareArcShadow()
    {
        if (_arcShadowShape == null)
            return;
        if (!_arcShadows.TryGetValue(_arcShadowKey, out var shadow))
        {
            // Keep a few common arc shapes for later drags (each kind of file, above or below).
            if (_arcShadows.Count >= 6)
                _arcShadows.Clear();
            _arcShadows[_arcShadowKey] = shadow = _style == WheelStyle.Halo ? HaloShadow(_arcShadowShape) : Shadow(_arcShadowShape);
        }
        if (_arcShadow.Source != shadow.Source)
            PlaceShadow(_arcShadow, shadow);
    }

    /// <summary>
    /// How many buttons each arc gets. Up to <see cref="SingleArcMax"/> share one arc; past that they
    /// split as evenly as they can with the first arc always holding more: 4+2, 4+3, 5+3, 5+4, 6+4, 6+5.
    /// Dialog buttons come last, so they end up at the left end.
    /// </summary>
    internal static (int First, int Second) RowsFor(int count)
    {
        if (count <= SingleArcMax)
            return (count, 0);
        int first = count / 2 + 1;
        return (first, count - first);
    }

    private void SplitRows()
    {
        (_rowCount[0], _rowCount[1]) = RowsFor(_arcTargets.Length);
        _arcRows = _rowCount[1] > 0 ? 2 : 1;
    }

    private void BuildCenter()
    {
        if (_style == WheelStyle.Halo)
        {
            BuildHaloCenter();
            return;
        }
        _centerFill = new SolidColorBrush(_palette.CenterFill);
        _centerDisc = new Ellipse
        {
            Width = CenterRadius * 2,
            Height = CenterRadius * 2,
            Fill = _centerFill,
            Stroke = new SolidColorBrush(_palette.CenterStroke),
            StrokeThickness = 1,
        };
        SetLeft(_centerDisc, Mid - CenterRadius);
        SetTop(_centerDisc, Mid - CenterRadius);
        _layer.Children.Add(_centerDisc);

        double width = CenterRadius * 2 - 12;
        _centerText = new TextBlock
        {
            Foreground = new SolidColorBrush(_palette.CenterLabel),
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 0),
        };
        if (_centerDetail == null)
        {
            // A message ("Drag onto a button", "Needs Microsoft Office"): up to two lines.
            _centerText.Text = _centerLabel;
            _centerText.FontSize = 9.5;
            _centerText.TextWrapping = TextWrapping.Wrap;
            _centerText.MaxHeight = 26;
        }
        else
        {
            // A file's name on one line, shortened in the middle so its extension stays visible.
            _centerText.FontSize = _design == null ? 10 : 10.5;
            _centerText.FontWeight = FontWeights.SemiBold;
            _centerText.Text = FitMiddle(_centerLabel, _centerText, width);
        }
        if (_design != null)
        {
            // The extension fits on the resting line. An action can use the detail line as well.
            _centerText.TextWrapping = TextWrapping.Wrap;
            _centerText.LineHeight = 12;
            _centerText.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            _centerText.MaxHeight = 27;
        }
        _centerDetailText = new TextBlock
        {
            Text = _centerDetail ?? "",
            FontSize = 9.5,
            Foreground = new SolidColorBrush(_design?.DetailText ?? _palette.CenterLabel),
            Opacity = _design == null ? 0.8 : 1,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = _centerDetail == null ? Visibility.Collapsed : Visibility.Visible,
        };
        var center = new StackPanel
        {
            Width = width,
            Children =
            {
                new TextBlock
                {
                    Text = Glyphs.Cancel,
                    FontFamily = IconFont,
                    FontSize = Math.Max(11, CenterRadius * 0.32),
                    Foreground = new SolidColorBrush(_palette.CenterGlyph),
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                _centerText,
                _centerDetailText,
            },
        };
        center.Measure(new Size(center.Width, double.PositiveInfinity));
        SetLeft(center, Mid - center.Width / 2);
        // Placed once, so swapping in "Cancel" for a two-line label doesn't make the icon jump.
        SetTop(center, Mid - center.DesiredSize.Height / 2);
        _layer.Children.Add(center);
        _centerFittedLabel = _centerText.Text;
    }

    /// <summary>
    /// The text as it is if it fits in <paramref name="width"/>, else with its middle replaced by "…":
    /// "IMG_2025…_Pro.jpg" keeps both how the name starts and what kind of file it is.
    /// </summary>
    private static string FitMiddle(string text, TextBlock style, double width)
    {
        double Measure(string s) => new FormattedText(s, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(style.FontFamily, style.FontStyle, style.FontWeight, style.FontStretch), style.FontSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
        if (Measure(text) <= width)
            return text;
        // Keep a little more of the start than the end, and always the extension.
        int extension = text.LastIndexOf('.') is var dot and >= 0 ? text.Length - dot : 0;
        int tail = Math.Min(text.Length / 2, Math.Max(6, extension + 3));
        for (int head = text.Length - tail - 1; head > 1; head--)
        {
            string candidate = text[..head] + "…" + text[^tail..];
            if (Measure(candidate) <= width)
                return candidate;
        }
        return text[..1] + "…" + text[^Math.Min(tail, text.Length - 1)..];
    }

    /// <param name="corner">Rounding of the resting shape, which <see cref="Segment"/> left for the stroke to add.</param>
    /// <summary>
    /// The label size for a whole row of buttons (the ring, or one arc): the usual size, or a little
    /// smaller if that's what it takes for the widest label to fit its button. One size for the row,
    /// so its labels don't vary from button to button.
    /// </summary>
    private static double FitLabels(IEnumerable<string> labels, double labelSize, double labelWidth)
    {
        double widest = labels.Select(label => new FormattedText(label, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            labelSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace).DefaultIfEmpty(0).Max();
        return widest > labelWidth ? Math.Max(Math.Max(8.5, labelSize * 0.7), labelSize * labelWidth / widest) : labelSize;
    }

    /// <param name="labelWidth">Widest the label may be before it's shortened with "…" (the centre has it in full).</param>
    private void AddButton(Canvas host, int target, WheelAction action, Geometry shape, double corner,
                           Geometry glowShape, Color glowColor, double midAngle, double labelRadius,
                           double glyphSize, double labelSize, double labelWidth, bool inArc)
    {
        // Wrapped, and shortened with "…" only past two lines, if it's still too wide at the row's size
        // (see FitLabels); the centre says it in full while the button is lit.
        var at = PointAt(midAngle, labelRadius);
        double maxWidth = Math.Max(labelWidth, labelSize * 3);

        var content = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Children =
            {
                new TextBlock
                {
                    Text = action.Glyph,
                    FontFamily = IconFont,
                    FontSize = glyphSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                new TextBlock
                {
                    Text = action.Label,
                    FontSize = labelSize,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0),
                    MaxWidth = maxWidth,
                    // Still too wide at the row's smallest size: two lines, and only then "…".
                    TextWrapping = _design == null ? TextWrapping.Wrap : TextWrapping.WrapWithOverflow,
                    TextAlignment = TextAlignment.Center,
                    MaxHeight = labelSize * 2.7,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        };
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(content, at.X - content.DesiredSize.Width / 2);
        SetTop(content, at.Y - content.DesiredSize.Height / 2);

        Path body, glow;
        if (_design == null)
        {
            body = new Path { Data = shape, StrokeThickness = corner * 2, StrokeLineJoin = PenLineJoin.Round };
            Paint(body, action.IsTool ? WithAlpha(_settings.Accent, 0x48) : _palette.Segment);
            glow = new Path { Data = glowShape, Fill = new SolidColorBrush(glowColor), Opacity = 0 };
        }
        else
            (body, glow) = FacetButton(action, shape, corner, labelRadius);

        var text = new SolidColorBrush(_palette.Text);
        var group = new Canvas { RenderTransform = new TranslateTransform(), Children = { body, glow, content } };
        TextElement.SetForeground(group, text);
        host.Children.Add(group);
        _buttons.Add(new WheelButton(target, group, body, glow, text, midAngle, at));
    }

    /// <summary>
    /// One ring segment between two angles, shrunk by <paramref name="corner"/> on every side. Stroking
    /// it with a round-joined pen of twice that width grows it back to full size with rounded corners.
    /// The sides are offset parallel to the slice's edges, so the gaps between segments are even.
    /// </summary>
    private PathGeometry Segment(double fromDeg, double toDeg, double inner, double outer, double gap, double corner)
    {
        double ro = outer - corner, ri = inner + corner;
        double offset = gap / 2 + corner;
        double outerInset = Math.Asin(Math.Min(1, offset / ro)) * 180 / Math.PI;
        double innerInset = Math.Asin(Math.Min(1, offset / ri)) * 180 / Math.PI;

        var figure = new PathFigure { StartPoint = PointAt(fromDeg + outerInset, ro), IsClosed = true };
        bool large = toDeg - fromDeg - 2 * outerInset > 180;
        figure.Segments.Add(new ArcSegment(PointAt(toDeg - outerInset, ro), new Size(ro, ro), 0, large, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(PointAt(toDeg - innerInset, ri), true));
        figure.Segments.Add(new ArcSegment(PointAt(fromDeg + innerInset, ri), new Size(ri, ri), 0, large, SweepDirection.Counterclockwise, true));
        return new PathGeometry(new[] { figure });
    }

    /// <summary>
    /// A band between two angles and radii whose corners can each be square (0) or rounded. It's what
    /// the hover glows are (rounded inner corners, square outer ones, reaching the edge the button sits
    /// on) and what the arc's backdrop is (the reverse). Corners are true fillet arcs: a circle of the
    /// corner's radius touching both the side and the edge, since the stroke trick in
    /// <see cref="Segment"/> would round every corner alike.
    /// </summary>
    /// <param name="side">How far each side sits inside its radial line; negative puts it outside.</param>
    /// <param name="closed">False leaves off the inner edge, for an outline that stops at the disc.</param>
    private PathGeometry Band(double fromDeg, double toDeg, double inner, double outer, double side,
                              double innerCorner, double outerCorner, bool closed = true)
    {
        // Point "along" the radial line at an angle, then "across" it towards the band's inside.
        Point At(double degrees, bool isStart, double along, double across)
        {
            double rad = degrees * Math.PI / 180;
            double ux = Math.Sin(rad), uy = -Math.Cos(rad);              // outward along the edge
            double sign = isStart ? 1 : -1;                              // inside is clockwise of the start edge
            double nx = Math.Cos(rad) * sign, ny = Math.Sin(rad) * sign; // across, towards the inside
            return new Point(Mid + along * ux + across * nx, Mid + along * uy + across * ny);
        }

        // Where a corner's fillet touches the side, and where it touches the curved edge.
        (Point Side, Point Edge) Corner(double degrees, bool isStart, double radius, double corner, bool outerEdge)
        {
            if (corner <= 0)
            {
                var p = At(degrees, isStart, Math.Sqrt(radius * radius - side * side), side);
                return (p, p);
            }
            double toCentre = outerEdge ? radius - corner : radius + corner;
            double along = Math.Sqrt(toCentre * toCentre - (side + corner) * (side + corner));
            var centre = At(degrees, isStart, along, side + corner);
            double scale = radius / toCentre;
            return (At(degrees, isStart, along, side), new Point(Mid + (centre.X - Mid) * scale, Mid + (centre.Y - Mid) * scale));
        }

        var startOut = Corner(fromDeg, true, outer, outerCorner, true);
        var endOut = Corner(toDeg, false, outer, outerCorner, true);
        var endIn = Corner(toDeg, false, inner, innerCorner, false);
        var startIn = Corner(fromDeg, true, inner, innerCorner, false);
        bool large = toDeg - fromDeg > 180;

        void Fillet(PathFigure f, Point to, double corner)
        {
            if (corner > 0)
                f.Segments.Add(new ArcSegment(to, new Size(corner, corner), 0, false, SweepDirection.Clockwise, true));
        }

        // Clockwise round the outline: out along the start side, along the outer edge, back in along
        // the end side, then back along the inner edge.
        var figure = new PathFigure { StartPoint = startIn.Side, IsClosed = closed };
        figure.Segments.Add(new LineSegment(startOut.Side, true));
        Fillet(figure, startOut.Edge, outerCorner);
        figure.Segments.Add(new ArcSegment(endOut.Edge, new Size(outer, outer), 0, large, SweepDirection.Clockwise, true));
        Fillet(figure, endOut.Side, outerCorner);
        figure.Segments.Add(new LineSegment(endIn.Side, true));
        if (closed)
        {
            Fillet(figure, endIn.Edge, innerCorner);
            figure.Segments.Add(new ArcSegment(startIn.Edge, new Size(inner, inner), 0, large, SweepDirection.Counterclockwise, true));
            Fillet(figure, startIn.Side, innerCorner);
        }
        return new PathGeometry(new[] { figure });
    }

    private Geometry Ring(double inner, double outer) => new GeometryGroup
    {
        FillRule = FillRule.EvenOdd,
        Children =
        {
            new EllipseGeometry(new Point(Mid, Mid), outer, outer),
            new EllipseGeometry(new Point(Mid, Mid), inner, inner),
        },
    };

    /// <summary>A point at an angle (degrees clockwise from 12 o'clock) and radius from the centre.</summary>
    private Point PointAt(double degrees, double radius)
    {
        double rad = degrees * Math.PI / 180;
        return new Point(Mid + radius * Math.Sin(rad), Mid - radius * Math.Cos(rad));
    }

    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    /// <summary>Dark text on light accents, white text on dark ones.</summary>
    private static Color ContrastText(Color c) =>
        (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255 > 0.62 ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White;
}
