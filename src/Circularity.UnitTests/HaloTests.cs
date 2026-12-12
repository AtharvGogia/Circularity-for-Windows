using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;

namespace Circularity.UnitTests;

public class HaloTests
{
    [Fact]
    public void StrongAccent_DefaultViolet_IsExactMockupShade()
    {
        var strong = WheelView.HaloColors.StrongAccentFor(Color.FromRgb(0x8B, 0x5C, 0xF6));
        Assert.Equal(Color.FromRgb(0x7C, 0x3A, 0xED), strong);
    }

    [Theory]
    [InlineData("#8B5CF6")]
    [InlineData("#FF8A1E")]
    [InlineData("#00BFA5")]
    [InlineData("#22C55E")]
    [InlineData("#EAB308")]
    [InlineData("#FFF8CE")]
    [InlineData("#FFFFFF")]
    [InlineData("#000000")]
    [InlineData("#94A3B8")]
    public void StrongAccent_MeetsWcagAaWithWhiteText(string hex)
    {
        var accent = (Color)ColorConverter.ConvertFromString(hex);
        var strong = WheelView.HaloColors.StrongAccentFor(accent);
        double ratio = WheelView.HaloColors.ContrastRatio(Colors.White, strong);
        Assert.True(ratio >= 4.5, $"Expected >= 4.5:1 for {hex} -> {strong}, got {ratio:F2}:1.");
    }

    [Fact]
    public async Task ShellThumbnail_LoadsFrozenBitmap_CachesByWriteTime_AndHandlesFailures()
    {
        string dir = Path.Combine(Path.GetTempPath(), "CircularityThumbTest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string missing = Path.Combine(dir, "missing.png");
            Assert.Null(await ShellThumbnail.LoadAsync(missing, 128, CancellationToken.None));
            Assert.False(ShellThumbnail.TryGetCached(missing, 128, out _));

            string png = Path.Combine(dir, "sample.png");
            WriteTestPng(png, 160, 120);

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Null(await ShellThumbnail.LoadAsync(png, 128, cancelled.Token));

            var thumb = await ShellThumbnail.LoadAsync(png, 128, CancellationToken.None);
            Assert.NotNull(thumb);
            Assert.True(thumb!.IsFrozen);
            Assert.True(thumb.PixelWidth > 0 && thumb.PixelHeight > 0);
            Assert.True(ShellThumbnail.TryGetCached(png, 128, out var cached));
            Assert.Same(thumb, cached);

            // Changing the file's last-write time invalidates the cache key.
            File.SetLastWriteTimeUtc(png, File.GetLastWriteTimeUtc(png).AddSeconds(5));
            Assert.False(ShellThumbnail.TryGetCached(png, 128, out _));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void WheelView_SwitchesStyleLive_ThroughApplySettings()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var view = new WheelView();
                var actions = Formats.ActionsFor(new[] { "photo.jpg" }, (_, _) => true).Actions;
                view.SetActions(actions, "photo.jpg", "3.4 MB", "photo.jpg", 1);

                foreach (var style in new[] { WheelStyle.Classic, WheelStyle.Facet, WheelStyle.Halo, WheelStyle.Classic })
                {
                    view.ApplySettings(new Settings { WheelStyle = style });
                    Assert.Equal(WheelView.CenterIndex, view.HitTest(new Point(view.Extent / 2, view.Extent / 2)));
                    foreach (int target in view.RingOrder)
                        Assert.Equal(target, view.HitTest(view.PointFor(target)!.Value));
                    view.SetHot(WheelView.MoreIndex);
                    Assert.True(view.IsExpanded);
                    foreach (int target in view.ArcOrder)
                        Assert.Equal(target, view.HitTest(view.PointFor(target)!.Value));
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    private static void WriteTestPng(string path, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                pixels[i] = (byte)(x * 255 / width);
                pixels[i + 1] = (byte)(y * 255 / height);
                pixels[i + 2] = 180;
                pixels[i + 3] = 255;
            }
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
