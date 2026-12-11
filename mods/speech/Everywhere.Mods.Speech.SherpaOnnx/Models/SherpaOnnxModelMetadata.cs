namespace Everywhere.Mods.Speech.SherpaOnnx.Models;

/// <summary>
/// Common contract for downloadable Sherpa-ONNX model packages managed by <see cref="SherpaOnnxModelInstaller"/>.
/// </summary>
public interface ISherpaOnnxModelPackage
{
    string Id { get; }

    string DisplayName { get; }

    string DisplayNameKey { get; }

    string ArchiveFileName { get; }

    long ArchiveSize { get; }

    string ArchiveSha256 { get; }

    IReadOnlyList<SherpaOnnxModelMirror> Mirrors { get; }

    IEnumerable<string> EnumerateRequiredPaths();
}

/// <summary>
/// Describes a downloadable streaming Sherpa-ONNX Zipformer model package.
/// </summary>
public sealed record SherpaOnnxModelMetadata(
    string Id,
    string DisplayName,
    string DisplayNameKey,
    string LanguageSummaryKey,
    IReadOnlyList<string> SupportedLanguages,
    string ArchiveFileName,
    long ArchiveSize,
    string ArchiveSha256,
    SherpaOnnxTransducerFiles RequiredFiles,
    SherpaOnnxRuntimeOptions RuntimeOptions,
    IReadOnlyList<SherpaOnnxModelMirror> Mirrors,
    bool IsRecommended = false
) : ISherpaOnnxModelPackage
{
    public IEnumerable<string> EnumerateRequiredPaths() => RequiredFiles.EnumerateRequiredPaths();
}

/// <summary>
/// Describes a downloadable offline Sherpa-ONNX punctuation model package.
/// </summary>
public sealed record SherpaOnnxPunctuationModelMetadata(
    string Id,
    string DisplayName,
    string DisplayNameKey,
    string LanguageSummaryKey,
    string ArchiveFileName,
    long ArchiveSize,
    string ArchiveSha256,
    string ModelFile,
    IReadOnlyList<SherpaOnnxModelMirror> Mirrors
) : ISherpaOnnxModelPackage
{
    public IEnumerable<string> EnumerateRequiredPaths()
    {
        yield return ModelFile;
    }
}

/// <summary>
/// Point-in-time per-model installation snapshot tracked by <see cref="SherpaOnnxModelInstaller"/>.
/// </summary>
public sealed record SherpaOnnxModelStatus(
    string ModelId,
    SherpaOnnxModelInstallState State,
    double Progress,
    long DownloadedBytes,
    long TotalBytes,
    string? ErrorMessage = null,
    double BytesPerSecond = 0d,
    TimeSpan? EstimatedRemaining = null
)
{
    public bool IsBusy => State is
        SherpaOnnxModelInstallState.Downloading or
        SherpaOnnxModelInstallState.Verifying or
        SherpaOnnxModelInstallState.Installing;
}

/// <summary>
/// Required ONNX transducer files inside an extracted Sherpa-ONNX Zipformer directory.
/// </summary>
public sealed record SherpaOnnxTransducerFiles(
    string Encoder,
    string Decoder,
    string Joiner,
    string Tokens,
    string? BpeModel = null
)
{
    public IEnumerable<string> EnumerateRequiredPaths()
    {
        yield return Encoder;
        yield return Decoder;
        yield return Joiner;
        yield return Tokens;
        if (!string.IsNullOrWhiteSpace(BpeModel))
        {
            yield return BpeModel;
        }
    }
}

/// <summary>
/// Acoustic frontend and endpointing configuration for a Sherpa-ONNX online recognizer.
/// </summary>
public sealed record SherpaOnnxRuntimeOptions(
    int SampleRate,
    int FeatureDim,
    string DecodingMethod,
    int MaxActivePaths,
    int ThreadCount,
    string Provider,
    bool EnableEndpoint,
    float Rule1MinTrailingSilence,
    float Rule2MinTrailingSilence,
    float Rule3MinUtteranceLength
);

/// <summary>
/// Remote mirror source for a Sherpa-ONNX model archive.
/// </summary>
public sealed record SherpaOnnxModelMirror(
    string SourceId,
    string Url
);

/// <summary>
/// Installation states tracked by <see cref="SherpaOnnxModelInstaller"/>.
/// </summary>
public enum SherpaOnnxModelInstallState
{
    NotInstalled,
    Downloading,
    DownloadFailed,
    Verifying,
    Installing,
    Installed,
    Corrupted
}
