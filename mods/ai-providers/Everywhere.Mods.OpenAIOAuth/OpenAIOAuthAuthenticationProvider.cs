using Everywhere.AI;
using Everywhere.Authentication;
using Everywhere.Common;
using Everywhere.Extensions;
using Everywhere.Harness;
using Everywhere.I18N;
using Everywhere.Mods.OpenAIOAuth.Auth;
using Everywhere.Mods.OpenAIOAuth.Inference;
using Tabler.Avalonia;
using ModLocaleKey = Everywhere.Mods.OpenAIOAuth.I18N.LocaleKey;

namespace Everywhere.Mods.OpenAIOAuth;

/// <summary>
/// Exposes ChatGPT OAuth multi-account management and endpoint-scoped bearer transport wrapping
/// to the Everywhere host via <see cref="IAuthenticationProvider"/>.
/// </summary>
internal sealed class OpenAIOAuthAuthenticationProvider : IAuthenticationProvider, IAccountModelCatalogProvider, IDisposable
{
    private static readonly ColoredIcon OpenAiIcon = new(ColoredIconType.Tabler) { Kind = TablerIconKind.BrandOpenai };

    private readonly ChatGptAuthenticationClient _authentication;
    private readonly ChatGptModelCatalogClient _catalogClient;

    public OpenAIOAuthAuthenticationProvider(
        ChatGptAuthenticationClient authentication,
        ChatGptModelCatalogClient catalogClient)
    {
        _authentication = authentication;
        _catalogClient = catalogClient;
        _authentication.ProfilesChanged += HandleProfilesChanged;
    }

    /// <inheritdoc />
    public string Id => OpenAIOAuthMod.ModId;

    /// <inheritdoc />
    public IDynamicLocaleKey DisplayNameKey { get; } = new DynamicLocaleKey(ModLocaleKey.Provider_DisplayName);

    /// <inheritdoc />
    public IDynamicLocaleKey DescriptionKey { get; } = new DynamicLocaleKey(ModLocaleKey.Provider_Description);

    /// <inheritdoc />
    public ColoredIcon Icon => OpenAiIcon;

    /// <inheritdoc />
    public bool SupportsCustomRequestHeaders => false;

    /// <inheritdoc />
    public bool SupportsSamplingParameters => false;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public event EventHandler? CatalogChanged
    {
        add => _catalogClient.CatalogChanged += value;
        remove => _catalogClient.CatalogChanged -= value;
    }

    /// <inheritdoc />
    public AccountModelCatalogState GetCatalog(string? accountId) =>
        _catalogClient.GetCatalog(accountId);

    /// <inheritdoc />
    public Task RefreshCatalogAsync(string? accountId, CancellationToken cancellationToken = default) =>
        _catalogClient.RefreshCatalogAsync(accountId, cancellationToken);

    /// <inheritdoc />
    public IReadOnlyList<AuthenticationAccountInfo> ListAccounts() =>
        [.. _authentication.ListProfiles().Select(ProjectAccountInfo)];

    /// <inheritdoc />
    public async Task<AuthenticationAccountInfo?> SignInAsync(CancellationToken cancellationToken = default)
    {
        var profile = await _authentication
            .SignInAsync(new ChatGptSignInOptions(ProfileId: null, RequestConsent: false), cancellationToken)
            .ConfigureAwait(false);
        if (profile is { Connected: true, CanUseChatGptPlan: true })
        {
            _catalogClient
                .RefreshCatalogAsync(profile.Id.ToString("D"), CancellationToken.None)
                .Detach(IExceptionHandler.DangerouslyIgnoreAllException);
        }
        return ProjectAccountInfo(profile);
    }

    /// <inheritdoc />
    public async Task<AuthenticationAccountInfo?> ReauthorizeAsync(
        string accountId,
        CancellationToken cancellationToken = default
    )
    {
        if (!Guid.TryParse(accountId, out var profileId))
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.SignIn, "profile_unavailable"));
        }

        var existing = _authentication.ListProfiles().SingleOrDefault(p => p.Id == profileId);
        var requestConsent = existing is { Connected: true, CanUseChatGptPlan: false };
        var profile = await _authentication
            .SignInAsync(new ChatGptSignInOptions(profileId, requestConsent), cancellationToken)
            .ConfigureAwait(false);
        if (profile is { Connected: true, CanUseChatGptPlan: true })
        {
            _catalogClient
                .RefreshCatalogAsync(profile.Id.ToString("D"), CancellationToken.None)
                .Detach(IExceptionHandler.DangerouslyIgnoreAllException);
        }
        return ProjectAccountInfo(profile);
    }

    /// <inheritdoc />
    public Task SignOutAsync(string accountId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(accountId, out var profileId))
        {
            return Task.CompletedTask;
        }

        return _authentication.ForgetProfileAsync(profileId, cancellationToken);
    }

    /// <inheritdoc />
    public bool SupportsEndpoint(ModelProviderSchema schema, string? endpoint)
    {
        if (schema != ModelProviderSchema.OpenAIResponses || string.IsNullOrWhiteSpace(endpoint))
        {
            return false;
        }

        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        return uri.Scheme == "https" &&
            string.Equals(uri.Host, "api.openai.com", StringComparison.OrdinalIgnoreCase) &&
            uri is { Port: 443, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 } &&
            string.Equals(path, "/v1", StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public HttpMessageHandler CreateHttpHandler(ExternalAuthentication authentication, HttpMessageHandler innerHandler)
    {
        if (!Guid.TryParse(authentication.AccountId, out var profileId) ||
            !_authentication.TryGetSessionBinding(profileId, out var session, out var expectedLifetime))
        {
            throw new HandledChatException.AuthenticationFailure.LoginRequired(
                new AuthenticationException(new AuthenticationFailure(AuthenticationRecovery.SignIn, "profile_unavailable")),
                new DynamicLocaleKey(ModLocaleKey.Error_SignInRequired));
        }

        var profile = _authentication.ListProfiles().SingleOrDefault(p => p.Id == profileId);
        if (profile is null || !profile.Connected)
        {
            throw new HandledChatException.AuthenticationFailure.LoginRequired(
                new AuthenticationException(new AuthenticationFailure(AuthenticationRecovery.SignIn, "profile_unavailable")),
                new DynamicLocaleKey(ModLocaleKey.Error_SignInRequired));
        }

        if (!profile.CanUseChatGptPlan)
        {
            throw new HandledChatException.PermissionDenied(
                new AuthenticationException(new AuthenticationFailure(AuthenticationRecovery.RequestConsent, "plan_use_not_granted")),
                new DynamicLocaleKey(ModLocaleKey.Error_ConsentRequired));
        }

        return new ChatGptResourceHandler
        {
            InnerHandler = new ChatGptAuthenticationHttpHandler(session, expectedLifetime, allowBodyReplay: true)
            {
                InnerHandler = innerHandler
            }
        };
    }

    /// <inheritdoc />
    public void EnrichExceptionEvidence(ChatExceptionEvidence evidence)
    {
        ChatExceptionEvidenceExtractor.ExtractOpenAI(evidence);
        if (FindFailure(evidence) is not { } failure) return;

        evidence.StatusCode = failure.Status;
        evidence.ErrorCode = failure.Code;
        evidence.RequestId = failure.RequestId;
        evidence.Parameter = failure.Parameter;
        if (!string.IsNullOrWhiteSpace(failure.Detail))
        {
            evidence.ErrorMessage = failure.Detail;
        }
    }

    /// <inheritdoc />
    public HandledChatException? NormalizeException(ChatExceptionEvidence evidence)
    {
        if (FindFailure(evidence) is not { } failure) return null;

        var original = evidence.OriginalException;
        if (failure.ExchangeOutcome == TokenExchangeOutcome.Unknown)
        {
            return new HandledChatException.AuthenticationFailure.LoginRequired(
                original,
                new DynamicLocaleKey(ModLocaleKey.Error_SignInRequired));
        }

        return failure.Recovery switch
        {
            AuthenticationRecovery.SignIn => new HandledChatException.AuthenticationFailure.LoginRequired(
                original,
                new DynamicLocaleKey(ModLocaleKey.Error_SignInRequired)),
            AuthenticationRecovery.RequestConsent => new HandledChatException.PermissionDenied(
                original,
                new DynamicLocaleKey(ModLocaleKey.Error_ConsentRequired)),
            AuthenticationRecovery.Configuration => new HandledChatException.InvalidConfiguration(original),
            AuthenticationRecovery.UnsupportedCapability => new HandledChatException.UnsupportedCapability(
                original,
                new DynamicLocaleKey(ModLocaleKey.Error_UnsupportedCapability)),
            AuthenticationRecovery.Ineligible => new HandledChatException.PermissionDenied(
                original,
                new DynamicLocaleKey(ModLocaleKey.Error_Ineligible)),
            AuthenticationRecovery.PermissionDenied => new HandledChatException.PermissionDenied(
                original,
                new DynamicLocaleKey(ModLocaleKey.Error_PermissionDenied)),
            AuthenticationRecovery.UsageLimit => new HandledChatException.QuotaExceeded(
                original,
                new DynamicLocaleKey(ModLocaleKey.Error_UsageLimit)),
            AuthenticationRecovery.Storage => new HandledChatException.AuthenticationFailure(original),
            _ => failure.Code switch
            {
                "response_truncated" or "response_transport_failed" => new HandledChatException.NetworkError(original),
                "response_stream_failed" => new HandledChatException.InvalidResponse(original),
                "response_incomplete" => new HandledChatException.InvalidResponse.Incomplete(original),
                _ => null
            }
        };
    }

    private static AuthenticationFailure? FindFailure(ChatExceptionEvidence evidence) =>
        EnumerateCauses(evidence.OriginalException)
            .OfType<AuthenticationException>()
            .FirstOrDefault()
            ?.Failure;

    private static IEnumerable<Exception> EnumerateCauses(Exception? root)
    {
        if (root is null)
        {
            yield break;
        }

        var pending = new Queue<Exception>();
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        pending.Enqueue(root);

        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            if (!visited.Add(current))
            {
                continue;
            }

            yield return current;

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    pending.Enqueue(inner);
                }
            }
            else if (current.InnerException is { } inner)
            {
                pending.Enqueue(inner);
            }
        }
    }

    private static AuthenticationAccountInfo ProjectAccountInfo(ChatGptProfile profile)
    {
        var displayName = !string.IsNullOrWhiteSpace(profile.Identity?.Name)
            ? profile.Identity.Name
            : !string.IsNullOrWhiteSpace(profile.Identity?.Email)
                ? profile.Identity.Email
                : profile.Id.ToString("D");

        string? secondary = null;
        if (!string.IsNullOrWhiteSpace(profile.Identity?.Email) &&
            !string.Equals(displayName, profile.Identity.Email, StringComparison.OrdinalIgnoreCase))
        {
            secondary = profile.Identity.Email;
        }

        AuthenticationAccountStatus status;
        IDynamicLocaleKey? statusMessage = null;
        if (!profile.Connected)
        {
            status = profile.Failure?.Recovery == AuthenticationRecovery.Storage
                ? AuthenticationAccountStatus.Error
                : AuthenticationAccountStatus.SignInRequired;
            if (status == AuthenticationAccountStatus.SignInRequired)
            {
                statusMessage = new DynamicLocaleKey(ModLocaleKey.Error_SignInRequired);
            }
        }
        else if (!profile.CanUseChatGptPlan)
        {
            status = AuthenticationAccountStatus.SignInRequired;
            statusMessage = new DynamicLocaleKey(ModLocaleKey.Error_ConsentRequired);
        }
        else
        {
            status = AuthenticationAccountStatus.Connected;
        }

        return new AuthenticationAccountInfo(
            profile.Id.ToString("D"),
            displayName,
            secondary,
            status,
            statusMessage);
    }

    private void HandleProfilesChanged(object? sender, EventArgs e) =>
        Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        _authentication.ProfilesChanged -= HandleProfilesChanged;
    }
}
