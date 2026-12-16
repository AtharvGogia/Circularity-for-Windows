using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Circularity.Engine;

/// <summary>
/// Password-protects PDFs (and any document a converter can turn into a PDF) with AES-256, and
/// unlocks password-protected PDFs, using the bundled qpdf binary.
/// </summary>
internal sealed class PdfProtectConverter : IConverter
{
    /// <summary>PDF AES-256 (R6) passwords are UTF-8 encoded up to 127 bytes.</summary>
    public const int MaxPasswordUtf8Bytes = 127;

    private static readonly ConvertTo ToPdf = new("pdf");
    private static readonly TimeSpan QpdfTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    private readonly IReadOnlyList<IConverter> _pdfConverters;
    private readonly Func<bool> _isQpdfAvailable;
    private readonly Func<string, bool> _needsPassword;

    public PdfProtectConverter(
        IReadOnlyList<IConverter> pdfConverters,
        Func<bool>? isQpdfAvailable = null,
        Func<string, bool>? needsPassword = null)
    {
        _pdfConverters = pdfConverters;
        _isQpdfAvailable = isQpdfAvailable ?? (() => Qpdf.IsAvailable);
        _needsPassword = needsPassword ?? PdfiumDocument.NeedsPassword;
    }

    public bool CanHandle(string inputPath, Operation operation)
    {
        if (operation is not (ProtectPdf or UnlockPdf))
            return false;
        if (!_isQpdfAvailable())
            return false;

        string ext = Formats.NormalizedExtension(inputPath);
        if (operation is UnlockPdf)
            return ext == "pdf" && _needsPassword(inputPath);

        if (ext == "pdf")
            return !_needsPassword(inputPath);

        return Formats.KindOf(inputPath) == FileKind.Document
            && _pdfConverters.Any(c => c.CanHandle(inputPath, ToPdf));
    }

    public string OutputExtension(string inputPath, Operation operation) => "pdf";

    public async Task<string> RunAsync(string inputPath, Operation operation, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return operation switch
        {
            ProtectPdf protect => await ProtectAsync(inputPath, protect.Password, outputPath, progress, cancellationToken),
            UnlockPdf unlock => await UnlockAsync(inputPath, unlock.Password, outputPath, progress, cancellationToken),
            _ => throw new NotSupportedException($"Can't do '{operation.Describe()}' here."),
        };
    }

    /// <summary>
    /// Checks whether <paramref name="password"/> opens <paramref name="pdfPath"/> before the Unlock
    /// dialog closes. Returns true on a match, false for a wrong password, and throws for other errors.
    /// </summary>
    public static async Task<bool> CheckPasswordAsync(string pdfPath, string password, CancellationToken cancellationToken)
    {
        if (password.IndexOfAny(new[] { '\r', '\n' }) >= 0)
            return false;

        string fullInput = Path.GetFullPath(pdfPath);
        var result = await Qpdf.RunAsync(
            new[] { $"--password={password}", "--show-npages", fullInput },
            cancellationToken,
            CheckTimeout);

        if (result.Succeeded)
            return true;
        if (result.IsInvalidPassword)
            return false;

        Log.Write($"qpdf password check failed (exit code {result.ExitCode}).");
        throw new InvalidOperationException("Couldn't read this PDF.");
    }

    private async Task<string> ProtectAsync(string inputPath, string password, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(password))
            throw new InvalidOperationException("Enter a password first.");
        if (Encoding.UTF8.GetByteCount(password) > MaxPasswordUtf8Bytes)
            throw new InvalidOperationException("That password is too long. Try a shorter one.");

        string ext = Formats.NormalizedExtension(inputPath);
        string tempDir = Path.Combine(Path.GetTempPath(), $"Circularity-protect-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);

            string sourcePdf;
            if (ext == "pdf")
            {
                if (_needsPassword(inputPath))
                    throw new InvalidOperationException("This PDF is password-protected. Use Unlock first.");
                sourcePdf = Path.GetFullPath(inputPath);
            }
            else
            {
                var pdfConverter = _pdfConverters.FirstOrDefault(c => c.CanHandle(inputPath, ToPdf))
                    ?? throw new InvalidOperationException("Couldn't convert this document to PDF.");
                string tempPdf = Path.Combine(tempDir, "source.pdf");
                new FileStream(tempPdf, FileMode.CreateNew).Dispose();
                string writtenPdf = await pdfConverter.RunAsync(inputPath, ToPdf, tempPdf, new ScaledProgress(progress, 0, 0.5), cancellationToken);
                sourcePdf = Path.GetFullPath(writtenPdf);
                progress.Report(0.5);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Verify the source is readable and record its page count so we can confirm the encrypted copy matches.
            int expectedPages;
            using (var srcDoc = PdfiumDocument.Open(sourcePdf))
                expectedPages = srcDoc.PageCount;

            string tempOut = Path.Combine(tempDir, "protected.pdf");
            var encryptResult = await Qpdf.RunAsync(
                new[]
                {
                    "--encrypt",
                    $"--user-password={password}",
                    $"--owner-password={password}",
                    "--bits=256",
                    "--",
                    sourcePdf,
                    tempOut,
                },
                cancellationToken,
                QpdfTimeout);

            if (!encryptResult.Succeeded || !File.Exists(tempOut) || new FileInfo(tempOut).Length == 0)
            {
                Log.Write($"qpdf encrypt failed (exit code {encryptResult.ExitCode}).");
                if (encryptResult.IsInvalidPassword)
                    throw new InvalidOperationException("This PDF is password-protected. Use Unlock first.");
                throw new InvalidOperationException("Couldn't protect this PDF.");
            }

            progress.Report(0.85);
            cancellationToken.ThrowIfCancellationRequested();

            // Verify: the protected file requires a password and opens with the given one at the same page count.
            var requiresResult = await Qpdf.RunAsync(
                new[] { "--requires-password", tempOut },
                cancellationToken,
                CheckTimeout);
            if (requiresResult.ExitCode != 0)
                throw new InvalidOperationException("The protected PDF didn't lock as expected, so nothing was saved.");

            using (var verifyDoc = PdfiumDocument.Open(tempOut, password))
            {
                if (verifyDoc.PageCount != expectedPages)
                    throw new InvalidOperationException("Protecting changed the number of pages, so nothing was saved.");
            }

            File.Move(tempOut, outputPath, overwrite: true);
            progress.Report(1);
            return outputPath;
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static async Task<string> UnlockAsync(string inputPath, string password, string outputPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"Circularity-unlock-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            string sourcePdf = Path.GetFullPath(inputPath);
            string tempOut = Path.Combine(tempDir, "unlocked.pdf");

            var result = await Qpdf.RunAsync(
                new[] { $"--password={password}", "--decrypt", sourcePdf, tempOut },
                cancellationToken,
                QpdfTimeout);

            if (!result.Succeeded || !File.Exists(tempOut) || new FileInfo(tempOut).Length == 0)
            {
                if (result.IsInvalidPassword)
                    throw new InvalidOperationException("That isn't the right password for this PDF.");
                Log.Write($"qpdf decrypt failed (exit code {result.ExitCode}).");
                throw new InvalidOperationException("Couldn't unlock this PDF.");
            }

            File.Move(tempOut, outputPath, overwrite: true);
            progress.Report(1);
            return outputPath;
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
