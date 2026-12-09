using System.Text.Json;
using System.Text.Json.Serialization;
using Everywhere.Authentication;

namespace Everywhere.Mods.OpenAIOAuth.Auth;

/// <summary>
/// Verified OIDC identity claims stored for an account without retaining identity tokens or nonces.
/// </summary>
internal sealed record ChatGptIdentity(string Issuer, string ClientId, string Subject, string? Email, string? Name);

/// <summary>
/// Token-free account snapshot projected from an in-memory session and registration index.
/// </summary>
internal sealed record ChatGptProfile(
    Guid Id,
    string ClientId,
    ChatGptIdentity? Identity,
    bool Connected,
    bool CanUseChatGptPlan,
    long Lifetime,
    CredentialPersistence Persistence,
    AuthenticationFailure? Failure
);

/// <summary>
/// Parameters controlling new sign-in versus reauthorization of an existing registration.
/// </summary>
internal sealed record ChatGptSignInOptions(Guid? ProfileId = null, bool RequestConsent = false);

internal sealed class ProfileRegistry
{
    public int SchemaVersion { get; set; } = 1;

    public string HostId { get; set; } = string.Empty;

    public List<Registration> Registrations { get; set; } = [];
}

internal sealed class Registration
{
    public Guid Id { get; set; }

    public string ClientId { get; set; } = string.Empty;

    public ChatGptIdentity? Identity { get; set; }
}

internal sealed class GrantMetadata
{
    public required ChatGptIdentity Identity { get; init; }

    public required string OriginalNonce { get; init; }

    public string[] Audiences { get; init; } = [];

    public string? AuthorizedParty { get; init; }

    public long? AuthenticationTime { get; init; }

    public string[] Scopes { get; init; } = [];

    public JsonElement? EarliestRefreshAt { get; init; }
}

internal sealed class TokenResponse
{
    [JsonPropertyName("access_token")]
    public string? AccessToken { get; init; }

    [JsonPropertyName("refresh_token")]
    public string? RefreshToken { get; init; }

    [JsonPropertyName("id_token")]
    public string? IdToken { get; init; }

    [JsonPropertyName("token_type")]
    public string? TokenType { get; init; }

    [JsonPropertyName("expires_in")]
    public long? ExpiresIn { get; init; }

    [JsonPropertyName("scope")]
    public string? Scope { get; init; }

    [JsonPropertyName("earliest_refresh_at")]
    public JsonElement? EarliestRefreshAt { get; init; }
}

internal sealed class OidcDiscoveryDocument
{
    [JsonPropertyName("issuer")]
    public string? Issuer { get; init; }

    [JsonPropertyName("jwks_uri")]
    public string? JwksUri { get; init; }

    [JsonPropertyName("revocation_endpoint")]
    public string? RevocationEndpoint { get; init; }
}

internal sealed class JsonWebKeySetDocument
{
    [JsonPropertyName("keys")]
    public JsonWebKeyDocument[] Keys { get; init; } = [];
}

internal sealed class JsonWebKeyDocument
{
    [JsonPropertyName("kty")]
    public string? KeyType { get; init; }

    [JsonPropertyName("use")]
    public string? Use { get; init; }

    [JsonPropertyName("alg")]
    public string? Algorithm { get; init; }

    [JsonPropertyName("kid")]
    public string? KeyId { get; init; }

    [JsonPropertyName("n")]
    public string? Modulus { get; init; }

    [JsonPropertyName("e")]
    public string? Exponent { get; init; }
}

internal sealed class JwtHeaderDocument
{
    [JsonPropertyName("alg")]
    public string? Algorithm { get; init; }

    [JsonPropertyName("kid")]
    public string? KeyId { get; init; }
}

[JsonSerializable(typeof(ProfileRegistry))]
[JsonSerializable(typeof(GrantMetadata))]
[JsonSerializable(typeof(TokenResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(ProviderErrorDetails))]
[JsonSerializable(typeof(OidcDiscoveryDocument))]
[JsonSerializable(typeof(JsonWebKeySetDocument))]
[JsonSerializable(typeof(JwtHeaderDocument))]
internal partial class OpenAiJsonContext : JsonSerializerContext;
