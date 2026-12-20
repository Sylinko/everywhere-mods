using Everywhere.Navigation;
using Microsoft.Extensions.Logging;

namespace xionglongztz.FileContextMenu;

/// <summary>Handles <c>sylinko-everywhere://ask-everywhere?path=&lt;file&gt;</c> callbacks.</summary>
internal sealed class FileOpenProtocolHandler(FileActivationService activationService, ILogger logger) : IUrlProtocolHandler
{
    /// <inheritdoc />
    public string Host => FileOpenProtocol.HostName;

    /// <inheritdoc />
    public async Task<bool> HandleAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        if (!FileOpenProtocol.TryExtractFilePath(uri, out var filePath))
        {
            logger.LogWarning("Ignored an ask-everywhere protocol callback without a file path.");
            return false;
        }

        return await activationService.OpenFilesAsync([filePath], cancellationToken).ConfigureAwait(false);
    }
}