using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Everywhere.Authentication;

namespace Everywhere.Mods.OpenAIOAuth.Auth;

/// <summary>
/// Validates RS256 OIDC ID tokens strictly against OpenAI's trusted discovery and JWKS endpoints
/// using only BCL cryptography and source-generated <see cref="System.Text.Json"/>.
/// </summary>
internal sealed class OpenAiIdentityValidator(HttpClient client)
{
    private const int MaximumTokenSizeBytes = 131_072;
    private const int MaximumMetadataBytes = 524_288;

    private readonly SemaphoreSlim _metadataLock = new(1, 1);
    private OidcDiscoveryDocument? _discovery;
    private JsonWebKeySetDocument? _jwks;
    private DateTimeOffset _jwksFetchedAt;

    /// <summary>
    /// Resolves the revocation endpoint from trusted discovery metadata and validates its origin.
    /// </summary>
    internal async Task<Uri> GetRevocationEndpointAsync(CancellationToken cancellationToken)
    {
        var discovery = await GetDiscoveryAsync(cancellationToken).ConfigureAwait(false);
        if (!Uri.TryCreate(discovery.RevocationEndpoint, UriKind.Absolute, out var uri))
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.Configuration, "revocation_endpoint_missing"));
        }

        OpenAiProtocol.ValidateAuthDestination(uri);
        return uri;
    }

    /// <summary>
    /// Verifies the signed OIDC ID token and binds identity continuity across refreshes.
    /// </summary>
    internal async Task<GrantMetadata> ValidateAsync(
        string token,
        string clientId,
        string nonce,
        GrantMetadata? original,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrEmpty(token) || Encoding.UTF8.GetByteCount(token) > MaximumTokenSizeBytes)
        {
            throw InvalidIdentity();
        }

        var parts = token.Split('.');
        if (parts.Length != 3 ||
            parts[0].Length == 0 ||
            parts[1].Length == 0 ||
            parts[2].Length == 0)
        {
            throw InvalidIdentity();
        }

        JwtHeaderDocument? header;
        byte[] payloadBytes;
        byte[] signatureBytes;
        try
        {
            var headerBytes = Base64Url.DecodeFromChars(parts[0]);
            payloadBytes = Base64Url.DecodeFromChars(parts[1]);
            signatureBytes = Base64Url.DecodeFromChars(parts[2]);
            header = JsonSerializer.Deserialize(headerBytes, OpenAiJsonContext.Default.JwtHeaderDocument);
        }
        catch
        {
            throw InvalidIdentity();
        }

        if (header is null ||
            !string.Equals(header.Algorithm, "RS256", StringComparison.Ordinal))
        {
            throw InvalidIdentity();
        }

        await GetDiscoveryAsync(cancellationToken).ConfigureAwait(false);
        var jwks = await GetJwksAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);

        var signedBytes = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        if (!VerifyWithJwks(jwks, header.KeyId, signedBytes, signatureBytes))
        {
            // Refresh JWKS once on key rotation / unknown kid.
            jwks = await GetJwksAsync(forceRefresh: true, cancellationToken).ConfigureAwait(false);
            if (!VerifyWithJwks(jwks, header.KeyId, signedBytes, signatureBytes))
            {
                throw InvalidIdentity();
            }
        }

        return ValidateClaims(payloadBytes, clientId, nonce, original);
    }

    private static GrantMetadata ValidateClaims(
        ReadOnlyMemory<byte> payloadBytes,
        string clientId,
        string nonce,
        GrantMetadata? original
    )
    {
        string? issuer = null;
        string? subject = null;
        string? email = null;
        string? name = null;
        string? authorizedParty = null;
        string? returnedNonce = null;
        var hasNonce = false;
        long? issuedAt = null;
        long? expiresAt = null;
        long? notBefore = null;
        long? authTime = null;
        List<string>? audienceList = null;

        try
        {
            using var doc = JsonDocument.Parse(payloadBytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw InvalidIdentity();
            }

            if (root.TryGetProperty("iss", out var issEl) && issEl.ValueKind == JsonValueKind.String)
                issuer = issEl.GetString();

            if (root.TryGetProperty("sub", out var subEl) && subEl.ValueKind == JsonValueKind.String)
                subject = subEl.GetString();

            if (root.TryGetProperty("email", out var emailEl) && emailEl.ValueKind == JsonValueKind.String)
                email = emailEl.GetString();

            if (root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                name = nameEl.GetString();

            if (root.TryGetProperty("azp", out var azpEl) && azpEl.ValueKind == JsonValueKind.String)
                authorizedParty = azpEl.GetString();

            if (root.TryGetProperty("nonce", out var nonceEl))
            {
                hasNonce = true;
                if (nonceEl.ValueKind == JsonValueKind.String)
                {
                    returnedNonce = nonceEl.GetString();
                }
            }

            if (root.TryGetProperty("exp", out var expEl) && expEl.TryGetInt64(out var expVal))
                expiresAt = expVal;

            if (root.TryGetProperty("iat", out var iatEl) && iatEl.TryGetInt64(out var iatVal))
                issuedAt = iatVal;

            if (root.TryGetProperty("nbf", out var nbfEl) && nbfEl.TryGetInt64(out var nbfVal))
                notBefore = nbfVal;

            if (root.TryGetProperty("auth_time", out var authTimeEl) && authTimeEl.TryGetInt64(out var authTimeVal))
                authTime = authTimeVal;

            if (root.TryGetProperty("aud", out var audEl))
            {
                if (audEl.ValueKind == JsonValueKind.String)
                {
                    if (audEl.GetString() is { Length: > 0 } singleAud)
                    {
                        audienceList = [singleAud];
                    }
                }
                else if (audEl.ValueKind == JsonValueKind.Array)
                {
                    audienceList = [];
                    foreach (var item in audEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
                        {
                            audienceList.Add(s);
                        }
                    }
                }
            }
        }
        catch (AuthenticationException)
        {
            throw;
        }
        catch
        {
            throw InvalidIdentity();
        }

        const long clockSkewSeconds = 300;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (issuer != OpenAiProtocol.Issuer ||
            string.IsNullOrEmpty(subject) ||
            audienceList is null ||
            !audienceList.Contains(clientId, StringComparer.Ordinal) ||
            expiresAt is null ||
            expiresAt.Value <= now - clockSkewSeconds ||
            issuedAt is null ||
            issuedAt.Value > now + clockSkewSeconds ||
            (notBefore is not null && notBefore.Value > now + clockSkewSeconds))
        {
            throw InvalidIdentity();
        }

        if ((original is null && !hasNonce) ||
            (hasNonce && (returnedNonce is null || !AuthorizationAttempt.FixedEquals(nonce, returnedNonce))))
        {
            throw InvalidIdentity();
        }

        var audiences = audienceList.Order(StringComparer.Ordinal).ToArray();
        if ((audiences.Length > 1 && authorizedParty != clientId) ||
            (authorizedParty is not null && authorizedParty != clientId))
        {
            throw InvalidIdentity();
        }

        if (original is not null &&
            (subject != original.Identity.Subject ||
                issuer != original.Identity.Issuer ||
                !audiences.SequenceEqual(original.Audiences, StringComparer.Ordinal) ||
                authorizedParty != original.AuthorizedParty ||
                (authTime is not null && original.AuthenticationTime != authTime.Value)))
        {
            throw InvalidIdentity();
        }

        return new GrantMetadata
        {
            Identity = new ChatGptIdentity(OpenAiProtocol.Issuer, clientId, subject, email, name),
            OriginalNonce = nonce,
            Audiences = audiences,
            AuthorizedParty = authorizedParty,
            AuthenticationTime = authTime ?? original?.AuthenticationTime
        };
    }

    private static bool VerifyWithJwks(
        JsonWebKeySetDocument jwks,
        string? kid,
        ReadOnlySpan<byte> signedBytes,
        ReadOnlySpan<byte> signatureBytes
    )
    {
        foreach (var jwk in jwks.Keys)
        {
            if (!string.Equals(jwk.KeyType, "RSA", StringComparison.Ordinal))
                continue;
            if (jwk.Use is not null && !string.Equals(jwk.Use, "sig", StringComparison.Ordinal))
                continue;
            if (jwk.Algorithm is not null && !string.Equals(jwk.Algorithm, "RS256", StringComparison.Ordinal))
                continue;
            if (!string.IsNullOrEmpty(kid) && !string.Equals(jwk.KeyId, kid, StringComparison.Ordinal))
                continue;
            if (string.IsNullOrEmpty(jwk.Modulus) || string.IsNullOrEmpty(jwk.Exponent))
                continue;

            try
            {
                var parameters = new RSAParameters
                {
                    Modulus = Base64Url.DecodeFromChars(jwk.Modulus),
                    Exponent = Base64Url.DecodeFromChars(jwk.Exponent)
                };

                using var rsa = RSA.Create();
                rsa.ImportParameters(parameters);
                if (rsa.VerifyData(signedBytes, signatureBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                {
                    return true;
                }
            }
            catch
            {
                // Continue trying remaining candidates.
            }
        }

        return false;
    }

    private async Task<OidcDiscoveryDocument> GetDiscoveryAsync(CancellationToken cancellationToken)
    {
        await _metadataLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_discovery is not null)
            {
                return _discovery;
            }

            var bytes = await FetchTrustedDocumentAsync(OpenAiProtocol.DiscoveryEndpoint, cancellationToken).ConfigureAwait(false);
            var discovery = JsonSerializer.Deserialize(bytes, OpenAiJsonContext.Default.OidcDiscoveryDocument);
            if (discovery is null ||
                discovery.Issuer != OpenAiProtocol.Issuer ||
                discovery.JwksUri != OpenAiProtocol.JwksEndpoint)
            {
                throw InvalidIdentity();
            }

            _discovery = discovery;
            return discovery;
        }
        finally
        {
            _metadataLock.Release();
        }
    }

    private async Task<JsonWebKeySetDocument> GetJwksAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        await _metadataLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh &&
                _jwks is not null &&
                DateTimeOffset.UtcNow - _jwksFetchedAt < TimeSpan.FromHours(1))
            {
                return _jwks;
            }

            var bytes = await FetchTrustedDocumentAsync(OpenAiProtocol.JwksEndpoint, cancellationToken).ConfigureAwait(false);
            var jwks = JsonSerializer.Deserialize(bytes, OpenAiJsonContext.Default.JsonWebKeySetDocument);
            if (jwks?.Keys is null || jwks.Keys.Length == 0)
            {
                throw InvalidIdentity();
            }

            _jwks = jwks;
            _jwksFetchedAt = DateTimeOffset.UtcNow;
            return jwks;
        }
        finally
        {
            _metadataLock.Release();
        }
    }

    private async Task<byte[]> FetchTrustedDocumentAsync(string address, CancellationToken cancellationToken)
    {
        if (address is not (OpenAiProtocol.DiscoveryEndpoint or OpenAiProtocol.JwksEndpoint))
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.Configuration, "untrusted_identity_document"));
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw InvalidIdentity();
        }

        if (response.Content.Headers.ContentLength > MaximumMetadataBytes)
        {
            throw InvalidIdentity();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) return ms.ToArray();
            if (ms.Length + read > MaximumMetadataBytes) throw InvalidIdentity();
            ms.Write(buffer, 0, read);
        }
    }

    private static AuthenticationException InvalidIdentity() =>
        new(new AuthenticationFailure(AuthenticationRecovery.SignIn, "id_token_validation_failed"));
}
