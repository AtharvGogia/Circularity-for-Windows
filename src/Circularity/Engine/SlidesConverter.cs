using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Circularity.Engine;

/// <summary>
/// Turns presentation decks (PPTX, PPT, ODP, KEY) into one PNG or JPG per slide, by exporting a
/// temporary PDF through whichever document converter handles that deck (Microsoft PowerPoint first,
/// then LibreOffice) and rendering each page with PDFium at presentation resolution.
/// </summary>
internal sealed class SlidesConverter : IConverter
{
    private static readonly HashSet<string> SlideExtensions = new() { "pptx", "ppt", "odp", "key" };
    private static readonly ConvertTo ToPdf = new("pdf");

    /// <summary>Slide pictures aim for 1920 px on a 16:9 slide and never exceed 2560 px on their longest side.</summary>
    private const int MinSlideLongestSide = 1920;
    private const int MaxSlideLongestSide = 2560;

    private readonly IReadOnlyList<IConverter> _pdfConverters;

    public SlidesConverter(IReadOnlyList<IConverter> pdfConverters)
    {
        _pdfConverters = pdfConverters;
    }

    public bool CanHandle(string inputPath, Operation operation)
    {
        if (operation is not ConvertTo { Target: "png" or "jpg" })
            return false;
        if (!SlideExtensions.Contains(Formats.NormalizedExtension(inputPath)))
            return false;
        return _pdfConverters.Any(c => c.CanHandle(inputPath, ToPdf));
    }

    public string OutputExtension(string inputPath, Operation operation) => ((ConvertTo)operation).Target;

    public async Task<string> RunAsync(string inputPath, Operation operation, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string target = ((ConvertTo)operation).Target;
        var pdfConverter = _pdfConverters.FirstOrDefault(c => c.CanHandle(inputPath, ToPdf))
            ?? throw new InvalidOperationException("Converting slides to images needs Microsoft PowerPoint or LibreOffice.");

        string tempDir = Path.Combine(Path.GetTempPath(), $"Circularity-slides-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            string tempPdf = Path.Combine(tempDir, "slides.pdf");
            // Converters expect a placeholder file at outputPath (matching ConversionQueue's contract).
            new FileStream(tempPdf, FileMode.CreateNew).Dispose();

            var pdfProgress = new ScaledProgress(progress, 0, 0.5);
            string writtenPdf = await pdfConverter.RunAsync(inputPath, ToPdf, tempPdf, pdfProgress, cancellationToken);
            progress.Report(0.5);

            var renderProgress = new ScaledProgress(progress, 0.5, 1.0);
            return await PdfConverter.RenderPagesAsync(
                writtenPdf,
                target,
                outputPath,
                renderProgress,
                cancellationToken,
                namingPath: inputPath,
                folderSuffix: "slides",
                fileWord: "slide",
                scale: 1,
                maxSide: MaxSlideLongestSide,
                minLongestSide: MinSlideLongestSide);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class ScaledProgress(IProgress<double> inner, double from, double to) : IProgress<double>
    {
        public void Report(double value) => inner.Report(from + Math.Clamp(value, 0, 1) * (to - from));
    }
}
