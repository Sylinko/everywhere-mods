using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Everywhere.Chat;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShadUI;
using xionglongztz.FileContextMenu.I18N;

namespace xionglongztz.FileContextMenu;

/// <summary>
/// Opens files in a new chat: starts a new conversation, attaches one file attachment per path and
/// brings the chat window to the front.
/// </summary>
internal sealed class FileActivationService(IServiceProvider services, ILogger logger)
{
    /// <summary>
    /// Attaches <paramref name="filePaths"/> to a new chat and shows the chat window.
    /// Returns <see langword="true"/> when at least one file was attached.
    /// </summary>
    public async Task<bool> OpenFilesAsync(IReadOnlyList<string> filePaths, CancellationToken cancellationToken = default)
    {
        var existingPaths = new List<string>(filePaths.Count);
        foreach (var rawPath in filePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Ignored an invalid file path passed to Everywhere.");
                continue;
            }

            if (File.Exists(fullPath))
            {
                existingPaths.Add(fullPath);
            }
            else
            {
                logger.LogWarning("The file passed to Everywhere does not exist: {FilePath}", fullPath);
                ToastManager.Error(
                    LocaleKey.FileContextMenu_Toast_FileMissing_Title.I18N(),
                    string.Format(LocaleKey.FileContextMenu_Toast_FileMissing_Content.I18N(), fullPath));
            }
        }

        if (existingPaths.Count == 0) return false;

        return await Dispatcher.UIThread.InvokeAsync(() => OpenOnUiThreadAsync(existingPaths, cancellationToken));
    }

    private async Task<bool> OpenOnUiThreadAsync(IReadOnlyList<string> filePaths, CancellationToken cancellationToken)
    {
        var contextManager = services.GetService<IChatContextManager>();
        if (contextManager is null)
        {
            logger.LogWarning("IChatContextManager is not available; the file cannot be attached to a chat.");
            ToastManager.Error(
                LocaleKey.FileContextMenu_Toast_NoModel_Title.I18N(),
                LocaleKey.FileContextMenu_Toast_NoModel_Content.I18N());
            return false;
        }

        var maxAttachmentCount = services.GetService<PersistentState>()?.MaxChatAttachmentCount ?? 50;

        // Start a fresh conversation. When the current conversation already is an empty new-chat draft,
        // CreateNewCommand cannot execute and that draft is used as the new chat instead.
        if (contextManager.CreateNewCommand.CanExecute(null))
        {
            contextManager.CreateNewCommand.Execute(null);
        }

        var draft = contextManager.Current.Input.ActiveDraft;
        var addedCount = 0;
        foreach (var filePath in filePaths)
        {
            if (draft.AttachmentsSource.Count >= maxAttachmentCount) break;

            try
            {
                var attachment = await FileAttachment.CreateAsync(filePath, cancellationToken: cancellationToken);
                if (!ReferenceEquals(contextManager.Current.Input.ActiveDraft, draft))
                {
                    // The user switched to another conversation while the file was being hashed.
                    logger.LogWarning("The active chat changed while attaching {FilePath}; the file was not attached.", filePath);
                    break;
                }

                draft.AttachmentsSource.Edit(list => list.Add(attachment));
                addedCount++;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to attach the file {FilePath} to the chat.", filePath);
                ToastManager.Error(
                    LocaleKey.FileContextMenu_Toast_FileMissing_Title.I18N(),
                    ex.Message);
            }
        }

        // Reveal & focus the chat window (same path the host uses for its own activation).
        WeakReferenceMessenger.Default.Send<ApplicationMessage>(new ShowWindowMessage(ShowWindowMessage.ChatWindow));

        logger.LogInformation("Opened a new chat with {Count} attached file(s).", addedCount);
        return addedCount > 0;
    }
}