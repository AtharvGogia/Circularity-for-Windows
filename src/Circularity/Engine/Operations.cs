using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace Circularity.Engine;

/// <summary>What to do to a file: convert, resize, crop, compress, trim or combine it.</summary>
internal abstract record Operation
{
    /// <summary>Added to the output file name, e.g. "photo (resized).jpg". Null for plain conversions.</summary>
    public abstract string? NameSuffix { get; }

    /// <summary>Short label for progress and notifications.</summary>
    public abstract string Describe();
}

internal sealed record ConvertTo(string Target) : Operation
{
    public override string? NameSuffix => null;
    public override string Describe() => Target.ToUpperInvariant();
}

internal sealed record ResizeTo(ResizeSpec Spec) : Operation
{
    public override string? NameSuffix => "resized";
    public override string Describe() => "Resize";
}

internal sealed record CropTo(PixelRect Rect) : Operation
{
    public override string? NameSuffix => "cropped";
    public override string Describe() => "Crop";
}

/// <summary>
/// Puts several images and/or PDFs, in order, into one PDF. Queued as a single job on the first file,
/// so the result is named after it ("scan (combined).pdf").
/// </summary>
internal sealed record CombineIntoPdf(IReadOnlyList<string> Files) : Operation
{
    public override string? NameSuffix => "combined";
    public override string Describe() => "Combine";
}

internal sealed record CompressTo(CompressSpec Spec) : Operation
{
    public override string? NameSuffix => "compressed";
    public override string Describe() => "Compress";
}

/// <summary>
/// Either a quality from 1 to 100, or the largest file size allowed, in bytes. For images the quality
/// is the JPEG quality; for videos and PDFs it picks how hard to squeeze (see the dialogs). Videos can
/// also be scaled down to at most <paramref name="MaxHeight"/> pixels tall.
/// </summary>
internal sealed record CompressSpec(int? Quality = null, long? MaxBytes = null, int? MaxHeight = null);

/// <summary>Keeps the part of a video or audio file between two times.</summary>
/// <param name="Exact">
/// Re-encode, so the cut lands exactly on the chosen times. Otherwise the streams are copied as they
/// are: instant and lossless, but a video can only start on a keyframe, so it may begin a little early.
/// </param>
internal sealed record TrimTo(TimeSpan Start, TimeSpan End, bool Exact) : Operation
{
    public override string? NameSuffix => "trimmed";
    public override string Describe() => "Trim";
}

/// <summary>
/// Saves a password-protected (AES-256) PDF. For non-PDF documents, converts to PDF first in a
/// temp folder and deletes the unprotected intermediate. Never exposes the password in logs.
/// </summary>
internal sealed record ProtectPdf(string Password) : Operation
{
    public override string? NameSuffix => "protected";
    public override string Describe() => "Protect";

    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Password = [redacted]");
        return true;
    }

    public override string ToString() => "ProtectPdf { Password = [redacted] }";
}

/// <summary>Saves an unlocked copy of a password-protected PDF. Never exposes the password in logs.</summary>
internal sealed record UnlockPdf(string Password) : Operation
{
    public override string? NameSuffix => "unlocked";
    public override string Describe() => "Unlock";

    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Password = [redacted]");
        return true;
    }

    public override string ToString() => "UnlockPdf { Password = [redacted] }";
}

/// <summary>One page from a source PDF (0-based index) plus any extra clockwise rotation (0, 90, 180 or 270 degrees).</summary>
internal readonly record struct PageRef(int SourceIndex, int Rotation = 0)
{
    public PageRef RotatedBy(int deltaDegrees) =>
        new(SourceIndex, PageArrangement.NormalizeRotation(Rotation + deltaDegrees));
}

/// <summary>
/// Writes a new PDF with pages reordered, rotated, deleted or extracted. Extraction saves as
/// "report (pages).pdf"; editing saves as "report (edited).pdf".
/// </summary>
internal sealed record ArrangePages(IReadOnlyList<PageRef> Pages, bool Extract = false) : Operation
{
    public override string? NameSuffix => Extract ? "pages" : "edited";
    public override string Describe() => Extract ? "Extract pages" : "Pages";
}

/// <summary>
/// Splits a PDF (in the chosen order and rotations) into files of at most <paramref name="PagesPerFile"/>
/// pages each. Several files go into a "report (split)" folder; a split producing one file writes one file.
/// </summary>
internal sealed record SplitPages(IReadOnlyList<PageRef> Pages, int PagesPerFile) : Operation
{
    public override string? NameSuffix => "split";
    public override string Describe() => "Split";
}

/// <summary>
/// Adds an invisible, searchable text layer to scanned pages of a PDF using Tesseract while keeping
/// the original page pictures untouched. Pages that already have selectable text are left alone.
/// </summary>
internal sealed record MakeSearchable : Operation
{
    public override string? NameSuffix => "searchable";
    public override string Describe() => "Searchable";
}

// Public only because the unit tests take it as a theory parameter.
public enum ResizeKind
{
    /// <summary>Largest size that fits inside Width × Height, keeping the aspect ratio.</summary>
    Fit,

    /// <summary>Exactly Width × Height, ignoring the aspect ratio.</summary>
    Stretch,

    /// <summary>Fits inside Width × Height keeping aspect ratio, then fills remaining canvas with a background.</summary>
    FitWithBackground,
}

/// <summary>Background fill mode for FitWithBackground.</summary>
internal enum ResizeBackgroundKind
{
    /// <summary>Solid color fill.</summary>
    Color,

    /// <summary>Linear gradient fill.</summary>
    Gradient,

    /// <summary>Blurred copy of the source image.</summary>
    BlurredSource,
}

/// <summary>Gradient direction for background (legacy, kept for compatibility).</summary>
internal enum GradientDirection
{
    Horizontal,
    Vertical,
    DiagonalUp,
    DiagonalDown,
}

/// <summary>Describes how to fill the canvas background when the resized image doesn't fill it.</summary>
internal sealed record ResizeBackground(
    ResizeBackgroundKind Kind = ResizeBackgroundKind.Color,
    Color? Color = null,
    Color? GradientStart = null,
    Color? GradientEnd = null,
    GradientDirection GradientDirection = GradientDirection.Horizontal,
    double GradientAngle = 0, // Angle in degrees (0-359), overrides GradientDirection when non-zero
    double BlurRadius = 50,
    double Scale = 1.0) // For a blurred background: how far it's zoomed in past just covering the canvas (1 to 3)
{
    public static ResizeBackground Solid(Color color) => new(ResizeBackgroundKind.Color, Color: color);
    public static ResizeBackground Gradient(Color start, Color end, GradientDirection dir = GradientDirection.Horizontal) =>
        new(ResizeBackgroundKind.Gradient, GradientStart: start, GradientEnd: end, GradientDirection: dir);
    public static ResizeBackground Gradient(Color start, Color end, double angle) =>
        new(ResizeBackgroundKind.Gradient, GradientStart: start, GradientEnd: end, GradientAngle: angle);
    public static ResizeBackground Blurred(double radius = 50, double scale = 1.0) =>
        new(ResizeBackgroundKind.BlurredSource, BlurRadius: radius, Scale: scale);

    /// <summary>
    /// Where a gradient starts and ends, in 0-1 brush coordinates. 0° runs left to right and the angle turns
    /// anticlockwise (90° runs bottom to top). The Resize dialog's preview uses this too, so they match.
    /// </summary>
    public (Point Start, Point End) GradientPoints()
    {
        // Made before there was an angle: only the direction was set.
        if (GradientAngle == 0 && GradientDirection != GradientDirection.Horizontal)
            return GradientDirection switch
            {
                GradientDirection.Vertical => (new Point(0, 0), new Point(0, 1)),
                GradientDirection.DiagonalUp => (new Point(0, 1), new Point(1, 0)),
                _ => (new Point(0, 0), new Point(1, 1)),
            };

        double rad = GradientAngle * Math.PI / 180.0;
        double dx = 0.5 * Math.Cos(rad), dy = 0.5 * Math.Sin(rad);
        return (new Point(0.5 - dx, 0.5 + dy), new Point(0.5 + dx, 0.5 - dy));
    }
}

internal sealed record ResizeSpec(ResizeKind Kind, int Width, int Height, ResizeBackground? Background = null, double ImageScale = 1.0)
{
    /// <summary>The new size for a source of the given size.</summary>
    public (int Width, int Height) Apply(int width, int height)
    {
        if (Kind == ResizeKind.Stretch)
            return (Math.Max(1, Width), Math.Max(1, Height));

        double scale = Math.Min((double)Width / width, (double)Height / height);
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>Gets the fitted image size (before ImageScale is applied).</summary>
    public (int Width, int Height) FittedSize(int width, int height)
    {
        if (Kind == ResizeKind.Stretch)
            return (Math.Max(1, Width), Math.Max(1, Height));

        double scale = Math.Min((double)Width / width, (double)Height / height);
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }
}

/// <summary>A rectangle in source pixels (after any EXIF or video rotation has been applied).</summary>
internal readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    /// <summary>Clamps the rectangle to fit within the given image dimensions.</summary>
    public PixelRect Clamp(int imageWidth, int imageHeight)
    {
        int x = Math.Clamp(X, 0, imageWidth - 1);
        int y = Math.Clamp(Y, 0, imageHeight - 1);
        int w = Math.Clamp(Width, 1, imageWidth - x);
        int h = Math.Clamp(Height, 1, imageHeight - y);
        return new PixelRect(x, y, w, h);
    }
}