using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Circularity;

internal enum WheelStyle { Classic, Facet, Halo }

internal sealed partial class WheelView
{
    private const double HaloDesignRadius = 174.0;
    private static readonly FontFamily HaloDisplayFont = new("Segoe UI Variable Display, Segoe UI");
    private static readonly Duration ThumbnailFade = TimeSpan.FromMilliseconds(120);
    private static readonly Color HaloDefaultAccent = Color.FromRgb(0x8B, 0x5C, 0xF6);
    private static readonly Color HaloDefaultStrongAccent = Color.FromRgb(0x7C, 0x3A, 0xED);
    private static readonly Color HaloCancelColor = Color.FromRgb(0xE5, 0x48, 0x4D);

    private static readonly Brush HaloFadeBrush = Frozen(new LinearGradientBrush
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(0, 1),
        GradientStops =
        {
            new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 0.45),
            new GradientStop(Color.FromArgb(0x9E, 0, 0, 0), 1.0),
        },
    });
    private static readonly Brush HaloCancelOverlayBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x88, 0xE5, 0x48, 0x4D)));
    private static readonly Brush HaloSubWhiteBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush HaloFallbackIconBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush HaloFallbackExtBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xBA, 0xFF, 0xFF, 0xFF)));

    private WheelStyle _style;
    private DesignMotion? _motion;
    private DesignColors? _design;
    private HaloColors? _halo;
    private Brush? _restingTile, _toolTile, _openTile;
    private Brush[] _facetHighlights = Array.Empty<Brush>();

    // Halo frozen brushes & cached visuals (rebuilt on ApplySettings / Rebuild, zero per-frame allocations).
    private Brush? _haloDiscBrush, _haloRimBrush, _haloRingBrush, _haloAccentBrush, _haloStrongBrush;
    private Brush? _haloFallbackBrush, _haloFocusBrush;
    private readonly Dictionary<string, ShadowBitmap> _haloDiscShadows = new();
    private Path? _haloAimArc;
    private RotateTransform? _haloAimRotate;
    private bool _haloAimVisible;
    private Path? _haloRingFocus, _haloArcFocus;
    private Image? _haloThumbImage;
    private Rectangle? _haloCancelOverlay;
    private SolidColorBrush? _haloCenterRingBrush;
    private TextBlock? _haloLine1, _haloLine2;
    private string _haloIdleLine1 = "", _haloIdleLine2 = "", _haloActiveLine2 = "";

    private sealed record DesignMotion(
        Duration IntroFade, Duration IntroGrow, double IntroScale,
        Duration In, Duration Out, double Push,
        Duration ArcFade, Duration ArcGrow, double ArcScale,
        Duration Exit, double ExitScale, double Overshoot = 0);

    private static readonly DesignMotion FacetMotion = new(
        Ms(105), Ms(185), 0.89, Ms(105), Ms(150), 0.012,
        Ms(105), Ms(180), 0.92, Ms(100), 0.94, Overshoot: 0.22);
    private static readonly DesignMotion HaloMotion = new(
        Ms(100), Ms(165), 0.96, Ms(105), Ms(125), 0,
        Ms(110), Ms(160), 0.97, Ms(95), 0.97);

    private static Duration Ms(double time) => TimeSpan.FromMilliseconds(time);

    private double HaloScale => Radius / HaloDesignRadius;
    private double HaloPhotoRadius => 60.0 * HaloScale;
    private double HaloCenterRingRadius => 64.0 * HaloScale;
    private double HaloInnerRingRadius => 88.0 * HaloScale;
    private double HaloTargetRadius => 132.0 * HaloScale;

    /// <summary>Pixel width/height to request from the shell thumbnail loader for Halo's centre circle.</summary>
    internal int HaloThumbnailPixelSize(double dpiScale) =>
        Math.Clamp((int)Math.Ceiling(2.0 * HaloPhotoRadius * Math.Max(1.0, dpiScale)), 64, 512);

    /// <summary>Sets or clears Halo's centre thumbnail, optionally cross-fading it in over 120 ms.</summary>
    public void SetThumbnail(BitmapSource? thumbnail, bool animate = false)
    {
        _thumbnail = thumbnail;
        if (_style != WheelStyle.Halo || _haloThumbImage == null)
            return;

        if (thumbnail == null)
        {
            _haloThumbImage.BeginAnimation(OpacityProperty, null);
            _haloThumbImage.Source = null;
            _haloThumbImage.Opacity = 0;
            return;
        }

        _haloThumbImage.Source = thumbnail;
        if (animate)
        {
            _haloThumbImage.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, ThumbnailFade) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            AnimationStarted?.Invoke(ThumbnailFade.TimeSpan);
        }
        else
        {
            _haloThumbImage.BeginAnimation(OpacityProperty, null);
            _haloThumbImage.Opacity = 1;
        }
    }

    private Duration HoverDuration(bool on) =>
        on ? _motion?.In ?? HoverIn : _motion?.Out ?? HoverOut;

    private DoubleAnimation Growing(double from, Duration duration)
    {
        double overshoot = _motion?.Overshoot ?? 0.3;
        return new DoubleAnimation(from, 1, duration)
        {
            EasingFunction = overshoot > 0
                ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = overshoot }
                : new CubicEase { EasingMode = EasingMode.EaseOut },
        };
    }

    private void ApplyFacet(bool dark)
    {
        var design = DesignColors.Create(dark, _settings.Accent);
        _design = design;
        _palette = new Palette(design.BackdropTop, design.BackdropBottom, design.Edge, design.Edge,
            design.Tile, design.More, design.Text, design.Hub, design.Edge,
            design.Text, design.Text, design.ShadowOpacity);

        // Tiles share frozen brushes. Facet reserves the extra gradient brush for the active rim.
        _restingTile = Frozen(new SolidColorBrush(design.Tile));
        _toolTile = Frozen(new SolidColorBrush(design.Tool));
        _openTile = Frozen(new SolidColorBrush(design.More));
        _facetHighlights = new[] { FacetHighlight(design, Radius - Inset),
            FacetHighlight(design, RowOuter(0)), FacetHighlight(design, RowOuter(1)) };
    }

    private Brush FacetHighlight(DesignColors design, double outer)
    {
        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = new Point(Mid, Mid),
            GradientOrigin = new Point(Mid, Mid),
            RadiusX = outer,
            RadiusY = outer,
            GradientStops =
            {
                new GradientStop(design.Selected, 0),
                new GradientStop(design.Selected, 1 - 2.6 / outer),
                new GradientStop(design.FocusEdge, 1 - 2.1 / outer),
            },
        };
        return Frozen(brush);
    }

    private (Path Body, Path Glow) FacetButton(WheelAction action, Geometry wedge, double corner, double labelRadius)
    {
        // Both layers follow the wedge's rounded corners, including when the accent fades.
        wedge.Freeze();
        var rest = action.IsTool ? _toolTile : _restingTile;
        var selected = action.Kind == WheelActionKind.More
            ? _openTile
            : _facetHighlights[labelRadius < Radius ? 0 : labelRadius < FirstArcEdge ? 1 : 2];
        return (Wedge(rest, 1), Wedge(selected, 0));

        Path Wedge(Brush? brush, double opacity) => new()
        {
            Data = wedge,
            Fill = brush,
            Stroke = brush,
            StrokeThickness = corner * 2,
            StrokeLineJoin = PenLineJoin.Round,
            Opacity = opacity,
        };
    }

    // --- Halo ---

    private void ApplyHalo(bool dark)
    {
        var halo = HaloColors.Create(dark, _settings.Accent, _settings.Opacity);
        _halo = halo;
        _haloDiscBrush = Frozen(new SolidColorBrush(halo.Disc));
        _haloRimBrush = Frozen(new SolidColorBrush(halo.Rim));
        _haloRingBrush = Frozen(new SolidColorBrush(halo.Ring));
        _haloAccentBrush = Frozen(new SolidColorBrush(halo.Accent));
        _haloStrongBrush = Frozen(new SolidColorBrush(halo.StrongAccent));
        _haloFocusBrush = Frozen(new SolidColorBrush(halo.FocusRing));
        _haloFallbackBrush = Frozen(new LinearGradientBrush(halo.FallbackTop, halo.FallbackBottom, new Point(0, 0), new Point(0, 1)));
    }

    private void ApplyHaloBackdrop()
    {
        double rimWidth = 1.2 * HaloScale;
        _disc.Fill = _haloDiscBrush;
        _disc.Stroke = _haloRimBrush;
        _disc.StrokeThickness = rimWidth;

        string discKey = $"{_settings.WheelSize}|{_halo!.Dark}|{_halo.ShadowOpacity:F3}|{DpiKey()}";
        if (!_haloDiscShadows.TryGetValue(discKey, out var discShadow))
        {
            if (_haloDiscShadows.Count >= 8)
                _haloDiscShadows.Clear();
            _haloDiscShadows[discKey] = discShadow = HaloShadow(new EllipseGeometry(new Point(Mid, Mid), Radius, Radius));
        }
        PlaceShadow(_discShadow, discShadow);

        _arc.Fill = _haloDiscBrush;
        _arcOutline.Stroke = _haloRimBrush;
        _arcOutline.StrokeThickness = rimWidth;
    }

    private int DpiKey()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        return (int)Math.Round(dpi.PixelsPerInchX);
    }

    /// <summary>Halo drop shadow matching concepts.html: blur 18, dy 12, #0A0C14, opacity .5 dark / .18 light (scaled).</summary>
    private ShadowBitmap HaloShadow(Geometry shape)
    {
        double s = HaloScale;
        double blur = 22.0 * s;
        double dy = 12.0 * s;
        int size = (int)Math.Ceiling(Extent);
        var bounds = shape.Bounds;
        bounds.Offset(0, dy);
        bounds.Inflate(blur + 2, blur + 2);
        int left = Math.Max(0, (int)Math.Floor(bounds.Left));
        int top = Math.Max(0, (int)Math.Floor(bounds.Top));
        int width = Math.Max(1, Math.Min(size, (int)Math.Ceiling(bounds.Right)) - left);
        int height = Math.Max(1, Math.Min(size, (int)Math.Ceiling(bounds.Bottom)) - top);
        byte alpha = (byte)Math.Round(Math.Clamp(_halo!.ShadowOpacity, 0, 1) * 255);
        var path = new Path
        {
            Data = new GeometryGroup { Children = { shape }, Transform = new TranslateTransform(-left, dy - top) },
            Fill = Frozen(new SolidColorBrush(Color.FromArgb(alpha, 0x0A, 0x0C, 0x14))),
            Effect = new BlurEffect { Radius = blur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality },
        };
        path.Measure(new Size(width, height));
        path.Arrange(new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(path);
        bitmap.Freeze();
        return new ShadowBitmap(bitmap, left, top);
    }

    private void ClearHaloVisuals()
    {
        _haloAimArc = null;
        _haloAimRotate = null;
        _haloAimVisible = false;
        _haloRingFocus = null;
        _haloArcFocus = null;
        _haloThumbImage = null;
        _haloCancelOverlay = null;
        _haloCenterRingBrush = null;
        _haloLine1 = null;
        _haloLine2 = null;
    }

    private void BuildHaloChrome()
    {
        double s = HaloScale;
        double rRing = HaloInnerRingRadius;

        // Inner ring at r=88 (scaled).
        var ring = new Ellipse
        {
            Width = rRing * 2,
            Height = rRing * 2,
            Stroke = _haloRingBrush,
            StrokeThickness = 1.2 * s,
        };
        SetLeft(ring, Mid - rRing);
        SetTop(ring, Mid - rRing);
        _layer.Children.Add(ring);

        // Aim arc: ±24° centered at 0° (12 o'clock), rotated via RotateTransform so gliding allocates nothing per frame.
        _haloAimRotate = new RotateTransform(0, Mid, Mid);
        _haloAimArc = new Path
        {
            Data = Frozen(ArcGeometry(rRing, -24, 24)),
            Stroke = _haloAccentBrush,
            StrokeThickness = 3.0 * s,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Opacity = 0,
            RenderTransform = _haloAimRotate,
        };
        _haloAimVisible = false;
        _layer.Children.Add(_haloAimArc);

        // Reusable keyboard focus rings (one on main ring layer, one on More arc layer).
        _haloRingFocus = MakeHaloFocusRing(s);
        _haloArcFocus = MakeHaloFocusRing(s);
        Panel.SetZIndex(_haloRingFocus, 10);
        Panel.SetZIndex(_haloArcFocus, 10);
        _layer.Children.Add(_haloRingFocus);
        _arcLayer.Children.Add(_haloArcFocus);
    }

    private Path MakeHaloFocusRing(double s) => new()
    {
        Stroke = _haloFocusBrush,
        StrokeThickness = Math.Max(1.5, 2.0 * s),
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };

    private PathGeometry ArcGeometry(double radius, double fromDeg, double toDeg)
    {
        var figure = new PathFigure { StartPoint = PointAt(fromDeg, radius), IsClosed = false };
        bool large = toDeg - fromDeg > 180;
        figure.Segments.Add(new ArcSegment(PointAt(toDeg, radius), new Size(radius, radius), 0, large, SweepDirection.Clockwise, true));
        return new PathGeometry(new[] { figure });
    }

    private void AddHaloButton(Canvas host, int target, WheelAction action, double midAngle, double labelRadius,
                               double labelWidth, bool inArc)
    {
        double s = HaloScale;
        var at = PointAt(midAngle, labelRadius);
        var textBrush = new SolidColorBrush(_halo!.Ink);

        FrameworkElement content;
        Geometry glowGeometry, focusGeometry;
        double focusPad = Math.Max(2.0, 2.5 * s);

        if (action.Kind == WheelActionKind.Convert)
        {
            double fontSize = (inArc ? 16.0 : 19.5) * s;
            double maxTextWidth = Math.Max(labelWidth + Gap * 0.4, fontSize * 2.4);
            double measured = MeasureDisplayText(action.Label, fontSize, FontWeights.SemiBold);
            if (measured > maxTextWidth)
            {
                fontSize = Math.Max(10.5 * s, fontSize * maxTextWidth / measured);
                measured = MeasureDisplayText(action.Label, fontSize, FontWeights.SemiBold);
            }

            var tb = new TextBlock
            {
                Text = action.Label,
                FontFamily = HaloDisplayFont,
                FontWeight = FontWeights.SemiBold,
                FontSize = fontSize,
                TextAlignment = TextAlignment.Center,
            };
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            SetLeft(tb, at.X - tb.DesiredSize.Width / 2);
            SetTop(tb, at.Y - tb.DesiredSize.Height / 2);
            content = tb;

            double pillH = 33.0 * s;
            double pillW = Math.Max(tb.DesiredSize.Width + 22.0 * s, pillH);
            double pillR = 16.5 * s;
            glowGeometry = Frozen(new RectangleGeometry(new Rect(at.X - pillW / 2, at.Y - pillH / 2, pillW, pillH), pillR, pillR));
            focusGeometry = Frozen(new RectangleGeometry(
                new Rect(at.X - pillW / 2 - focusPad, at.Y - pillH / 2 - focusPad, pillW + 2 * focusPad, pillH + 2 * focusPad),
                pillR + focusPad, pillR + focusPad));
        }
        else
        {
            bool isMore = action.Kind == WheelActionKind.More;
            double glyphSize = (inArc ? 18.0 : 21.0) * s;
            double fontSize = (inArc ? 12.5 : 14.0) * s;
            double rectW = 80.0 * s;
            double rectH = 56.0 * s;
            double rectR = 14.0 * s;
            double maxTextWidth = Math.Max(rectW - 8.0 * s, Math.Min(labelWidth, rectW * 1.45));

            FrameworkElement iconElement;
            if (isMore)
            {
                // Three crisp dots matching concepts.html (gap 6, r 2 scaled).
                double gap = 6.0 * s, r = 2.0 * s;
                var dots = new Path
                {
                    Data = Frozen(new GeometryGroup
                    {
                        Children =
                        {
                            new EllipseGeometry(new Point(r, r), r, r),
                            new EllipseGeometry(new Point(r + gap, r), r, r),
                            new EllipseGeometry(new Point(r + 2 * gap, r), r, r),
                        },
                    }),
                    Width = 2 * gap + 2 * r,
                    Height = 2 * r,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4.0 * s, 0, 5.0 * s),
                    Fill = textBrush,
                };
                iconElement = dots;
            }
            else
            {
                iconElement = new TextBlock
                {
                    Text = action.Glyph,
                    FontFamily = IconFont,
                    FontSize = glyphSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 2.0 * s),
                };
            }

            var label = new TextBlock
            {
                Text = action.Label,
                FontFamily = HaloDisplayFont,
                FontWeight = FontWeights.SemiBold,
                FontSize = fontSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                MaxWidth = maxTextWidth,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = fontSize * 2.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Children = { iconElement, label },
            };
            stack.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            SetLeft(stack, at.X - stack.DesiredSize.Width / 2);
            SetTop(stack, at.Y - stack.DesiredSize.Height / 2);
            content = stack;

            double w = Math.Max(rectW, stack.DesiredSize.Width + 12.0 * s);
            double h = Math.Max(rectH, stack.DesiredSize.Height + 8.0 * s);
            glowGeometry = Frozen(new RectangleGeometry(new Rect(at.X - w / 2, at.Y - h / 2, w, h), rectR, rectR));
            focusGeometry = Frozen(new RectangleGeometry(
                new Rect(at.X - w / 2 - focusPad, at.Y - h / 2 - focusPad, w + 2 * focusPad, h + 2 * focusPad),
                rectR + focusPad, rectR + focusPad));
        }

        var body = new Path { Data = Geometry.Empty };
        var glow = new Path { Data = glowGeometry, Fill = _haloStrongBrush, Opacity = 0 };
        var group = new Canvas { RenderTransform = new TranslateTransform(), Children = { body, glow, content } };
        TextElement.SetForeground(group, textBrush);
        host.Children.Add(group);
        _buttons.Add(new WheelButton(target, group, body, glow, textBrush, midAngle, at, focusGeometry, inArc));
    }

    private void BuildHaloCenter()
    {
        double s = HaloScale;
        double rPhoto = HaloPhotoRadius;
        double dPhoto = rPhoto * 2;
        double rRing = HaloCenterRingRadius;

        var container = new Canvas
        {
            Width = dPhoto,
            Height = dPhoto,
            Clip = Frozen(new EllipseGeometry(new Point(rPhoto, rPhoto), rPhoto, rPhoto)),
        };
        SetLeft(container, Mid - rPhoto);
        SetTop(container, Mid - rPhoto);

        // 1. Neutral fallback surface (always beneath the thumbnail).
        container.Children.Add(new Rectangle { Width = dPhoto, Height = dPhoto, Fill = _haloFallbackBrush });

        // 2. Fallback file-type icon and extension in the upper part of the circle.
        var (fallbackGlyph, fallbackExt) = HaloFallbackBadge();
        var fallbackStack = new StackPanel { Orientation = Orientation.Vertical, Width = dPhoto };
        fallbackStack.Children.Add(new TextBlock
        {
            Text = fallbackGlyph,
            FontFamily = IconFont,
            FontSize = 24.0 * s,
            Foreground = HaloFallbackIconBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        if (!string.IsNullOrEmpty(fallbackExt))
        {
            fallbackStack.Children.Add(new TextBlock
            {
                Text = fallbackExt,
                FontFamily = HaloDisplayFont,
                FontWeight = FontWeights.SemiBold,
                FontSize = 10.5 * s,
                Foreground = HaloFallbackExtBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2.0 * s, 0, 0),
            });
        }
        fallbackStack.Measure(new Size(dPhoto, double.PositiveInfinity));
        SetLeft(fallbackStack, 0);
        SetTop(fallbackStack, rPhoto * 0.62 - fallbackStack.DesiredSize.Height / 2);
        container.Children.Add(fallbackStack);

        // 3. Shell thumbnail image, UniformToFill centered inside the clipped circle.
        var thumbHost = new Grid { Width = dPhoto, Height = dPhoto };
        _haloThumbImage = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Source = _thumbnail,
            Opacity = _thumbnail != null ? 1 : 0,
        };
        RenderOptions.SetBitmapScalingMode(_haloThumbImage, BitmapScalingMode.HighQuality);
        thumbHost.Children.Add(_haloThumbImage);
        container.Children.Add(thumbHost);

        // 4. Lower-half black gradient: transparent at 45% height to 0.62 opacity at bottom.
        container.Children.Add(new Rectangle { Width = dPhoto, Height = dPhoto, Fill = HaloFadeBrush });

        // 5. Subtle red cancel overlay, visible only when hovering the centre.
        _haloCancelOverlay = new Rectangle { Width = dPhoto, Height = dPhoto, Fill = HaloCancelOverlayBrush, Opacity = 0 };
        container.Children.Add(_haloCancelOverlay);

        // 6. Line 1 (15.5 px semibold near cy+30) and Line 2 (11.5 px white@0.8 near cy+45); a notch above the mockup so they read at 260 DIPs, kept clear of the circular clip.
        double line1Size = 15.5 * s;
        double line2Size = 11.5 * s;
        double line1Width = 98.0 * s;
        double line2Width = 82.0 * s;

        _haloLine1 = new TextBlock
        {
            FontFamily = HaloDisplayFont,
            FontWeight = FontWeights.SemiBold,
            FontSize = line1Size,
            Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Width = line1Width,
        };
        _haloLine2 = new TextBlock
        {
            FontFamily = HaloDisplayFont,
            FontWeight = FontWeights.Normal,
            FontSize = line2Size,
            Foreground = HaloSubWhiteBrush,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Width = line2Width,
        };

        // Pre-compute resting and hovered centre strings once so hovering never allocates FormattedText.
        _haloIdleLine1 = _centerDetail != null ? FitMiddle(_centerLabel, _haloLine1, line1Width) : _centerLabel;
        _haloIdleLine2 = _centerDetail ?? "";
        _haloActiveLine2 = FormatHaloSubtitle(_centerLabel, _centerDetail, _haloLine2, line2Width);

        _haloLine1.Text = _haloIdleLine1;
        _haloLine2.Text = _haloIdleLine2;
        _haloLine2.Visibility = string.IsNullOrEmpty(_haloIdleLine2) ? Visibility.Collapsed : Visibility.Visible;

        SetLeft(_haloLine1, rPhoto - line1Width / 2);
        SetTop(_haloLine1, rPhoto + 27.0 * s - line1Size * 1.05);
        SetLeft(_haloLine2, rPhoto - line2Width / 2);
        SetTop(_haloLine2, rPhoto + 41.0 * s - line2Size * 1.05);
        container.Children.Add(_haloLine1);
        container.Children.Add(_haloLine2);

        _layer.Children.Add(container);

        // 7. Outer 2.5 px accent ring at r=64.
        _haloCenterRingBrush = new SolidColorBrush(_halo!.Accent);
        var centerRing = new Ellipse
        {
            Width = rRing * 2,
            Height = rRing * 2,
            Stroke = _haloCenterRingBrush,
            StrokeThickness = 2.5 * s,
        };
        SetLeft(centerRing, Mid - rRing);
        SetTop(centerRing, Mid - rRing);
        _layer.Children.Add(centerRing);
    }

    private (string Glyph, string Extension) HaloFallbackBadge()
    {
        if (_fileCount > 1)
        {
            string glyph = string.IsNullOrEmpty(_filePath) ? Glyphs.Combine : FallbackGlyphFor(_filePath);
            return (glyph, $"{_fileCount} FILES");
        }

        string? source = !string.IsNullOrWhiteSpace(_filePath) ? _filePath : _centerLabel;
        if (string.IsNullOrWhiteSpace(source) || _actions.Length == 0)
            return (Glyphs.Photo, "");

        string ext = System.IO.Path.GetExtension(source).TrimStart('.').ToUpperInvariant();
        if (ext.Length > 6)
            ext = ext[..6];
        return (FallbackGlyphFor(source), ext);
    }

    private static string FallbackGlyphFor(string path)
    {
        string ext = Formats.NormalizedExtension(path);
        return Formats.KindOf(path) switch
        {
            FileKind.Image => ext == "gif" ? Glyphs.Gif : Glyphs.Photo,
            FileKind.Video => Glyphs.Video,
            FileKind.Audio => Glyphs.Music,
            FileKind.Document => ext switch
            {
                "pdf" => Glyphs.Pdf,
                "html" => Glyphs.Web,
                _ => Glyphs.Document,
            },
            _ => Glyphs.Document,
        };
    }

    private static string FormatHaloSubtitle(string label, string? detail, TextBlock style, double width)
    {
        if (string.IsNullOrEmpty(detail))
            return "";
        string combined = $"{label}, {detail}";
        if (MeasureText(combined, style) <= width)
            return combined;
        string suffix = $", {detail}";
        double remaining = width - MeasureText(suffix, style);
        if (remaining <= 20)
            return detail;
        string fitted = FitMiddle(label, style, remaining);
        if (MeasureText(fitted + suffix, style) <= width)
            return fitted + suffix;
        // Very long extension or tiny wheel: keep the size readable by trimming just the filename end.
        for (int len = label.Length - 1; len >= 1; len--)
        {
            string candidate = label[..len] + "…" + suffix;
            if (MeasureText(candidate, style) <= width)
                return candidate;
        }
        return detail;
    }

    private static double MeasureText(string text, TextBlock style) => new FormattedText(
        text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(style.FontFamily, style.FontStyle, style.FontWeight, style.FontStretch),
        style.FontSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;

    private static double MeasureDisplayText(string text, double fontSize, FontWeight weight) => new FormattedText(
        text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(HaloDisplayFont, FontStyles.Normal, weight, FontStretches.Normal),
        fontSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;

    private void HighlightHalo(int target, bool on)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = HoverDuration(on);

        if (target == CenterIndex)
        {
            _haloCancelOverlay?.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, duration) { EasingFunction = ease });
            _haloCenterRingBrush?.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(on ? HaloCancelColor : _halo!.Accent, duration) { EasingFunction = ease });
            AnimationStarted?.Invoke(duration.TimeSpan);
            return;
        }

        if (target == MoreIndex || ButtonFor(target) is not { } button)
            return;

        button.Glow.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, duration) { EasingFunction = ease });
        button.Text.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(on ? Colors.White : _halo!.Ink, duration) { EasingFunction = ease });
        AnimationStarted?.Invoke(duration.TimeSpan);
    }

    private void UpdateHaloSharedState()
    {
        if (_style != WheelStyle.Halo || _halo == null)
            return;

        // 1. Centre text.
        if (_haloLine1 != null && _haloLine2 != null)
        {
            if (_hot == CenterIndex)
            {
                _haloLine1.Text = "Cancel";
                SetHaloLine2(_haloActiveLine2);
            }
            else if (_hot == MoreIndex)
            {
                _haloLine1.Text = "More";
                SetHaloLine2(_haloActiveLine2);
            }
            else if (_hot >= 0 && _hot < _actions.Length)
            {
                var action = _actions[_hot];
                _haloLine1.Text = action.Kind == WheelActionKind.Convert ? $"To {action.Label}" : action.Label;
                SetHaloLine2(_haloActiveLine2);
            }
            else
            {
                _haloLine1.Text = _haloIdleLine1;
                SetHaloLine2(_haloIdleLine2);
            }
        }

        // 2. Aim arc: glides between targets with HoverDuration; fades out when nothing (or centre) is hovered.
        if (_haloAimArc != null && _haloAimRotate != null)
        {
            var aimButton = (_hot == MoreIndex || (_hot >= 0 && _hot < _actions.Length)) ? ButtonFor(_hot) : null;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            if (aimButton != null)
            {
                var duration = HoverDuration(true);
                double targetAngle = aimButton.MidAngle;
                if (!_haloAimVisible)
                {
                    _haloAimRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                    _haloAimRotate.Angle = targetAngle;
                }
                else
                {
                    double current = _haloAimRotate.Angle;
                    double delta = ((targetAngle - current) % 360 + 540) % 360 - 180;
                    _haloAimRotate.BeginAnimation(RotateTransform.AngleProperty,
                        new DoubleAnimation(current, current + delta, duration) { EasingFunction = ease });
                }
                _haloAimArc.BeginAnimation(OpacityProperty, new DoubleAnimation(1, duration) { EasingFunction = ease });
                _haloAimVisible = true;
                AnimationStarted?.Invoke(duration.TimeSpan);
            }
            else if (_haloAimVisible)
            {
                var duration = HoverDuration(false);
                _haloAimArc.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration) { EasingFunction = ease });
                _haloAimVisible = false;
                AnimationStarted?.Invoke(duration.TimeSpan);
            }
        }

        // 3. Keyboard focus ring.
        UpdateHaloFocusRing();
    }

    private void SetHaloLine2(string text)
    {
        if (_haloLine2 == null)
            return;
        _haloLine2.Text = text;
        _haloLine2.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateHaloFocusRing()
    {
        if (_haloRingFocus == null || _haloArcFocus == null)
            return;

        _haloRingFocus.Visibility = Visibility.Collapsed;
        _haloArcFocus.Visibility = Visibility.Collapsed;

        if (!_keyboardFocus || _style != WheelStyle.Halo)
            return;

        if (ButtonFor(_hot) is not { FocusGeometry: not null } button)
            return;

        var ring = button.InArc ? _haloArcFocus : _haloRingFocus;
        ring.Data = button.FocusGeometry;
        ring.Visibility = Visibility.Visible;
    }

    private static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }

    // Button and centre surfaces are opaque, independent of desktop colour and wheel opacity.
    // Keep the text colour fixed and tint the surfaces within the same luminance range, so
    // contrast holds in the middle of hover and cancel transitions as well as at either end.
    internal sealed record DesignColors(
        Color BackdropTop, Color BackdropBottom, double ShadowOpacity,
        Color Tile, Color Tool, Color Selected, Color More,
        Color Text, Color DetailText, Color Hub, Color Cancel, Color Edge, Color FocusEdge)
    {
        internal static DesignColors Create(bool dark, Color accent)
        {
            var tile = dark ? Rgb(0x303444) : Rgb(0xEFF0F9);
            var text = dark ? Colors.White : Rgb(0x171C26);
            return new DesignColors(
                dark ? Rgb(0x27273A) : Rgb(0xECECFA),
                dark ? Rgb(0x10121E) : Rgb(0xCACDDF),
                dark ? 0.45 : 0.24,
                tile, Mix(tile, accent, dark ? 0.14 : 0.08),
                Mix(dark ? Rgb(0x131422) : Colors.White, accent, 0.40),
                dark ? Rgb(0x47475E) : Rgb(0xD3D4EA),
                text, dark ? Rgb(0xCFD6E3) : Rgb(0x45526B),
                dark ? Rgb(0x171A25) : Colors.White,
                dark ? Rgb(0x632C3B) : Rgb(0xFFDADB),
                dark ? Rgb(0x535B6A) : Rgb(0xB9C2D0),
                Mix(text, accent, dark ? 0.52 : 0.42));
        }
    }

    /// <summary>Colours for the Halo wheel style, matching concepts.html and guaranteeing >= 4.5:1 white-on-pill contrast.</summary>
    internal sealed record HaloColors(
        bool Dark, Color Disc, Color Rim, Color Ring, Color Ink, Color Sub,
        Color Accent, Color StrongAccent, Color FallbackTop, Color FallbackBottom,
        Color FocusRing, double ShadowOpacity)
    {
        internal static HaloColors Create(bool dark, Color accent, double opacity = 0.82)
        {
            double scale = Math.Clamp(opacity / 0.82, 0.35, 1.22);
            double discAlpha = Math.Clamp((dark ? 0.80 : 0.74) * scale, 0.28, 0.98);
            double shadowOp = Math.Clamp((dark ? 0.50 : 0.18) * Math.Min(1.0, scale), 0.06, 0.75);
            return new HaloColors(
                dark,
                dark ? Color.FromArgb((byte)Math.Round(discAlpha * 255), 30, 32, 40)
                     : Color.FromArgb((byte)Math.Round(discAlpha * 255), 255, 255, 255),
                dark ? Color.FromArgb(0x1A, 255, 255, 255) : Color.FromArgb(0xF2, 255, 255, 255),
                dark ? Color.FromArgb(0x29, 255, 255, 255) : Color.FromArgb(0x24, 30, 34, 50),
                dark ? Rgb(0xEEF0F5) : Rgb(0x1B1E26),
                dark ? Rgb(0xA2A8B6) : Rgb(0x646A7A),
                accent,
                StrongAccentFor(accent),
                dark ? Rgb(0x2E3240) : Rgb(0x5A6173),
                dark ? Rgb(0x20232E) : Rgb(0x3C4252),
                dark ? Colors.White : Rgb(0x1B1E26),
                shadowOp);
        }

        /// <summary>
        /// Derives a rich darker shade of <paramref name="accent"/> that keeps white text at >= 4.5:1 WCAG AA.
        /// Uses #7C3AED for Circularity's default violet (#8B5CF6), matching the Halo design mockup.
        /// </summary>
        internal static Color StrongAccentFor(Color accent)
        {
            if (accent.R == HaloDefaultAccent.R && accent.G == HaloDefaultAccent.G && accent.B == HaloDefaultAccent.B)
                return HaloDefaultStrongAccent;

            RgbToHsl(accent, out double h, out double s, out double l);
            double strongS = s > 0.05 ? Math.Min(1.0, s * 1.06) : s;
            double strongL = Math.Min(l, l * 0.92);
            var candidate = HslToRgb(h, strongS, strongL);
            if (ContrastRatio(Colors.White, candidate) >= 4.65)
                return candidate;

            // Binary-search lightness downward to the brightest shade that meets >= 4.65:1 with white.
            double lo = 0.0, hi = strongL;
            for (int i = 0; i < 18; i++)
            {
                double mid = (lo + hi) * 0.5;
                if (ContrastRatio(Colors.White, HslToRgb(h, strongS, mid)) >= 4.65)
                    lo = mid;
                else
                    hi = mid;
            }
            return HslToRgb(h, strongS, lo);
        }

        internal static double ContrastRatio(Color a, Color b)
        {
            static double Linear(byte c)
            {
                double v = c / 255.0;
                return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            static double Lum(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
            double la = Lum(a), lb = Lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        private static void RgbToHsl(Color c, out double h, out double s, out double l)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            l = (max + min) * 0.5;
            double d = max - min;
            if (d < 1e-6)
            {
                h = 0;
                s = 0;
                return;
            }
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6.0;
        }

        private static Color HslToRgb(double h, double s, double l)
        {
            if (s < 1e-6)
            {
                byte v = (byte)Math.Round(Math.Clamp(l, 0, 1) * 255);
                return Color.FromRgb(v, v, v);
            }
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
            double p = 2 * l - q;
            static double HueToRgb(double p, double q, double t)
            {
                if (t < 0) t += 1;
                if (t > 1) t -= 1;
                if (t < 1.0 / 6) return p + (q - p) * 6 * t;
                if (t < 0.5) return q;
                if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
                return p;
            }
            return Color.FromRgb(
                (byte)Math.Round(Math.Clamp(HueToRgb(p, q, h + 1.0 / 3), 0, 1) * 255),
                (byte)Math.Round(Math.Clamp(HueToRgb(p, q, h), 0, 1) * 255),
                (byte)Math.Round(Math.Clamp(HueToRgb(p, q, h - 1.0 / 3), 0, 1) * 255));
        }
    }

    private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Color Mix(Color ground, Color tint, double amount) => Color.FromRgb(
        (byte)Math.Round(ground.R + (tint.R - ground.R) * amount),
        (byte)Math.Round(ground.G + (tint.G - ground.G) * amount),
        (byte)Math.Round(ground.B + (tint.B - ground.B) * amount));
}
