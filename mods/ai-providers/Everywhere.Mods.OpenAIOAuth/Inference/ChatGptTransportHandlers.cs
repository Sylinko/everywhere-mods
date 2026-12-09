using Everywhere.Authentication;
using Everywhere.Mods.OpenAIOAuth.Auth;

namespace Everywhere.Mods.OpenAIOAuth.Inference;

/// <summary>
/// Wraps <see cref="AuthenticationSession"/> credentials with ChatGPT resource-endpoint restrictions,
/// plan-scope enforcement, header stripping, and bounded single-retry 401 recovery.
/// </summary>
internal sealed class ChatGptAuthenticationHttpHandler(
    AuthenticationSession session,
    long? expectedLifetime,
    bool allowBodyReplay
)
    : AuthenticationHttpHandler(session, expectedLifetime, allowBodyReplay)
{
    /// <inheritdoc />
    protected override void ValidateDestination(Uri? uri)
    {
        if (uri is null ||
            uri.Scheme != "https" ||
            uri.Host != "api.openai.com" ||
            uri.Port != 443 ||
            uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0)
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.PermissionDenied, "subscription_sharing_route_not_supported"));
        }
    }

    /// <inheritdoc />
    protected override void ApplyCredentials(HttpRequestMessage request, CredentialLease lease)
    {
        ChatGptAuthenticationClient.EnsureCanUsePlan(lease);

        request.Headers.Remove("OpenAI-Organization");
        request.Headers.Remove("OpenAI-Project");
        request.Headers.Remove("ew-device-id");
        request.Headers.Remove("Cookie");
        base.ApplyCredentials(request, lease);
    }

    /// <inheritdoc />
    protected override Exception CreateMissingSessionException() =>
        new AuthenticationException(new AuthenticationFailure(AuthenticationRecovery.SignIn, "profile_unavailable"));

    /// <inheritdoc />
    protected override bool ShouldRethrowRefreshFailure(AuthenticationException exception) =>
        exception.Failure.Recovery is
            AuthenticationRecovery.SignIn or
            AuthenticationRecovery.RequestConsent or
            AuthenticationRecovery.Storage;
}

/// <summary>
/// Enforces allowed resource routes, applies SIWC JSON rewriting prior to auth replay buffering,
/// and maps non-success HTTP bodies into sanitized <see cref="AuthenticationFailure"/>s.
/// </summary>
internal sealed class ChatGptResourceHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        ValidateResourceDestination(request);

        if (request.Method == HttpMethod.Post)
        {
            await ChatGptResponsesPolicy.ApplyAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var bytes = await ReadErrorAsync(response.Content, cancellationToken).ConfigureAwait(false);
            var requestId = response.Headers.TryGetValues("x-request-id", out var ids) ? ids.FirstOrDefault() : null;
            throw new AuthenticationException(ChatGptErrors.FromBody(response.StatusCode, bytes, requestId));
        }
    }

    internal static void ValidateResourceDestination(HttpRequestMessage request)
    {
        var uri = request.RequestUri;
        if (uri is null ||
            uri.Scheme != "https" ||
            uri.Host != "api.openai.com" ||
            uri.Port != 443 ||
            uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 ||
            !((request.Method == HttpMethod.Get && uri.AbsolutePath == "/v1/models") ||
                (request.Method == HttpMethod.Post && uri.AbsolutePath == "/v1/responses")))
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.PermissionDenied, "subscription_sharing_route_not_supported"));
        }
    }

    private static async Task<byte[]> ReadErrorAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > 262_144) return [];

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var bytes = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(bytes, cancellationToken).ConfigureAwait(false);
            if (read == 0) return output.ToArray();
            if (output.Length + read > 262_144) return [];
            output.Write(bytes, 0, read);
        }
    }
}
