using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Everywhere.Authentication;

namespace Everywhere.Mods.OpenAIOAuth.Inference;

/// <summary>
/// Enforces Sign-In-With-ChatGPT (SIWC) request constraints on outgoing Responses payloads:
/// maps <c>system</c> roles to <c>developer</c>, rewrites local tools into the initial
/// <c>additional_tools</c> item, and rejects unsupported parameters such as <c>temperature</c> or <c>top_p</c>.
/// </summary>
internal static class ChatGptResponsesPolicy
{
    internal static async Task ApplyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is null || request.Content.Headers.ContentLength > 16_777_216)
        {
            throw Unsupported("input");
        }

        ChatGptRequest body;
        try
        {
            await using var source = await request.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                if (output.Length + read > 16_777_216) throw Unsupported("input");
                output.Write(buffer, 0, read);
            }

            body = JsonSerializer.Deserialize(output.GetBuffer().AsSpan(0, (int)output.Length), ChatGptRequestJsonContext.Default.ChatGptRequest)
                ?? throw Unsupported("input");
        }
        catch (JsonException)
        {
            throw Unsupported("input");
        }

        if (body.GetUnsupportedParameter() is { } parameter) throw Unsupported(parameter);
        if (body.Input is not { } input) throw Unsupported("input");

        var functions = new List<ChatGptTool?>();
        if (body.Tools is { } tools)
        {
            var remaining = new List<ChatGptTool?>();
            foreach (var tool in tools)
            {
                if (tool is null) throw Unsupported("tools");
                switch (tool.Type)
                {
                    case "function":
                    case "custom":
                        ValidateLocalTool(tool);
                        functions.Add(tool);
                        break;
                    case "namespace":
                        ValidateNamespace(tool);
                        remaining.Add(tool);
                        break;
                    case "web_search":
                    case "web_search_preview":
                        remaining.Add(tool);
                        break;
                    default:
                        throw Unsupported("tools");
                }
            }

            body.Tools = remaining.Count > 0 ? remaining : null;
        }

        // ChatGPT SIWC /v1/responses rejects requests unless "store": false is set explicitly.
        body.Store = false;

        foreach (var item in input)
        {
            if (item is null) throw Unsupported("input");
            ValidateInput(item);
        }

        if (functions.Count > 0)
        {
            input.Insert(
                0,
                new ChatGptInputItem
                {
                    Type = "additional_tools",
                    Role = "developer",
                    Tools = functions
                });
        }

        var effective = JsonSerializer.SerializeToUtf8Bytes(body, ChatGptRequestJsonContext.Default.ChatGptRequest);
        var old = request.Content;
        request.Content = new ByteArrayContent(effective);
        foreach (var header in old.Headers)
        {
            if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                !header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        old.Dispose();
    }

    private static void ValidateInput(ChatGptInputItem item)
    {
        switch (item.Type)
        {
            case null or "message":
            {
                if (item.Role == "system") item.Role = "developer";
                if (item.Content?.Parts is not { } content) return;

                foreach (var part in content)
                {
                    if (part?.Type is not ("input_text" or "output_text" or "input_image" or "input_file" or "refusal"))
                    {
                        throw Unsupported("input");
                    }

                    if (part.FileId is not null)
                    {
                        throw Unsupported("input");
                    }
                }

                break;
            }
            case "function_call":
            case "function_call_output":
            case "custom_tool_call":
            case "custom_tool_call_output":
            case "reasoning":
            case "additional_tools":
                break;
            default:
                throw Unsupported("input");
        }
    }

    private static void ValidateLocalTool(ChatGptTool tool)
    {
        if (tool.IsDeferred is true) throw Unsupported("tools");
    }

    private static void ValidateNamespace(ChatGptTool tool)
    {
        if (tool.Tools is null) throw Unsupported("tools");
        foreach (var nested in tool.Tools)
        {
            if (nested is null || nested.Type is not ("function" or "custom"))
            {
                throw Unsupported("tools");
            }

            ValidateLocalTool(nested);
        }
    }

    internal static AuthenticationException Unsupported(string parameter) =>
        new(
            new AuthenticationFailure(
                AuthenticationRecovery.UnsupportedCapability,
                "subscription_sharing_unsupported_capability",
                Parameter: SafeDiagnostics.Identifier(parameter)));
}

internal sealed class ChatGptRequest
{
    [JsonPropertyName("input")]
    public List<ChatGptInputItem?>? Input { get; init; }

    [JsonPropertyName("tools")]
    public List<ChatGptTool?>? Tools { get; set; }

    [JsonPropertyName("store")]
    public bool Store { get; set; }

    [JsonPropertyName("background")]
    public UnsupportedRequestOption? Background { get; init; }

    [JsonPropertyName("conversation")]
    public UnsupportedRequestOption? Conversation { get; init; }

    [JsonPropertyName("max_output_tokens")]
    public UnsupportedRequestOption? MaxOutputTokens { get; init; }

    [JsonPropertyName("max_tool_calls")]
    public UnsupportedRequestOption? MaxToolCalls { get; init; }

    [JsonPropertyName("metadata")]
    public UnsupportedRequestOption? Metadata { get; init; }

    [JsonPropertyName("moderation")]
    public UnsupportedRequestOption? Moderation { get; init; }

    [JsonPropertyName("multi_agent")]
    public UnsupportedRequestOption? MultiAgent { get; init; }

    [JsonPropertyName("prompt")]
    public UnsupportedRequestOption? Prompt { get; init; }

    [JsonPropertyName("prompt_cache_retention")]
    public UnsupportedRequestOption? PromptCacheRetention { get; init; }

    [JsonPropertyName("safety_identifier")]
    public UnsupportedRequestOption? SafetyIdentifier { get; init; }

    [JsonPropertyName("temperature")]
    public UnsupportedRequestOption? Temperature { get; init; }

    [JsonPropertyName("top_logprobs")]
    public UnsupportedRequestOption? TopLogprobs { get; init; }

    [JsonPropertyName("top_p")]
    public UnsupportedRequestOption? TopP { get; init; }

    [JsonPropertyName("truncation")]
    public UnsupportedRequestOption? Truncation { get; init; }

    [JsonPropertyName("user")]
    public UnsupportedRequestOption? User { get; init; }

    [JsonPropertyName("previous_response_id")]
    public UnsupportedRequestOption? PreviousResponseId { get; init; }

    [JsonPropertyName("programmatic_tool_calling")]
    public UnsupportedRequestOption? ProgrammaticToolCalling { get; init; }

    [JsonPropertyName("audio")]
    public UnsupportedRequestOption? Audio { get; init; }

    [JsonPropertyName("modalities")]
    public UnsupportedRequestOption? Modalities { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public string? GetUnsupportedParameter()
    {
        if (Background is not null) return "background";
        if (Conversation is not null) return "conversation";
        if (MaxOutputTokens is not null) return "max_output_tokens";
        if (MaxToolCalls is not null) return "max_tool_calls";
        if (Metadata is not null) return "metadata";
        if (Moderation is not null) return "moderation";
        if (MultiAgent is not null) return "multi_agent";
        if (Prompt is not null) return "prompt";
        if (PromptCacheRetention is not null) return "prompt_cache_retention";
        if (SafetyIdentifier is not null) return "safety_identifier";
        if (Temperature is not null) return "temperature";
        if (TopLogprobs is not null) return "top_logprobs";
        if (TopP is not null) return "top_p";
        if (Truncation is not null) return "truncation";
        if (User is not null) return "user";
        if (PreviousResponseId is not null) return "previous_response_id";
        if (ProgrammaticToolCalling is not null) return "programmatic_tool_calling";
        if (Audio is not null) return "audio";
        if (Modalities is not null) return "modalities";
        return null;
    }
}

internal sealed class ChatGptInputItem
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("role")]
    public string? Role { get; set; }

    [JsonPropertyName("content")]
    public ChatGptInputContent? Content { get; init; }

    [JsonPropertyName("tools")]
    public List<ChatGptTool?>? Tools { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

internal sealed class ChatGptTool
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("defer_loading")]
    public bool? IsDeferred { get; init; }

    [JsonPropertyName("tools")]
    public List<ChatGptTool?>? Tools { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

internal sealed class ChatGptContentPart
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("file_id")]
    public UnsupportedRequestOption? FileId { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

[JsonConverter(typeof(ChatGptInputContentJsonConverter))]
internal sealed class ChatGptInputContent
{
    public string? Text { get; init; }

    public List<ChatGptContentPart?>? Parts { get; init; }
}

internal sealed class ChatGptInputContentJsonConverter : JsonConverter<ChatGptInputContent>
{
    public override ChatGptInputContent Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    ) =>
        reader.TokenType switch
        {
            JsonTokenType.String => new ChatGptInputContent { Text = reader.GetString() },
            JsonTokenType.StartArray => new ChatGptInputContent
            {
                Parts = JsonSerializer.Deserialize(ref reader, ChatGptRequestJsonContext.Default.ListChatGptContentPart)
            },
            _ => throw new JsonException("Message content must be text or a list of content parts.")
        };

    public override void Write(Utf8JsonWriter writer, ChatGptInputContent value, JsonSerializerOptions options)
    {
        if (value.Parts is { } parts)
        {
            JsonSerializer.Serialize(writer, parts, ChatGptRequestJsonContext.Default.ListChatGptContentPart);
        }
        else
        {
            writer.WriteStringValue(value.Text);
        }
    }
}

[JsonConverter(typeof(UnsupportedRequestOptionJsonConverter))]
internal sealed class UnsupportedRequestOption;

internal sealed class UnsupportedRequestOptionJsonConverter : JsonConverter<UnsupportedRequestOption>
{
    public override UnsupportedRequestOption Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    )
    {
        reader.Skip();
        return new UnsupportedRequestOption();
    }

    public override void Write(Utf8JsonWriter writer, UnsupportedRequestOption value, JsonSerializerOptions options) =>
        throw new NotSupportedException("Unsupported request options cannot be forwarded.");
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ChatGptRequest))]
[JsonSerializable(typeof(List<ChatGptContentPart?>))]
internal partial class ChatGptRequestJsonContext : JsonSerializerContext;
