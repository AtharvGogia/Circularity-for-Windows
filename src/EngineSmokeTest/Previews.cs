using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Circularity;
using Circularity.Engine;

namespace EngineSmokeTest;

/// <summary>Renders the wheel and the settings window to PNGs, to check the look without a mouse.</summary>
internal static class Previews
{
    /// <summary>Release notes as written on GitHub (the shape of 0.4.1's), with a bit of everything Markdown can do.</summary>
    private const string SampleReleaseNotes = """
        ## Circularity 0.5.0

        ### Save as HEIC and AVIF
        - **AVIF** works on every PC and keeps transparency.
        - **HEIC** where Windows has Microsoft's *HEVC extension*.

        ### Fixes
        1. Converting iPhone photos on PCs ~~without~~ lacking the HEVC extension.
        2. Compressing a video to a size, such as `25 MB`.

        > Crash reports are kept in `%LOCALAPPDATA%\Circularity\crashes`.

        ### Install
        Download **CircularitySetup-0.5.0.exe** below, or see the [release page](https://github.com/AtharvGogia/Circularity-for-Windows/releases).
        """;

    /// <summary>Settings with every image format shown (BMP and TIFF too) and four saved buttons.</summary>
    private static Settings Crowded() => new()
    {
        ButtonLayouts = { ["Image"] = new ButtonLayout() },
        Presets =
        {
            new Preset("p1", "Insta 1080", Resize: new ResizeSpec(ResizeKind.Fit, 1080, 1080)),
            new Preset("p2", "Email", Compress: new CompressSpec(Quality: 60), Kind: "Image"),
            new Preset("p3", "Thumb", Resize: new ResizeSpec(ResizeKind.Fit, 320, 320)),
            new Preset("p4", "Under 1 MB", Compress: new CompressSpec(Quality: 70), Kind: "Image"),
        },
    };

    public static int Render(string folder)
    {
        int exitCode = 1;
        var thread = new Thread(() =>
        {
            Directory.CreateDirectory(folder);
            var actions = Formats.ActionsFor(new[] { "photo.jpg" }, (_, _) => true).Actions;

            var variants = new (string Name, Settings Settings, bool Expanded, string SampleFile)[]
            {
                ("wheel-default", new Settings(), false, "photo.jpg"),
                ("wheel-more-open", new Settings(), true, "photo.jpg"),
                // Every image format turned on, plus four saved buttons: the arc's two rows.
                ("wheel-crowded", Crowded(), true, "photo.jpg"),
                ("wheel-crowded-above", Crowded(), true, "photo.jpg"),
                ("wheel-more-open-light", new Settings { Theme = AppTheme.Light }, true, "photo.jpg"),
                ("wheel-more-open-above", new Settings(), true, "photo.jpg"),
                ("wheel-small-blue-60pct", new Settings { WheelSize = 200, AccentColor = "#3B82F6", Opacity = 0.6 }, false, "photo.jpg"),
                ("wheel-large-green", new Settings { WheelSize = 360, AccentColor = "#22C55E" }, true, "photo.jpg"),
                ("wheel-light", new Settings { Theme = AppTheme.Light }, false, "photo.jpg"),
                ("wheel-light-blue-60pct", new Settings { Theme = AppTheme.Light, AccentColor = "#3B82F6", Opacity = 0.6 }, false, "photo.jpg"),
                ("wheel-pdf-more-open", new Settings(), true, "scan.pdf"),
                ("wheel-pdf-more-open-light", new Settings { Theme = AppTheme.Light }, true, "scan.pdf"),
            };
            WindowHelpers.SuppressForeground = true;
            foreach (var (name, settings, expanded, sampleFile) in variants)
            {
                var view = new WheelView();
                view.ApplySettings(settings);
                view.ArcAbove = name.EndsWith("-above");
                // A long name, to show it shortened in the middle.
                bool isPdf = sampleFile.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
                var wheelActions = isPdf
                    ? Formats.ActionsFor(new[] { sampleFile }, (_, _) => true, settings).Actions
                    : name.StartsWith("wheel-crowded")
                        ? Formats.ActionsFor(new[] { sampleFile }, (_, _) => true, settings).Actions
                        : actions;
                view.SetActions(wheelActions, isPdf ? "quarterly-scan.pdf" : "IMG_20250908_105605_Pro.jpg", isPdf ? "4.2 MB" : "3.4 MB");
                view.SetHot(expanded ? WheelView.MoreIndex : 1);
                if (expanded && view.ArcOrder.Count > 0)
                    view.SetHot(isPdf ? view.ArcOrder[0] : view.ArcOrder[^1]);

                // Windows 11-like desktop backdrop: default blue wallpaper
                var desktopBg = new Grid
                {
                    Width = 800,
                    Height = 500,
                };
                // Windows 11 default blue wallpaper (#004D8D) with subtle gradient
                desktopBg.Background = new LinearGradientBrush(
                    Color.FromRgb(0x00, 0x4D, 0x8D),
                    Color.FromRgb(0x00, 0x30, 0x60),
                    90);

                // A few desktop icons (top-left area) - simple text blocks
                var iconsPanel = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    Margin = new Thickness(20, 20, 0, 0),
                };
                foreach (var iconText in new[] { "📁  This PC", "📁  Documents", "🖼️  Photos", "📄  Recycle Bin" })
                {
                    var btn = new TextBlock
                    {
                        Text = iconText,
                        Foreground = new SolidColorBrush(Colors.White),
                        FontSize = 11,
                        FontFamily = new FontFamily("Segoe UI"),
                        Margin = new Thickness(0, 4, 0, 4),
                        Effect = new System.Windows.Media.Effects.DropShadowEffect
                        {
                            Color = Colors.Black,
                            BlurRadius = 4,
                            ShadowDepth = 1,
                            Opacity = 0.6
                        }
                    };
                    iconsPanel.Children.Add(btn);
                }
                desktopBg.Children.Add(iconsPanel);

                // Position the wheel near the center-bottom (where a drag might end up)
                // With the arc opening upwards, the wheel sits lower, just above the taskbar, so the arc
                // has the room above it that made it open that way.
                bool above = name.EndsWith("-above");
                var wheelContainer = new Grid
                {
                    Width = view.Extent,
                    Height = view.Extent,
                    VerticalAlignment = above ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = above ? new Thickness(0, 320 - view.Extent / 2, 0, 0) : new Thickness(0, 0, 0, 80), // Above taskbar area
                    Children = { view },
                };
                desktopBg.Children.Add(wheelContainer);

                // Taskbar at bottom - simple border
                var taskbar = new Border
                {
                    Height = 48,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x10, 0x10, 0x10)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                };
                desktopBg.Children.Add(taskbar);

                // Hosted in a real (offscreen) window and given a moment, so the hover and open
                // animations have finished by the time the snapshot is taken.
                var host = new Window
                {
                    Content = desktopBg,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    WindowStyle = WindowStyle.None,
                    Left = -20000,
                    Top = -20000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                host.Show();
                Settle(400);
                Save(desktopBg, System.IO.Path.Combine(folder, name + ".png"));
                host.Close();
            }

            var sample = new[] { System.IO.Path.Combine(System.IO.Path.GetTempPath(), "holiday.png") };
            File.WriteAllBytes(sample[0], new byte[2_400_000]); // Only its name and size are shown.
            string samplePdf = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "quarterly-report.pdf");
            WriteSamplePagesPdf(samplePdf, 12);
            var gradient = new DrawingVisual();
            using (var dc = gradient.RenderOpen())
                dc.DrawRectangle(new LinearGradientBrush(Colors.SkyBlue, Colors.DarkOrange, 30), null, new System.Windows.Rect(0, 0, 900, 600));
            var picture = new RenderTargetBitmap(900, 600, 96, 96, PixelFormats.Pbgra32);
            picture.Render(gradient);

            // A saved button, so the Buttons tab shows one with its delete button.
            Settings WithPreset(AppTheme theme) => new()
            {
                Theme = theme,
                Presets = { new Preset("p1", "1920×1080", Resize: new ResizeSpec(ResizeKind.Fit, 1920, 1080)) },
            };
            SettingsWindow OnTab(SettingsWindow window, TabItem tab)
            {
                window.Tabs.SelectedItem = tab;
                return window;
            }
            SettingsWindow GestureApps(AppTheme theme)
            {
                var settings = new Settings { Theme = theme };
                settings.GestureApps.Insert(0, new GestureApp("OneCommander", "One Commander"));
                var window = new SettingsWindow(settings, recentlyIgnoredApps: () => new[] { "dopus" });
                return OnTab(window, window.GeneralTab);
            }
            TutorialWindow Tutorial(AppTheme theme, int chapter)
            {
                var window = new TutorialWindow(new Settings { Theme = theme }, (_, _) => true);
                window.Chapters.SelectedIndex = chapter;
                return window;
            }

            var windows = new (string Name, Func<AppTheme, Window> Create)[]
            {
                ("settings", theme => new SettingsWindow(new Settings { Theme = theme })),
                ("settings-buttons", theme => { var w = new SettingsWindow(WithPreset(theme)); return OnTab(w, w.ButtonsTab); }),
                ("settings-general", theme => { var w = new SettingsWindow(new Settings { Theme = theme }); return OnTab(w, w.GeneralTab); }),
                ("settings-gesture-apps", GestureApps),
                ("settings-about", theme => { var w = new SettingsWindow(new Settings { Theme = theme }, null, new Circularity.Engine.FfmpegConverter()); return OnTab(w, w.AboutTab); }),
                ("settings-features", theme => { var w = new SettingsWindow(new Settings { Theme = theme, OutputFolder = @"D:\Converted", CopyToClipboardOnFinish = true }); return OnTab(w, w.FeaturesTab); }),
                ("settings-extras", theme =>
                {
                    var s = new Settings { Theme = theme, TextRecognitionLanguages = { "eng", "deu" } };
                    var w = new SettingsWindow(s);
                    w.ShowLibreOfficeState(new LibreOfficeInstallation(@"C:\Program Files\LibreOffice\program\soffice.exe", @"C:\Program Files\LibreOffice\program\soffice.com", "25.8.1"));
                    w.ShowTesseractState(
                        new TesseractInstallation(@"C:\Program Files\Tesseract-OCR\tesseract.exe", "5.5.3"),
                        new TesseractLanguages(new[] { "chi_sim", "deu", "eng", "fra", "hin" }, HasOsd: true));
                    return OnTab(w, w.FeaturesTab);
                }),
                ("settings-extras-missing", theme =>
                {
                    var w = new SettingsWindow(new Settings { Theme = theme });
                    w.ShowLibreOfficeState(null);
                    w.ShowTesseractState(null, null);
                    return OnTab(w, w.FeaturesTab);
                }),
                ("settings-help", theme => { var w = new SettingsWindow(new Settings { Theme = theme }); return OnTab(w, (TabItem)w.Tabs.Items[4]); }),
                ("usage", _ => new UsageWindow()),
                ("welcome", theme => new WelcomeWindow(new Settings { Theme = theme })),
                ("update", _ => { var w = new UpdateWindow(checkNow: false); w.ShowAvailable("0.5.0", SampleReleaseNotes); return w; }),
                ("tutorial", theme => Tutorial(theme, 0)),
                ("tutorial-dragging", theme => Tutorial(theme, 1)),
                ("tutorial-try", theme => Tutorial(theme, 3)),
                ("tutorial-click-mode", theme => Tutorial(theme, 4)),
                ("tutorial-after", theme => Tutorial(theme, 10)),
                ("resize", _ => new ResizeDialog(sample, (4032, 3024))),
                ("compress", _ => new CompressDialog(sample)),
                ("compress-video", _ => new VideoCompressDialog(sample, new MediaInfo(TimeSpan.FromSeconds(151), 1920, 1080, 30, 12_000_000, true))),
                ("compress-pdf", _ => new PdfCompressDialog(sample)),
                ("protect", _ => new ProtectDialog(new[] { System.IO.Path.Combine(System.IO.Path.GetTempPath(), "report.docx") })),
                ("unlock", _ => new UnlockDialog(new[] { System.IO.Path.Combine(System.IO.Path.GetTempPath(), "contract.pdf") })),
                ("pages", _ =>
                {
                    var w = new PagesWindow(samplePdf);
                    w.SelectIndices(2);
                    w.RotateSelected(+90);
                    w.SelectIndices(1, 2);
                    return w;
                }),
                ("trim", _ => new TrimDialog("holiday.mp4", TimeSpan.FromSeconds(151.4), null,
                    _ => System.Threading.Tasks.Task.FromResult<System.Windows.Media.ImageSource?>(picture))),
                ("crop", _ => new CropWindow(picture, "holiday.png", 1, 2)),
            };
            foreach (var theme in new[] { AppTheme.Dark, AppTheme.Light })
            {
                foreach (var (name, create) in windows)
                {
                    var window = create(theme);
                    Theme.ApplyTo(window, theme);
                    window.Left = -10000;
                    window.Top = -10000;
                    window.ShowActivated = false;
                    window.ShowInTaskbar = false;
                    window.Show();
                    window.UpdateLayout();
                    if (name == "settings-gesture-apps" && window is SettingsWindow settingsWindow)
                    {
                        double headingTop = settingsWindow.GestureAppsHeading.TranslatePoint(new Point(), settingsWindow.GeneralScroll).Y;
                        settingsWindow.GeneralScroll.ScrollToVerticalOffset(headingTop - 8);
                        settingsWindow.UpdateLayout();
                    }
                    if ((name == "settings-extras" || name == "settings-extras-missing") && window is SettingsWindow extrasWindow)
                    {
                        double headingTop = extrasWindow.ExtrasHeading.TranslatePoint(new Point(), extrasWindow.FeaturesScroll).Y;
                        extrasWindow.FeaturesScroll.ScrollToVerticalOffset(headingTop - 8);
                        extrasWindow.UpdateLayout();
                    }
                    // The About tab fills in once it has looked around the PC.
                    if (name == "settings-about")
                        Settle(2500);
                    if (name == "trim" || name.StartsWith("tutorial") || name == "welcome")
                        Settle(600); // Cut-point previews load, and wheels finish their opening animation.
                    if (window is PagesWindow pagesWindow)
                        WaitForPagesThumbnails(pagesWindow);
                    // The window's own backdrop (Mica) isn't part of its content, so paint a plain one behind it.
                    var backdrop = theme == AppTheme.Dark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3);
                    Save((FrameworkElement)window.Content, System.IO.Path.Combine(folder, $"{name}-{theme.ToString().ToLowerInvariant()}.png"),
                        new SolidColorBrush(backdrop));
                    window.Close();
                }
            }
            File.Delete(sample[0]);
            File.Delete(samplePdf);

            // The app icon at every size it's used, both versions, on light and dark, in a few accent colours.
            var sheet = new StackPanel();
            foreach (var (back, darkDisc) in new[] { (0xFFF3F3F3u, true), (0xFFF3F3F3u, false), (0xFF202020u, false), (0xFF202020u, true) })
            {
                foreach (var accent in new[] { "#8B5CF6", "#3B82F6", "#22C55E" })
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Background = new SolidColorBrush(Color.FromArgb((byte)(back >> 24), (byte)(back >> 16), (byte)(back >> 8), (byte)back)) };
                    foreach (int size in new[] { 256, 64, 48, 40, 32, 24, 20, 16 })
                    {
                        var colour = (Color)ColorConverter.ConvertFromString(accent);
                        row.Children.Add(new Image { Source = AppIcon.Draw(colour, darkDisc, size), Width = size, Height = size, Margin = new Thickness(12), VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true });
                    }
                    sheet.Children.Add(row);
                }
            }
            RenderOptions.SetBitmapScalingMode(sheet, BitmapScalingMode.NearestNeighbor);
            Save(sheet, System.IO.Path.Combine(folder, "app-icon.png"));

            exitCode = 0;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Console.WriteLine(exitCode == 0 ? $"Previews written to {folder}" : "Rendering failed.");
        return exitCode;
    }

    /// <summary>Lets WPF's animation clock run for a while, pumping messages as a real app would.</summary>
    internal static void Settle(int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, () => frame.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static void WaitForPagesThumbnails(PagesWindow window)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!window.AreVisibleThumbnailsLoaded && DateTime.UtcNow < deadline)
            Settle(40);
        // Let any final Render-priority bitmap updates flush to the visual tree.
        Settle(120);
    }

    /// <summary>Builds a multi-page PDF with distinct banners, charts and a landscape sheet for UI previews.</summary>
    private static void WriteSamplePagesPdf(string path, int count)
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var bold = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.HelveticaBold);
        var regular = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var titles = new[]
        {
            "Overview", "Revenue", "Regional Mix", "Timeline", "Forecast", "Expenses",
            "Headcount", "Retention", "Roadmap", "Milestones", "Risks", "Appendix",
        };
        var accents = new (byte R, byte G, byte B)[]
        {
            (0x4F, 0x46, 0xE5), (0x0E, 0xA5, 0xE9), (0x10, 0xB9, 0x81), (0xF5, 0x9E, 0x0B),
            (0xEC, 0x48, 0x99), (0x8B, 0x5C, 0xF6), (0x06, 0xB6, 0xD4), (0xEF, 0x44, 0x44),
            (0x14, 0xB8, 0xA6), (0x3B, 0x82, 0xF6), (0xD9, 0x77, 0x06), (0x64, 0x74, 0x8B),
        };

        for (int i = 0; i < count; i++)
        {
            bool landscape = i == 3;
            double w = landscape ? 792 : 595;
            double h = landscape ? 612 : 842;
            var page = builder.AddPage(w, h);
            var (r, g, b) = accents[i % accents.Length];

            // Coloured top banner so every page looks visually distinct at thumbnail size.
            page.SetTextAndFillColor(r, g, b);
            page.DrawRectangle(new UglyToad.PdfPig.Core.PdfPoint(0, h - 130), w, 130, 0, fill: true);

            page.SetTextAndFillColor(255, 255, 255);
            page.AddText($"0{i + 1}".PadLeft(2)[^2..], 42, new UglyToad.PdfPig.Core.PdfPoint(44, h - 78), bold);
            page.AddText(titles[i % titles.Length], 28, new UglyToad.PdfPig.Core.PdfPoint(116, h - 74), bold);

            // Simple body content blocks / mini bar chart.
            page.SetTextAndFillColor(36, 40, 48);
            page.AddText("Q4 Summary Notes", 20, new UglyToad.PdfPig.Core.PdfPoint(44, h - 184), bold);
            for (int line = 0; line < 4; line++)
            {
                double lineW = w - 88 - ((i * 37 + line * 53) % 160);
                page.SetTextAndFillColor(200, 206, 214);
                page.DrawRectangle(new UglyToad.PdfPig.Core.PdfPoint(44, h - 228 - line * 30), lineW, 14, 0, fill: true);
            }

            // Distinct bar chart heights per page.
            double chartY = 120;
            for (int bar = 0; bar < 5; bar++)
            {
                double barH = 70 + ((i * 41 + bar * 59) % 210);
                double barW = (w - 140) / 5.0 - 16;
                page.SetTextAndFillColor(r, g, b);
                page.DrawRectangle(new UglyToad.PdfPig.Core.PdfPoint(54 + bar * (barW + 22), chartY), barW, barH, 0, fill: true);
            }

            page.SetTextAndFillColor(120, 126, 136);
            page.AddText($"Page {i + 1} of {count}", 14, new UglyToad.PdfPig.Core.PdfPoint(44, 48), regular);
        }

        File.WriteAllBytes(path, builder.Build());
    }

    internal static void Save(FrameworkElement element, string path, Brush? background = null)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();

        int width = (int)Math.Ceiling(element.ActualWidth), height = (int)Math.Ceiling(element.ActualHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (background != null)
                dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, width, height));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
