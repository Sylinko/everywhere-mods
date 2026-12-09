using System.Net;
using System.Text.Json;
using Everywhere.Authentication;

namespace Everywhere.Mods.OpenAIOAuth.Auth;

/// <summary>
/// Implements OpenAI OAuth token exchange, rotating refresh-token renewal, identity continuity,
/// and revocation for a single registration.
/// </summary>
internal sealed class ChatGptSession(
    ICredentialPersistence store,
    HttpClient transport,
    OpenAiIdentityValidator identity,
    string clientId
)
    : AuthenticationSession(store, TimeSpan.FromSeconds(10))
{
    /// <inheritdoc />
    protected override bool UsesRotatingRefreshTokens => true;

    internal async Task<(TokenCredentials Credentials, ChatGptIdentity Identity)> ExchangeCodeAsync(
        string code,
        AuthorizationAttempt attempt,
        ChatGptIdentity? previousIdentity,
        CancellationToken cancellationToken
    )
    {
        var (response, receivedAt) = await RequestTokenAsync(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["client_id"] = clientId,
                    ["code"] = code,
                    ["code_verifier"] = attempt.Verifier,
                    ["redirect_uri"] = attempt.RedirectUri.AbsoluteUri,
                    ["resource"] = OpenAiProtocol.Resource
                },
                cancellationToken)
            .ConfigureAwait(false);

        try
        {
            if (response.IdToken is not { Length: > 0 })
            {
                throw MalformedGrant();
            }

            var verified = await identity.ValidateAsync(response.IdToken, clientId, attempt.Nonce, null, cancellationToken).ConfigureAwait(false);
            if (previousIdentity is { } previous &&
                (previous.Subject != verified.Identity.Subject || previous.Issuer != verified.Identity.Issuer))
            {
                throw new AuthenticationException(
                    new AuthenticationFailure(AuthenticationRecovery.SignIn, "profile_identity_mismatch"));
            }

            return (Normalize(response, verified, null, receivedAt), verified.Identity);
        }
        catch (AuthenticationException ex)
        {
            throw new AuthenticationException(ex.Failure with { ExchangeOutcome = TokenExchangeOutcome.Unknown });
        }
        catch
        {
            throw new AuthenticationException(
                new AuthenticationFailure(
                    AuthenticationRecovery.SignIn,
                    "id_token_validation_failed",
                    ExchangeOutcome: TokenExchangeOutcome.Unknown));
        }
    }

    /// <inheritdoc />
    protected override async Task<TokenCredentials> RefreshCoreAsync(
        TokenCredentials credentials,
        CancellationToken cancellationToken
    )
    {
        GrantMetadata original;
        try
        {
            original = ReadMetadata(credentials.Metadata) ?? throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.SignIn, "grant_metadata_missing"));
        }
        catch (AuthenticationException ex)
        {
            throw new AuthenticationException(ex.Failure with { ExchangeOutcome = TokenExchangeOutcome.NotDispatched });
        }

        var (response, receivedAt) = await RequestTokenAsync(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = credentials.RefreshToken,
                    ["client_id"] = clientId,
                    ["resource"] = OpenAiProtocol.Resource
                },
                cancellationToken)
            .ConfigureAwait(false);

        var verified = original;
        if (response.IdToken is { Length: > 0 } idToken)
        {
            try
            {
                verified = await identity.ValidateAsync(idToken, clientId, original.OriginalNonce, original, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                throw new AuthenticationException(
                    new AuthenticationFailure(
                        AuthenticationRecovery.SignIn,
                        "rotated_identity_invalid",
                        ExchangeOutcome: TokenExchangeOutcome.Unknown));
            }
        }

        return Normalize(response, verified, credentials, receivedAt);
    }

    /// <inheritdoc />
    protected override bool IsSuccessfulTokenResponse(HttpStatusCode status) => status == HttpStatusCode.OK;

    /// <inheritdoc />
    protected override AuthenticationFailure ClassifyTokenError(HttpStatusCode status, string? code, string? requestId) =>
        ChatGptErrors.FromCode(code ?? $"http_{(int)status}", status, requestId);

    private Task<(TokenResponse Response, DateTimeOffset ReceivedAt)> RequestTokenAsync(
        Dictionary<string, string> values,
        CancellationToken cancellationToken
    )
    {
        var request = new HttpRequestMessage(HttpMethod.Post, OpenAiProtocol.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(values)
        };
        return SendTokenRequestAsync(transport, request, OpenAiJsonContext.Default.TokenResponse, cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task<bool> RevokeCoreAsync(TokenCredentials credentials, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(credentials.RefreshToken)) return true;

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        bounded.CancelAfter(TimeSpan.FromSeconds(15));
        var endpoint = await identity.GetRevocationEndpointAsync(bounded.Token).ConfigureAwait(false);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Content = new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["token"] = credentials.RefreshToken,
                        ["token_type_hint"] = "refresh_token",
                        ["client_id"] = clientId
                    });
                var response = await SendAsync(transport, request, bounded.Token).ConfigureAwait(false);
                if (response.Status == HttpStatusCode.OK)
                {
                    return response.Body.Length == 0 && !credentials.RenewalPending;
                }

                if ((int)response.Status < 500)
                {
                    return false;
                }
            }
            catch (HttpRequestException)
            {
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250 * (1 << attempt)), bounded.Token).ConfigureAwait(false);
        }

        return false;
    }

    private static TokenCredentials Normalize(
        TokenResponse response,
        GrantMetadata identity,
        TokenCredentials? previous,
        DateTimeOffset receivedAt
    )
    {
        if (response.AccessToken is not { Length: > 0 } ||
            response.ExpiresIn is not (> 0 and <= 31_536_000) ||
            !string.Equals(response.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase))
        {
            throw MalformedGrant();
        }

        var old = ReadMetadata(previous?.Metadata);
        var scopes = response.Scope is { } scope
            ? [.. scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)]
            : old?.Scopes ?? [];
        if ((previous is not null || scopes.Contains("offline_access", StringComparer.Ordinal)) &&
            response.RefreshToken is not { Length: > 0 })
        {
            throw MalformedGrant();
        }

        var metadata = new GrantMetadata
        {
            Identity = identity.Identity,
            OriginalNonce = identity.OriginalNonce,
            Audiences = identity.Audiences,
            AuthorizedParty = identity.AuthorizedParty,
            AuthenticationTime = identity.AuthenticationTime,
            Scopes = scopes,
            EarliestRefreshAt = response.EarliestRefreshAt
        };
        return new TokenCredentials
        {
            AccessToken = response.AccessToken,
            RefreshToken = response.RefreshToken ?? string.Empty,
            IdToken = response.IdToken ?? previous?.IdToken,
            ExpiresAt = receivedAt.AddSeconds(response.ExpiresIn.Value),
            Metadata = JsonSerializer.Serialize(metadata, OpenAiJsonContext.Default.GrantMetadata)
        };
    }

    internal static GrantMetadata? ReadMetadata(string? json)
    {
        if (json is null) return null;

        try
        {
            var metadata = JsonSerializer.Deserialize(json, OpenAiJsonContext.Default.GrantMetadata);
            if (metadata?.Identity is null ||
                string.IsNullOrEmpty(metadata.Identity.Subject) ||
                string.IsNullOrEmpty(metadata.OriginalNonce) ||
                metadata.Scopes is null ||
                metadata.Audiences is not { Length: > 0 })
            {
                throw new JsonException();
            }

            return metadata;
        }
        catch (JsonException)
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.Storage, "grant_metadata_invalid"));
        }
    }

    private static AuthenticationException MalformedGrant() =>
        new(
            new AuthenticationFailure(
                AuthenticationRecovery.RetryLater,
                "malformed_token_response",
                HttpStatusCode.OK,
                ExchangeOutcome: TokenExchangeOutcome.Unknown));
}
