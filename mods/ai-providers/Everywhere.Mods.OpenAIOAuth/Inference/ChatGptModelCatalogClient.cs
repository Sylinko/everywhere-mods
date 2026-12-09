using System.Text.Json;
using System.Text.Json.Serialization;
using Everywhere.AI;
using Everywhere.Authentication;
using Everywhere.Mods.OpenAIOAuth.Auth;

namespace Everywhere.Mods.OpenAIOAuth.Inference;

internal sealed record ChatGptModel(
    [property: JsonPropertyName("slug")] string Slug,
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("visibility")] string Visibility
);

internal sealed record ChatGptCatalog([property: JsonPropertyName("models")] ChatGptModel[] Models);

[JsonSerializable(typeof(ChatGptCatalog))]
internal partial class ChatGptCatalogJsonContext : JsonSerializerContext;

/// <summary>
/// Maintains per-account model catalogs fetched over authenticated <see cref="ChatGptSession"/> transports.
/// </summary>
internal sealed class ChatGptModelCatalogClient : IDisposable
{
    private const long MaximumCatalogBytes = 2_097_152;

    private readonly ChatGptAuthenticationClient _authentication;
    private readonly IAuthenticationHttpHandlerFactory _httpHandlerFactory;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, AccountCatalogEntry> _entries = [];
    private readonly Dictionary<Guid, Task> _inFlight = [];
    private bool _isDisposed;
    private bool _isShutdownCanceled;

    public ChatGptModelCatalogClient(
        ChatGptAuthenticationClient authentication,
        IAuthenticationHttpHandlerFactory httpHandlerFactory
    )
    {
        _authentication = authentication;
        _httpHandlerFactory = httpHandlerFactory;
        _authentication.ProfilesChanged += HandleProfilesChanged;
    }

    public event EventHandler? CatalogChanged;

    /// <summary>
    /// Returns the cached catalog state for <paramref name="accountId"/> without side effects or network I/O.
    /// </summary>
    public AccountModelCatalogState GetCatalog(string? accountId)
    {
        if (!Guid.TryParse(accountId, out var profileId) ||
            _authentication.ListProfiles().SingleOrDefault(p => p.Id == profileId) is not { } profile ||
            !profile.Connected ||
            !profile.CanUseChatGptPlan)
        {
            return new AccountModelCatalogState([], IsAuthoritative: false, IsSignInRequired: true);
        }

        lock (_gate)
        {
            var isRefreshing = _inFlight.ContainsKey(profileId);
            if (_entries.TryGetValue(profileId, out var entry) && entry.Lifetime == profile.Lifetime)
            {
                return entry.State with { IsRefreshing = isRefreshing };
            }

            return new AccountModelCatalogState([], IsAuthoritative: false, IsSignInRequired: false, IsRefreshing: isRefreshing);
        }
    }

    /// <summary>
    /// Fetches and caches the latest list-visible models for <paramref name="accountId"/>.
    /// </summary>
    public Task RefreshCatalogAsync(string? accountId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(accountId, out var profileId))
        {
            return Task.CompletedTask;
        }

        var profile = _authentication.ListProfiles().SingleOrDefault(p => p.Id == profileId);
        if (profile is null || !profile.Connected || !profile.CanUseChatGptPlan)
        {
            return Task.CompletedTask;
        }

        Task? refreshTask;
        var isOwner = false;
        lock (_gate)
        {
            if (_isDisposed)
            {
                return Task.CompletedTask;
            }

            if (!_inFlight.TryGetValue(profileId, out refreshTask))
            {
                refreshTask = RefreshCoreAsync(profileId, profile.Lifetime, _shutdown.Token);
                _inFlight[profileId] = refreshTask;
                isOwner = true;
            }
        }

        if (isOwner)
        {
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }

        return refreshTask.WaitAsync(cancellationToken);
    }

    private async Task RefreshCoreAsync(Guid profileId, long expectedLifetime, CancellationToken shutdownToken)
    {
        try
        {
            if (shutdownToken.IsCancellationRequested ||
                !_authentication.TryGetSessionBinding(profileId, out var session, out var currentLifetime) ||
                currentLifetime != expectedLifetime)
            {
                return;
            }

            using var handler = new ChatGptResourceHandler();
            handler.InnerHandler = new ChatGptAuthenticationHttpHandler(session, expectedLifetime, allowBodyReplay: false)
            {
                InnerHandler = _httpHandlerFactory.CreateHandler()
            };
            using var client = new HttpClient(handler, disposeHandler: false);
            client.Timeout = TimeSpan.FromSeconds(30);
            using var request = new HttpRequestMessage(HttpMethod.Get, OpenAiProtocol.Resource + "/models");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, shutdownToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength > MaximumCatalogBytes)
            {
                throw new AuthenticationException(
                    new AuthenticationFailure(AuthenticationRecovery.RetryLater, "model_catalog_invalid"));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(shutdownToken).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, shutdownToken).ConfigureAwait(false);
                if (read == 0) break;
                if (ms.Length + read > MaximumCatalogBytes)
                {
                    throw new AuthenticationException(
                        new AuthenticationFailure(AuthenticationRecovery.RetryLater, "model_catalog_invalid"));
                }

                ms.Write(buffer, 0, read);
            }

            var catalog = JsonSerializer.Deserialize(ms.GetBuffer().AsSpan(0, (int)ms.Length), ChatGptCatalogJsonContext.Default.ChatGptCatalog);
            if (catalog?.Models is null ||
                catalog.Models.Any(m => string.IsNullOrEmpty(m.Slug) || string.IsNullOrEmpty(m.DisplayName)))
            {
                throw new AuthenticationException(
                    new AuthenticationFailure(AuthenticationRecovery.RetryLater, "model_catalog_invalid"));
            }

            var visibleModels = catalog.Models
                .Where(m => string.Equals(m.Visibility, "list", StringComparison.Ordinal))
                .Select((m, index) => new AccountModelCatalogEntry(
                    m.Slug,
                    m.DisplayName,
                    new ModelDefinitionTemplate
                    {
                        ModelId = m.Slug,
                        Name = m.DisplayName,
                        IsDefault = index == 0,
                        SupportsToolCall = true,
                        InputModalities = Modalities.Text | Modalities.Image,
                        OutputModalities = Modalities.Text,
                        ContextLimit = 200_000,
                        OutputLimit = 32_768
                    }))
                .ToArray();

            var latestProfile = _authentication.ListProfiles().SingleOrDefault(p => p.Id == profileId);
            if (latestProfile is null || !latestProfile.Connected || latestProfile.Lifetime != expectedLifetime)
            {
                return;
            }

            lock (_gate)
            {
                if (_isDisposed)
                {
                    return;
                }

                _entries[profileId] = new AccountCatalogEntry
                {
                    Lifetime = expectedLifetime,
                    State = new AccountModelCatalogState(
                        visibleModels,
                        IsAuthoritative: true,
                        IsSignInRequired: false,
                        IsRefreshing: false)
                };
            }
        }
        finally
        {
            bool shouldDisposeShutdown;
            lock (_gate)
            {
                _inFlight.Remove(profileId);
                shouldDisposeShutdown = _isDisposed && _isShutdownCanceled && _inFlight.Count == 0;
            }

            if (shouldDisposeShutdown)
            {
                _shutdown.Dispose();
            }

            if (!shutdownToken.IsCancellationRequested)
            {
                CatalogChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void Dispose()
    {
        _authentication.ProfilesChanged -= HandleProfilesChanged;

        lock (_gate)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _entries.Clear();
        }

        _shutdown.Cancel();

        bool shouldDisposeShutdown;
        lock (_gate)
        {
            _isShutdownCanceled = true;
            shouldDisposeShutdown = _inFlight.Count == 0;
        }

        if (shouldDisposeShutdown)
        {
            _shutdown.Dispose();
        }
    }

    private void HandleProfilesChanged(object? sender, EventArgs e)
    {
        var profiles = _authentication.ListProfiles().ToDictionary(p => p.Id);
        lock (_gate)
        {
            foreach (var key in _entries.Keys.ToArray())
            {
                if (!profiles.TryGetValue(key, out var p) || !p.Connected || _entries[key].Lifetime != p.Lifetime)
                {
                    _entries.Remove(key);
                }
            }
        }

        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed record AccountCatalogEntry
    {
        public long Lifetime { get; init; }

        public AccountModelCatalogState State { get; init; } = new([], IsAuthoritative: false, IsSignInRequired: false);
    }
}
