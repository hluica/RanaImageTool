using RanaImageTool.Models;

namespace RanaImageTool.Imaging;

public sealed record ImageHeader(
    string SourcePath,
    ImageFormatKind Format,
    int Width,
    int Height,
    long FileLength);

public sealed record ValidatedImage(
    ImageHeader Header,
    int Orientation,
    double EffectivePpi,
    int DisplayWidth,
    int DisplayHeight);

public sealed class ImageValidationException(string message) : Exception(message);

public interface IImageProcessor
{
    /// <summary>Reads only the minimum bytes needed to establish real format and stored dimensions.</summary>
    Task<ImageHeader> ReadHeaderAsync(string sourcePath, CancellationToken cancellationToken);

    /// <summary>Performs full container, static-frame and pixel decode validation and extracts metadata.</summary>
    Task<ValidatedImage> ValidateInputAsync(Stream input, ImageHeader header, CommandKind command, CancellationToken cancellationToken);

    /// <summary>Auto-orients, converts to static PNG with pHYs as the only resolution source, and writes directly to output.</summary>
    Task WriteConvertedPngAsync(Stream input, ValidatedImage image, Stream output, CancellationToken cancellationToken);

    /// <summary>Rewrites only metadata without re-encoding pixel/member data.</summary>
    Task WriteSetPpiAsync(Stream input, ValidatedImage image, int targetPpi, Stream output, CancellationToken cancellationToken);

    /// <summary>Fully validates an already written output stream; does not rewrite bytes.</summary>
    Task ValidateOutputAsync(Stream input, ImageFormatKind expectedFormat, CancellationToken cancellationToken);

    bool IsFormatAllowed(CommandKind command, ImageFormatKind format);

    string ResolveTargetExtension(CommandKind command, ImageFormatKind actualFormat, string sourceExtension);

    int ComputeLinearPpi(ValidatedImage image);
}
