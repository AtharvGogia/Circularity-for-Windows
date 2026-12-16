using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Circularity;
using Circularity.Engine;

namespace EngineSmokeTest;

internal static class DesignPreviews
{
    private const int Width = 424, Height = 420;
    private static readonly WheelStyle[] Styles = Enum.GetValues<WheelStyle>();
    private static readonly string[] States = { "idle", "hover", "more" };
    private static readonly (string Kind, string File, string Detail, string Target)[] Files =
    {
        ("image", "Coastline_2026.jpg", "3.4 MB", "pdf"),
        ("video", "Weekend_at_the_coast.mkv", "28 MB", "webm"),
    };

    public static int Render(string folder)
    {
        int exitCode = 1;
        var thread = new Thread(() =>
        {
            try
            {
                RenderOnSta(Path.GetFullPath(folder));
                exitCode = 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static void RenderOnSta(string folder)
    {
        Directory.CreateDirectory(folder);
        CheckContrast();
        CheckTargets();

        var samplePhoto = CreateSampleThumbnail();

        var host = new Window
        {
            Width = Width,
            Height = Height,
            Left = -20000,
            Top = -20000,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
            ShowInTaskbar = false,
        };
        host.Show();
        try
        {
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                string name = FileName(theme);
                string themeFolder = Path.Combine(folder, name);
                Directory.CreateDirectory(themeFolder);
                var image = CrowdedImage(theme);
                var photoActions = Actions("photo.jpg", new Settings { Theme = theme });
                var pdfActions = Actions("Quarterly_Report.pdf", new Settings { Theme = theme });

                foreach (var style in Styles)
                {
                    var settings = new Settings { Theme = theme, WheelStyle = style };
                    var view = new WheelView();
                    foreach (var sample in Files)
                    {
                        var actions = sample.Kind == "image" ? image : Actions(sample.File, settings);
                        var thumb = style == WheelStyle.Halo && sample.Kind == "image" ? samplePhoto : null;
                        foreach (var state in States)
                            RenderFrame(host, view, settings, actions, sample.File, sample.Detail, sample.File, 1,
                                sample.Target, state, thumb,
                                Path.Combine(themeFolder, $"{FileName(style)}-{sample.Kind}-{state}.png"));
                    }
                }

                // Halo-specific showcase frames matching concepts-v2.png + no-thumbnail + several files.
                var haloSettings = new Settings { Theme = theme, WheelStyle = WheelStyle.Halo };
                var haloView = new WheelView();
                RenderFrame(host, haloView, haloSettings, photoActions, "photo.jpg", "3.4 MB", "photo.jpg", 1,
                    "png", "hover", samplePhoto, Path.Combine(themeFolder, "halo-photo-png.png"));
                RenderFrame(host, haloView, haloSettings, photoActions, "photo.jpg", "3.4 MB", "photo.jpg", 1,
                    "compress", "hover", samplePhoto, Path.Combine(themeFolder, "halo-photo-compress.png"));
                RenderFrame(host, haloView, haloSettings, photoActions, "photo.jpg", "3.4 MB", "photo.jpg", 1,
                    "heic", "more-target", samplePhoto, Path.Combine(themeFolder, "halo-photo-more.png"));
                RenderFrame(host, haloView, haloSettings, pdfActions, "Quarterly_Report.pdf", "1.8 MB", "Quarterly_Report.pdf", 1,
                    "png", "hover", null, Path.Combine(themeFolder, "halo-no-thumbnail.png"));
                RenderFrame(host, haloView, haloSettings, photoActions, "3 files", "12 MB", "photo.jpg", 3,
                    "pdf", "hover", samplePhoto, Path.Combine(themeFolder, "halo-multi-file.png"));

                RenderSheet(themeFolder, Path.Combine(folder, $"contact-sheet-{name}.png"), theme);
            }
        }
        finally
        {
            host.Close();
        }
        Console.WriteLine($"Wheel designs written to {folder}");
    }

    private static void RenderFrame(Window host, WheelView view, Settings settings, WheelAction[] actions,
        string centerLabel, string centerDetail, string? filePath, int fileCount,
        string target, string state, BitmapSource? thumbnail, string path)
    {
        host.Content = null;
        if (view.Parent is Canvas previous)
            previous.Children.Remove(view);
        view.ApplySettings(settings);
        view.SetActions(actions, centerLabel, centerDetail, filePath, fileCount);
        view.SetThumbnail(thumbnail, animate: false);
        view.SetHot(-1);
        view.Collapse();
        if (state == "hover")
            view.SetHot(TargetIndex(view, target));
        else if (state == "more")
        {
            view.SetHot(WheelView.MoreIndex);
            if (view.ArcOrder.Count > 0)
                view.SetHot(view.ArcOrder[^1]);
        }
        else if (state == "more-target")
        {
            view.SetHot(WheelView.MoreIndex);
            int idx = TargetIndex(view, target);
            view.SetHot(idx >= 0 ? idx : view.ArcOrder[^1]);
        }

        var surface = new Canvas
        {
            Width = Width,
            Height = Height,
            ClipToBounds = true,
            Background = settings.Theme == AppTheme.Dark
                ? new LinearGradientBrush(Rgb(0x2D3F57), Rgb(0x161E2C), 34)
                : new LinearGradientBrush(Rgb(0xE1EAF9), Rgb(0xB8CDE8), 34),
            Children = { view },
        };
        Canvas.SetLeft(view, (Width - view.Extent) / 2);
        Canvas.SetTop(view, 152 - view.Extent / 2);
        host.Content = surface;
        Previews.Settle(285);
        Previews.Save(surface, path);
    }

    private static int TargetIndex(WheelView view, string idOrTarget)
    {
        int byTarget = view.IndexOfTarget(idOrTarget);
        if (byTarget >= 0)
            return byTarget;
        for (int i = 0; i < view.Actions.Count; i++)
        {
            if (string.Equals(view.Actions[i].Id, idOrTarget, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>Generates a sunset-over-mountains bitmap matching concepts.html's sample photo.</summary>
    internal static BitmapSource CreateSampleThumbnail(int size = 240)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var sky = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop(Rgb(0xFFB37A), 0),
                    new GradientStop(Rgb(0xF27A8A), 0.55),
                    new GradientStop(Rgb(0x6B4FA8), 1),
                },
            };
            dc.DrawRectangle(sky, null, new Rect(0, 0, size, size));

            double cx = size / 2.0, cy = size / 2.0, r = size / 2.0;
            dc.DrawEllipse(new SolidColorBrush(Rgb(0xFFE2B0)), null, new Point(cx + r * 0.25, cy - r * 0.05), r * 0.2, r * 0.2);

            var farMountains = new PathFigure { StartPoint = new Point(0, cy + r * 0.45), IsClosed = true };
            farMountains.Segments.Add(new LineSegment(new Point(cx - r * 0.35, cy - r * 0.10), true));
            farMountains.Segments.Add(new LineSegment(new Point(cx + r * 0.05, cy + r * 0.30), true));
            farMountains.Segments.Add(new LineSegment(new Point(cx + r * 0.45, cy + r * 0.02), true));
            farMountains.Segments.Add(new LineSegment(new Point(size, cy + r * 0.40), true));
            farMountains.Segments.Add(new LineSegment(new Point(size, size), true));
            farMountains.Segments.Add(new LineSegment(new Point(0, size), true));
            dc.DrawGeometry(new SolidColorBrush(Rgb(0x3B2A6B)), null, new PathGeometry(new[] { farMountains }));

            var nearMountains = new PathFigure { StartPoint = new Point(0, cy + r * 0.70), IsClosed = true };
            nearMountains.Segments.Add(new LineSegment(new Point(cx - r * 0.20, cy + r * 0.35), true));
            nearMountains.Segments.Add(new LineSegment(new Point(cx + r * 0.60, cy + r * 0.62), true));
            nearMountains.Segments.Add(new LineSegment(new Point(size, cy + r * 0.50), true));
            nearMountains.Segments.Add(new LineSegment(new Point(size, size), true));
            nearMountains.Segments.Add(new LineSegment(new Point(0, size), true));
            dc.DrawGeometry(new SolidColorBrush(Rgb(0x241A48)), null, new PathGeometry(new[] { nearMountains }));
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static void RenderSheet(string themeFolder, string path, AppTheme theme)
    {
        bool dark = theme == AppTheme.Dark;
        var sheet = new StackPanel { Margin = new Thickness(18) };
        var ink = new SolidColorBrush(dark ? Rgb(0xF3F6FC) : Rgb(0x161D2A));
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var style in Styles)
        {
            heading.Children.Add(new TextBlock
            {
                Text = style.ToString(),
                Width = Width,
                Margin = new Thickness(5, 0, 5, 0),
                TextAlignment = TextAlignment.Center,
                FontSize = 21,
                FontWeight = FontWeights.SemiBold,
                Foreground = ink,
            });
        }
        sheet.Children.Add(heading);

        foreach (var (kind, state, label) in new[]
        {
            ("image", "idle", "Image · Idle"),
            ("image", "hover", "Image · Hover"),
            ("video", "hover", "Video · Hover (no thumbnail)"),
            ("image", "more", "Image · More open, second row hovered"),
        })
        {
            sheet.Children.Add(new TextBlock
            {
                Text = label,
                Margin = new Thickness(5, 15, 0, 6),
                FontSize = 14,
                Foreground = ink,
            });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var style in Styles)
            {
                var frame = BitmapFrame.Create(new Uri(Path.Combine(themeFolder, $"{FileName(style)}-{kind}-{state}.png")));
                BitmapSource source = state == "more" ? frame : new CroppedBitmap(frame, new Int32Rect(0, 0, Width, 308));
                row.Children.Add(new Image { Source = source, Margin = new Thickness(5, 0, 5, 0) });
            }
            sheet.Children.Add(row);
        }

        // Extra Halo showcase row: photo over Compress, no-thumbnail PDF, and several files.
        sheet.Children.Add(new TextBlock
        {
            Text = "Halo · Photo (PNG / Compress / More) & fallback / multi-file",
            Margin = new Thickness(5, 18, 0, 6),
            FontSize = 14,
            Foreground = ink,
        });
        var haloRow1 = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (string file in new[] { "halo-photo-png.png", "halo-photo-compress.png", "halo-photo-more.png" })
        {
            var frame = BitmapFrame.Create(new Uri(Path.Combine(themeFolder, file)));
            BitmapSource source = file == "halo-photo-more.png" ? frame : new CroppedBitmap(frame, new Int32Rect(0, 0, Width, 308));
            haloRow1.Children.Add(new Image { Source = source, Margin = new Thickness(5, 0, 5, 0) });
        }
        sheet.Children.Add(haloRow1);

        var haloRow2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        foreach (string file in new[] { "halo-no-thumbnail.png", "halo-multi-file.png" })
        {
            var frame = BitmapFrame.Create(new Uri(Path.Combine(themeFolder, file)));
            haloRow2.Children.Add(new Image { Source = new CroppedBitmap(frame, new Int32Rect(0, 0, Width, 308)), Margin = new Thickness(5, 0, 5, 0) });
        }
        sheet.Children.Add(haloRow2);

        Previews.Save(new Border
        {
            Background = new SolidColorBrush(dark ? Rgb(0x121721) : Rgb(0xF5F7FC)),
            Child = sheet,
        }, path);
    }

    private static WheelAction[] CrowdedImage(AppTheme theme)
    {
        var settings = new Settings { Theme = theme, ButtonLayouts = { ["Image"] = new ButtonLayout() } };
        foreach (var (name, width) in new[] { ("Social 1080", 1080), ("Thumbnail", 320), ("Banner", 1200),
                     ("Portrait", 800), ("Email", 640), ("Web 720", 720) })
            settings.Presets.Add(new Preset(name, name, Resize: new ResizeSpec(ResizeKind.Fit, width, width)));
        return Actions(Files[0].File, settings);
    }

    private static WheelAction[] Actions(string file, Settings settings) =>
        Formats.ActionsFor(new[] { file }, (_, _) => true, settings).Actions;

    private static void CheckTargets()
    {
        var actions = CrowdedImage(AppTheme.Dark);
        if (actions.Length < WheelView.MaxRingButtons + WheelView.MaxArcButtons)
            throw new InvalidOperationException("The image sample must fill both More rows.");

        foreach (var style in Styles)
        {
            var view = new WheelView();
            foreach (int size in new[] { Settings.MinWheelSize, 260, Settings.MaxWheelSize })
            {
                view.ApplySettings(new Settings { WheelStyle = style, WheelSize = size, Opacity = 0.4 });
                foreach (bool above in new[] { false, true })
                {
                    view.ArcAbove = above;
                    for (int count = 1; count <= actions.Length; count++)
                    {
                        view.SetActions(actions[..count], Files[0].File, Files[0].Detail, Files[0].File, 1);
                        CheckPoint(WheelView.CenterIndex, new Point(view.Extent / 2, view.Extent / 2));
                        foreach (int target in view.RingOrder)
                            CheckPoint(target, view.PointFor(target)!.Value);
                        if (view.ArcOrder.Count == 0)
                            continue;
                        view.SetHot(WheelView.MoreIndex);
                        if (!view.IsExpanded)
                            throw new InvalidOperationException($"More did not open for {style}.");
                        foreach (int target in view.ArcOrder)
                            CheckPoint(target, view.PointFor(target)!.Value);
                    }
                }
            }

            void CheckPoint(int target, Point point)
            {
                int actual = view.HitTest(point);
                if (actual != target)
                    throw new InvalidOperationException($"{style}: expected target {target} at {point}, got {actual}.");
            }
        }
        Console.WriteLine("Hit targets checked at 200, 260 and 360 DIPs for 1–17 actions and both More orientations.");
    }

    private static void CheckContrast()
    {
        var samples = new (string Name, Color Ink)[]
        {
            ("violet", Rgb(0x8B5CF6)), ("orange", Rgb(0xFF8A1E)),
            ("teal", Rgb(0x00BFA5)), ("pale yellow", Rgb(0xFFF8CE)),
        };

        // Facet contrast across all accents.
        foreach (bool dark in new[] { false, true })
        {
            double CheckFacet(Color accent)
            {
                var colors = WheelView.DesignColors.Create(dark, accent);
                var tile = Envelope(dark, colors.Tile, colors.Tool, colors.Selected, colors.More);
                var hub = Envelope(dark, colors.Hub, colors.Cancel);
                return Math.Min(Contrast(colors.Text, tile),
                    Math.Min(Contrast(colors.Text, hub), Contrast(colors.DetailText, hub)));
            }

            var ratios = samples.Select(s => $"{s.Name} {CheckFacet(s.Ink):F2}:1");
            double worst = CheckFacet(dark ? Colors.White : Colors.Black);
            if (worst < 4.5 || samples.Any(s => CheckFacet(s.Ink) < 4.5))
                throw new InvalidOperationException("Facet text failed WCAG AA contrast.");
            Console.WriteLine($"Facet {(dark ? "dark" : "light")}: {string.Join(", ", ratios)} (all accents >= {worst:F2}:1).");
        }

        // Halo strong-accent pill contrast (white text on StrongAccent >= 4.5:1) and fallback surface contrast.
        foreach (bool dark in new[] { false, true })
        {
            double CheckHalo(Color accent)
            {
                var colors = WheelView.HaloColors.Create(dark, accent);
                double pill = Contrast(Colors.White, colors.StrongAccent);
                double fallback = Math.Min(Contrast(Colors.White, colors.FallbackTop), Contrast(Colors.White, colors.FallbackBottom));
                return Math.Min(pill, fallback);
            }

            var ratios = samples.Select(s => $"{s.Name} {CheckHalo(s.Ink):F2}:1");
            double worst = Math.Min(CheckHalo(Colors.White), CheckHalo(Colors.Black));
            if (worst < 4.5 || samples.Any(s => CheckHalo(s.Ink) < 4.5))
                throw new InvalidOperationException("Halo text failed WCAG AA contrast.");
            Console.WriteLine($"Halo {(dark ? "dark" : "light")}: {string.Join(", ", ratios)} (all accents >= {worst:F2}:1).");
        }
    }

    private static Color Envelope(bool darkTheme, params Color[] surfaces) => darkTheme
        ? Color.FromRgb(surfaces.Max(c => c.R), surfaces.Max(c => c.G), surfaces.Max(c => c.B))
        : Color.FromRgb(surfaces.Min(c => c.R), surfaces.Min(c => c.G), surfaces.Min(c => c.B));

    private static double Contrast(Color foreground, Color background)
    {
        static double Linear(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        double a = Luminance(foreground), b = Luminance(background);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static string FileName<T>(T value) where T : Enum => value.ToString().ToLowerInvariant();
    private static Color Rgb(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
