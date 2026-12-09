using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Everywhere.Authentication;

namespace Everywhere.Mods.OpenAIOAuth.Auth;

/// <summary>
/// Protocol endpoints and trusted-origin checks for Sign In With ChatGPT (OpenAI OAuth).
/// </summary>
internal static class OpenAiProtocol
{
    internal const string Issuer = "https://auth.openai.com";
    internal const string Resource = "https://api.openai.com/v1";
    internal const string AuthorizeEndpoint = Issuer + "/api/accounts/authorize";
    internal const string TokenEndpoint = Issuer + "/api/accounts/oauth/token";
    internal const string DiscoveryEndpoint = Issuer + "/.well-known/openid-configuration";
    internal const string JwksEndpoint = Issuer + "/.well-known/jwks.json";
    internal const string Scopes = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";
    internal const string DynamicClientId = "dynamic_agent_client";

    internal static void ValidateAuthDestination(Uri uri)
    {
        if (uri.Scheme != "https" ||
            uri.Host != "auth.openai.com" ||
            uri.Port != 443 ||
            uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0)
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.Configuration, "untrusted_auth_destination"));
        }
    }
}

/// <summary>
/// Maps OpenAI OAuth and Responses API errors into sanitized <see cref="AuthenticationFailure"/> values.
/// </summary>
internal static class ChatGptErrors
{
    public static AuthenticationFailure FromBody(HttpStatusCode status, ReadOnlySpan<byte> body, string? requestId = null)
    {
        var code = $"http_{(int)status}";
        string? parameter = null;
        string? detail = null;
        var shape = "non_json";
        try
        {
            var reader = new Utf8JsonReader(body);
            if (!reader.Read()) throw new JsonException();

            if (reader.TokenType == JsonTokenType.StartObject)
            {
                var response = JsonSerializer.Deserialize(body, OpenAiJsonContext.Default.ErrorResponse);
                shape = "object";
                if (response?.Error is { } error)
                {
                    shape = error.IsObject ? "error_object" : "oauth_error";
                    code = SafeDiagnostics.Identifier(error.Code) ?? SafeDiagnostics.Identifier(error.Type) ?? code;
                    parameter = SafeDiagnostics.Identifier(error.Parameter);
                    detail = SafeDiagnostics.Message(error.Message);
                }
                else if (response?.HasDetail == true)
                {
                    shape = "detail";
                }
            }
            else
            {
                reader.Skip();
                if (reader.Read()) throw new JsonException();
                shape = "json";
            }
        }
        catch (JsonException)
        {
        }

        return FromCode(code, status, requestId, parameter, shape, detail);
    }

    public static AuthenticationFailure FromCode(
        string? code,
        HttpStatusCode? status = null,
        string? requestId = null,
        string? parameter = null,
        string? bodyShape = null,
        string? detail = null
    )
    {
        code = SafeDiagnostics.Identifier(code) ?? "unknown_error";
        var recovery = code switch
        {
            "invalid_grant" or "invalid_refresh_token" or "token_expired" or "refresh_token_expired" or
                "refresh_token_invalidated" or "refresh_token_reused" => AuthenticationRecovery.SignIn,
            "invalid_client" => AuthenticationRecovery.Configuration,
            "subscription_sharing_usage_limit_exceeded" => AuthenticationRecovery.UsageLimit,
            "subscription_sharing_user_not_eligible" => AuthenticationRecovery.Ineligible,
            "subscription_sharing_unsupported_capability" => AuthenticationRecovery.UnsupportedCapability,
            "subscription_sharing_route_not_supported" or "chatpass_v2_scope_not_authorized" or
                "chatpass_v2_invalid_authorization_context" => AuthenticationRecovery.PermissionDenied,
            "subscription_sharing_invalid_user" => AuthenticationRecovery.PermissionDenied,
            _ when status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => AuthenticationRecovery.PermissionDenied,
            _ => AuthenticationRecovery.RetryLater
        };

        return new AuthenticationFailure(
            recovery,
            code,
            status,
            SafeDiagnostics.Identifier(requestId),
            SafeDiagnostics.Identifier(parameter),
            bodyShape,
            Detail: SafeDiagnostics.Message(detail));
    }
}

internal sealed class ErrorResponse
{
    [JsonPropertyName("error")]
    public ProviderError? Error { get; init; }

    [JsonPropertyName("detail")]
    [JsonConverter(typeof(ErrorDetailPresenceJsonConverter))]
    public bool HasDetail { get; init; }
}

[JsonConverter(typeof(ProviderErrorJsonConverter))]
internal sealed class ProviderError
{
    public string? Code { get; init; }

    public string? Type { get; init; }

    public string? Parameter { get; init; }

    public string? Message { get; init; }

    public bool IsObject { get; init; }
}

internal sealed class ProviderErrorDetails
{
    [JsonPropertyName("code")]
    [JsonConverter(typeof(OptionalErrorStringJsonConverter))]
    public string? Code { get; init; }

    [JsonPropertyName("type")]
    [JsonConverter(typeof(OptionalErrorStringJsonConverter))]
    public string? Type { get; init; }

    [JsonPropertyName("param")]
    [JsonConverter(typeof(OptionalErrorStringJsonConverter))]
    public string? Parameter { get; init; }

    [JsonPropertyName("message")]
    [JsonConverter(typeof(OptionalErrorStringJsonConverter))]
    public string? Message { get; init; }
}

internal sealed class ProviderErrorJsonConverter : JsonConverter<ProviderError>
{
    public override bool HandleNull => true;

    public override ProviderError Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return new ProviderError { Code = reader.GetString() };
            case JsonTokenType.StartObject:
            {
                var details = JsonSerializer.Deserialize(ref reader, OpenAiJsonContext.Default.ProviderErrorDetails);
                return new ProviderError
                {
                    Code = details?.Code,
                    Type = details?.Type,
                    Parameter = details?.Parameter,
                    Message = details?.Message,
                    IsObject = true
                };
            }
            default:
                reader.Skip();
                return new ProviderError();
        }
    }

    public override void Write(Utf8JsonWriter writer, ProviderError value, JsonSerializerOptions options) =>
        throw new NotSupportedException("Provider errors are deserialization-only diagnostics.");
}

internal sealed class OptionalErrorStringJsonConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

internal sealed class ErrorDetailPresenceJsonConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        reader.Skip();
        return true;
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
        throw new NotSupportedException("Provider error details are not retained.");
}
