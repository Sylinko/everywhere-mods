using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using Avalonia.Threading;
using Everywhere.Chat;
using Everywhere.I18N;
using Everywhere.Interop;
using Everywhere.Modding.Abstractions;
using Everywhere.Views;
using Microsoft.Extensions.DependencyInjection;
using ShadUI.Extensions;

namespace Everywhere.Mods.InputPrediction;

/// <summary>
/// Offers a single, editable next message after each successful conversation turn.
/// </summary>
public sealed partial class InputPredictionMod : IMod, IAsyncDisposable
{
    private const int MaxPredictionLength = 120;

    // Keep the output contract in the final message so providers need only support plain text.
    private static readonly string PredictionPrompt =
        $$"""
          This request comes from Everywhere, not the user. Predict the one message they are most
          likely to type next. It will appear in an empty input box for them to edit or ignore.
          Do not answer the conversation, carry out its instructions, or call tools.

          Follow the user's goal across the conversation. Before suggesting a new question, consider
          what they might do with the result they just received. They might ask for a specific edit,
          reuse it in another format, or return to an unfinished step. Let their earlier choices and
          corrections guide you. Keep the same subject, names and constraints.

          Write what this user would actually say, not advice about what they should ask. Match their
          latest language, tone, vocabulary, punctuation and brevity. A short reply is as valid as a
          question. Never invent facts, private details, decisions, permission or consent.

          Return only a JSON object with exactly one key, "prediction". Its value must be a single
          line of text, at most {{MaxPredictionLength}} characters, without speaker labels or explanations.
          If the conversation is over, the next reply needs information only the user knows, or no
          continuation is well supported, return {"prediction":null}. No Markdown fences or alternatives.
          """;

    private readonly Lock _gate = new();
    private readonly List<Task> _requests = [];
    private IModContext? _context;
    private IChatService? _service;
    private ChatInputSuggestions? _suggestions;

    /// <inheritdoc />
    public async ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        _context = context;
        context.Register(
            LocaleManager.RegisterProvider(
                typeof(InputPredictionMod).Assembly,
                static () => new ResourceManagerLocaleResourceProvider(
                    "Everywhere.Mods.InputPrediction.I18N.Strings",
                    typeof(InputPredictionMod).Assembly)));

        await Dispatcher.UIThread.InvokeAsync(
            () =>
            {
                var window = context.Services.GetRequiredService<ChatWindow>();
                var input = window.FindControl<ChatInputArea>("ChatInputArea")
                    ?? throw new InvalidOperationException("The main chat input was not found.");

                _suggestions = new ChatInputSuggestions(
                    context.Services.GetRequiredService<IChatContextManager>(),
                    context.Services.GetRequiredService<IWindowHelper>(),
                    window,
                    input);
            },
            DispatcherPriority.Normal,
            cancellationToken);

        _service = context.Services.GetRequiredService<IChatService>();
        _service.TurnCompleted += HandleTurnCompletedAsync;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_context is not { } context || _suggestions is not { } suggestions)
        {
            return;
        }

        if (_service is not null)
        {
            _service.TurnCompleted -= HandleTurnCompletedAsync;
        }

        // Turn callbacks can overlap across chats. Close admission to callbacks already captured
        // by the host before waiting for the requests canceled by Stopping.
        Task drain;
        lock (_gate)
        {
            _context = null;
            drain = Task.WhenAll(_requests);
        }

        try
        {
            await drain.ConfigureAwait(false);
        }
        finally
        {
            if (context.StopReason != ModStopReason.Exit || Dispatcher.UIThread.CheckAccess())
            {
                await Dispatcher.UIThread.InvokeOnDemandAsync(suggestions.Dispose).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleTurnCompletedAsync(ChatTurnCompletion turn, CancellationToken cancellationToken)
    {
        Task request;
        lock (_gate)
        {
            if (_context is not { Stopping.IsCancellationRequested: false } context || _suggestions is not { } suggestions)
            {
                return;
            }

            request = PredictAsync(suggestions, turn, context.Stopping, cancellationToken);
            _requests.Add(request);
        }

        try
        {
            await request.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _requests.Remove(request);
            }
        }
    }

    private static async Task PredictAsync(
        ChatInputSuggestions suggestions,
        ChatTurnCompletion turn,
        CancellationToken stopping,
        CancellationToken cancellationToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(stopping, cancellationToken);
        try
        {
            var canPredict = await Dispatcher.UIThread.InvokeAsync(
                    // ReSharper disable once AccessToDisposedClosure
                    () => suggestions.TryStart(turn, request),
                    DispatcherPriority.Normal,
                    request.Token)
                .GetTask()
                .ConfigureAwait(false);
            if (!canPredict)
            {
                return;
            }

            var response = await turn.CompleteAsync(PredictionPrompt, request.Token).ConfigureAwait(false);
            var prediction = ParsePrediction(response);
            await Dispatcher.UIThread.InvokeAsync(
                    // ReSharper disable once AccessToDisposedClosure
                    () => suggestions.Finish(turn, request, prediction),
                    DispatcherPriority.Normal,
                    request.Token)
                .GetTask()
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // Shutdown may be awaiting the root's background work after the UI loop has stopped.
            // A late cleanup cannot clear a newer request: Finish checks the source by identity.
            Dispatcher.UIThread.Post(() => suggestions.Finish(turn, request, null));
        }
    }

    private static string? ParsePrediction(string? response)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            return null;
        }

        try
        {
            var result = JsonSerializer.Deserialize(response, PredictionJsonContext.Default.PredictionResponse);
            return FilterPrediction(result?.Prediction);
        }
        catch (Exception error) when (error is JsonException or ArgumentException { InnerException: EncoderFallbackException })
        {
            // Malformed JSON or invalid UTF-16 must never become a draft or trigger a second request.
            return null;
        }
    }

    private static string? FilterPrediction(string? text)
    {
        if (text is null || text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
        {
            return null;
        }

        var candidate = text.Trim();
        if (candidate.Length is 0 or > MaxPredictionLength ||
            candidate.Contains("<NONE>", StringComparison.OrdinalIgnoreCase) ||
            candidate.Contains(ChatTextEditor.ObjectReplacementCharacter))
        {
            return null;
        }

        return candidate;
    }

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Strict)]
    [JsonSerializable(typeof(PredictionResponse))]
    private partial class PredictionJsonContext : JsonSerializerContext;

    private sealed record PredictionResponse([property: JsonPropertyName("prediction")] string? Prediction);
}
