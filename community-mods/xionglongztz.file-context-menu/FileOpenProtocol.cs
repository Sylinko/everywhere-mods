using Everywhere.Navigation;
using Everywhere.ProcessIsolation.Activation;

namespace xionglongztz.FileContextMenu;

/// <summary>
/// The mod's own <c>sylinko-everywhere://</c> route. It lets the registry verb hand a file path to both a
/// cold-started Everywhere and an already running instance (the host forwards the callback URL to the
/// existing Main process through its single-instance activation pipe).
/// </summary>
internal static class FileOpenProtocol
{
    /// <summary>The URI host claimed by this mod.</summary>
    public const string HostName = "ask-everywhere";

    /// <summary>Query segment that carries the raw (unencoded) Windows file path.</summary>
    public const string PathQueryPrefix = "path=";

    private const string QueryMarker = "?" + PathQueryPrefix;

    /// <summary>Builds <c>sylinko-everywhere://ask-everywhere?path=&lt;filePath&gt;</c>.</summary>
    public static string BuildUrl(string filePath) =>
        $"{UrlCallbackActivationRequest.UrlScheme}://{HostName}{QueryMarker}{filePath}";

    /// <summary>
    /// Extracts the raw path from <paramref name="uri"/>. <see cref="System.Uri.OriginalString"/> is used on
    /// purpose: the path is passed through verbatim (not percent-encoded) and may contain characters such as
    /// <c>#</c>, <c>%</c>, <c>&amp;</c>, <c>?</c> or spaces.
    /// </summary>
    public static bool TryExtractFilePath(Uri? uri, out string filePath) =>
        TryExtractFilePath(uri?.OriginalString, out filePath);

    /// <inheritdoc cref="TryExtractFilePath(Uri?, out string)"/>
    public static bool TryExtractFilePath(string? url, out string filePath)
    {
        filePath = string.Empty;
        if (string.IsNullOrWhiteSpace(url)) return false;

        var trimmed = url.Trim();
        var prefix = $"{UrlCallbackActivationRequest.UrlScheme}://{HostName}{QueryMarker}";
        if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        var path = trimmed[prefix.Length..];
        if (path.Length == 0) return false;

        filePath = path;
        return true;
    }
}