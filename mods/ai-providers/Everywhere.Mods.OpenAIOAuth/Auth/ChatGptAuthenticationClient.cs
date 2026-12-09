using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Everywhere.Authentication;

namespace Everywhere.Mods.OpenAIOAuth.Auth;

/// <summary>
/// Manages saved ChatGPT OAuth accounts, serialized PKCE browser logins, isolated credential storage,
/// and per-account renewal leases.
/// </summary>
internal sealed class ChatGptAuthenticationClient(
    IProtectedStorage storage,
    HttpClient transport,
    Func<Uri, CancellationToken, Task> openBrowser
) : IDisposable
{
    private const string RegistryKey = "registry_v1";

    private readonly OpenAiIdentityValidator _identity = new(transport);
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _registryOperations = new(1, 1);
    private readonly SemaphoreSlim _authorization = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<Guid, ProfileRuntime> _profiles = [];

    private CancellationTokenSource? _pendingAuthorization;
    private Guid? _authorizationProfileId;
    private bool _authorizationExchangeDispatched;
    private long _generation;
    private bool _disposed;

    /// <summary>
    /// Raised when the set of saved accounts or any account session state changes.
    /// </summary>
    public event EventHandler? ProfilesChanged;

    /// <summary>
    /// Returns token-free snapshots of all saved accounts without network I/O.
    /// </summary>
    public IReadOnlyList<ChatGptProfile> ListProfiles()
    {
        ProfileRuntime[] profiles;
        lock (_gate)
        {
            profiles = [.. _profiles.Values];
        }

        return [.. profiles.Select(Project)];
    }

    /// <summary>
    /// Restores persisted registrations and encrypted credentials without network renewal.
    /// </summary>
    public async Task RestoreAsync(CancellationToken cancellationToken = default)
    {
        long expected;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            expected = _generation;
        }

        var registry = await ReadRegistryAsync(cancellationToken).ConfigureAwait(false);
        foreach (var registration in registry.Registrations)
        {
            ProfileRuntime runtime;
            long lifetime;
            lock (_gate)
            {
                if (_generation != expected) return;

                runtime = GetOrCreateRuntime(registration);
                if (runtime.RestoreAttempted) continue;

                runtime.RestoreAttempted = true;
                lifetime = runtime.Session.Snapshot.Lifetime;
            }

            if (!runtime.Session.Snapshot.Connected)
            {
                try
                {
                    await runtime.Session.RestoreAsync(lifetime, cancellationToken).ConfigureAwait(false);
                }
                catch (AuthenticationException)
                {
                    // Retained in the token-free snapshot.
                }
            }

            try
            {
                var metadata = ChatGptSession.ReadMetadata(runtime.Session.ReadProtectedMetadata());
                if (runtime.Session.Snapshot.Connected &&
                    (metadata is null ||
                        registration.Identity is null ||
                        metadata.Identity.ClientId != registration.ClientId ||
                        metadata.Identity.Issuer != OpenAiProtocol.Issuer ||
                        metadata.Identity.Subject != registration.Identity.Subject))
                {
                    throw new AuthenticationException(
                        new AuthenticationFailure(AuthenticationRecovery.Storage, "profile_identity_mismatch"));
                }
            }
            catch (AuthenticationException ex)
            {
                runtime.Session.Stop(ex.Failure);
            }
        }

        lock (_gate)
        {
            if (_generation != expected) return;
        }

        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Runs a serialized interactive browser PKCE authorization and activates the resulting grant.
    /// </summary>
    public async Task<ChatGptProfile> SignInAsync(
        ChatGptSignInOptions options,
        CancellationToken cancellationToken = default
    )
    {
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            generation = _generation;
        }

        await _authorization.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            lock (_gate)
            {
                EnsureGeneration(generation);
                _pendingAuthorization = timeout;
            }

            var registry = await ReadRegistryAsync(timeout.Token).ConfigureAwait(false);
            var selected = options.ProfileId is { } id
                ? registry.Registrations.SingleOrDefault(item => item.Id == id)
                : null;
            if (options.ProfileId is not null && selected is null)
            {
                throw MissingProfile();
            }

            var profileId = selected?.Id ?? Guid.NewGuid();
            ProfileRuntime? existing;
            lock (_gate) _profiles.TryGetValue(profileId, out existing);

            var expectedLifetime = existing?.Session.Snapshot.Lifetime ?? 0;
            using var receiver = LoopbackAuthorizationReceiver.Start();
            var attempt = receiver.Attempt;
            var parameters = new Dictionary<string, string>
            {
                ["client_id"] = selected?.ClientId ?? OpenAiProtocol.DynamicClientId,
                ["ext_agent_host_id"] = registry.HostId,
                ["response_type"] = "code",
                ["redirect_uri"] = attempt.RedirectUri.AbsoluteUri,
                ["scope"] = OpenAiProtocol.Scopes,
                ["resource"] = OpenAiProtocol.Resource,
                ["state"] = attempt.State,
                ["nonce"] = attempt.Nonce,
                ["code_challenge"] = attempt.Challenge,
                ["code_challenge_method"] = "S256"
            };

            if (selected is null) parameters["agent_name_hint"] = "Everywhere";
            if (options.RequestConsent) parameters["prompt"] = "consent";

            var uri = new Uri(
                OpenAiProtocol.AuthorizeEndpoint + "?" + string.Join(
                    "&",
                    parameters.Select(pair =>
                        Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value))));
            await openBrowser(uri, timeout.Token).ConfigureAwait(false);

            var callback = await receiver.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            if (callback.ContainsKey("error"))
            {
                throw new AuthenticationException(
                    new AuthenticationFailure(AuthenticationRecovery.RequestConsent, "authorization_denied"));
            }

            if (!callback.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
            {
                throw new AuthenticationException(
                    new AuthenticationFailure(AuthenticationRecovery.SignIn, "authorization_code_missing"));
            }

            callback.TryGetValue("client_id", out var issuedClientId);
            if (selected is not null)
            {
                if (issuedClientId is not null && issuedClientId != selected.ClientId)
                {
                    throw new AuthenticationException(
                        new AuthenticationFailure(AuthenticationRecovery.SignIn, "registration_mismatch"));
                }

                issuedClientId = selected.ClientId;
            }

            if (string.IsNullOrWhiteSpace(issuedClientId) ||
                issuedClientId == OpenAiProtocol.DynamicClientId ||
                issuedClientId.Length > 512)
            {
                throw new AuthenticationException(
                    new AuthenticationFailure(AuthenticationRecovery.SignIn, "issued_client_id_missing"));
            }

            var registration = selected ?? new Registration { Id = profileId, ClientId = issuedClientId };
            if (selected is null)
            {
                await UpdateRegistryAsync(value => value.Registrations.Add(registration), generation, timeout.Token)
                    .ConfigureAwait(false);
            }

            ProfileRuntime runtime;
            lock (_gate)
            {
                EnsureGeneration(generation);
                runtime = GetOrCreateRuntime(registration);
                runtime.RestoreAttempted = true;
                _authorizationProfileId = profileId;
                _authorizationExchangeDispatched = true;
            }

            var (credentials, verifiedIdentity) = await runtime.Session
                .ExchangeCodeAsync(code, attempt, registration.Identity, timeout.Token)
                .ConfigureAwait(false);

            await _registryOperations.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                await using var ownership = await storage.AcquireAsync(RegistryKey, timeout.Token).ConfigureAwait(false);
                lock (_gate) EnsureGeneration(generation);

                var current = await ReadRegistryUnderLeaseAsync(timeout.Token).ConfigureAwait(false);
                var saved = current.Registrations.Single(item => item.Id == profileId);
                if (saved.ClientId != issuedClientId ||
                    (saved.Identity is { } prior && prior.Subject != verifiedIdentity.Subject))
                {
                    throw MissingProfile();
                }

                var previousIdentity = saved.Identity;
                saved.Identity = verifiedIdentity;

                await WriteRegistryAsync(current, timeout.Token).ConfigureAwait(false);

                long committedLifetime;
                try
                {
                    committedLifetime = await runtime.Session
                            .ReplaceAsync(credentials, expectedLifetime, timeout.Token)
                            .ConfigureAwait(false)
                        ?? throw new AuthenticationException(new AuthenticationFailure(AuthenticationRecovery.SignIn, "session_changed"));
                }
                catch
                {
                    saved.Identity = previousIdentity;
                    try
                    {
                        await WriteRegistryAsync(current, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        throw new AuthenticationException(new AuthenticationFailure(AuthenticationRecovery.Storage, "activation_rollback_failed"));
                    }

                    throw;
                }

                lock (_gate)
                {
                    runtime.Registration = saved;
                    _authorizationExchangeDispatched = false;

                    if (_generation == generation && runtime.Session.IsCurrent(committedLifetime))
                    {
                        _generation++;
                    }
                }
            }
            finally
            {
                _registryOperations.Release();
            }

            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            return Project(runtime);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AuthenticationException)
        {
            throw;
        }
        catch
        {
            throw new AuthenticationException(new AuthenticationFailure(AuthenticationRecovery.RetryLater, "sign_in_failed"));
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pendingAuthorization, timeout))
                {
                    _pendingAuthorization = null;
                    _authorizationProfileId = null;
                    _authorizationExchangeDispatched = false;
                }
            }

            _authorization.Release();
        }
    }

    /// <summary>
    /// Signs out and deletes local credentials and registration entry for <paramref name="profileId"/>.
    /// </summary>
    public async Task<SignOutResult> ForgetProfileAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var (result, generation) = await SignOutInternalAsync(profileId, cancellationToken).ConfigureAwait(false);
        if (!result.LocalCleanupConfirmed) return result;

        try
        {
            await UpdateRegistryAsync(
                    registry => registry.Registrations.RemoveAll(item => item.Id == profileId),
                    generation,
                    CancellationToken.None)
                .ConfigureAwait(false);

            lock (_gate)
            {
                EnsureGeneration(generation);
                _generation++;
                _pendingAuthorization?.Cancel();
                if (_profiles.Remove(profileId, out var runtime))
                {
                    runtime.Session.Dispose();
                }
            }

            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            return result;
        }
        catch (AuthenticationException)
        {
            return result with
            {
                LocalCleanupConfirmed = false,
                Failure = new AuthenticationFailure(AuthenticationRecovery.Storage, "registration_delete_failed")
            };
        }
    }

    internal bool TryGetSessionBinding(
        Guid profileId,
        [NotNullWhen(true)] out AuthenticationSession? session,
        out long lifetime)
    {
        lock (_gate)
        {
            if (!_disposed &&
                _profiles.TryGetValue(profileId, out var runtime) &&
                runtime.Session.Snapshot.Connected)
            {
                session = runtime.Session;
                lifetime = runtime.Session.Snapshot.Lifetime;
                return true;
            }
        }

        session = null;
        lifetime = 0;
        return false;
    }

    internal static void EnsureCanUsePlan(CredentialLease lease)
    {
        var metadata = ChatGptSession.ReadMetadata(lease.ReadProtectedMetadata()) ?? throw MissingProfile();
        if (!CanUsePlan(metadata))
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.RequestConsent, "plan_use_not_granted"));
        }
    }

    private async Task<(SignOutResult Result, long Generation)> SignOutInternalAsync(
        Guid profileId,
        CancellationToken cancellationToken)
    {
        var runtime = GetRuntime(profileId);
        long generation;
        bool uncertainAuthorization;
        lock (_gate)
        {
            _generation++;
            generation = _generation;
            runtime.RestoreAttempted = true;
            uncertainAuthorization = _authorizationExchangeDispatched && _authorizationProfileId == profileId;
            _pendingAuthorization?.Cancel();
        }

        var stopped = runtime.Session.Stop();
        var result = await runtime.Session.FinishSignOutAsync(stopped, cancellationToken).ConfigureAwait(false);
        if (uncertainAuthorization)
        {
            result = result with
            {
                RemoteRevocationConfirmed = false,
                Failure = result.Failure ?? new AuthenticationFailure(
                    AuthenticationRecovery.SignIn,
                    "authorization_outcome_unknown",
                    ExchangeOutcome: TokenExchangeOutcome.Unknown)
            };
        }

        ProfilesChanged?.Invoke(this, EventArgs.Empty);
        return (result, generation);
    }

    private async Task<ProfileRegistry> ReadRegistryAsync(CancellationToken cancellationToken)
    {
        await _registryOperations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var ownership = await storage.AcquireAsync(RegistryKey, cancellationToken).ConfigureAwait(false);
            return await ReadRegistryUnderLeaseAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _registryOperations.Release();
        }
    }

    private async Task<ProfileRegistry> ReadRegistryUnderLeaseAsync(CancellationToken cancellationToken)
    {
        var json = await storage.ReadAsync(RegistryKey, cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return new ProfileRegistry { HostId = "urn:uuid:" + Guid.NewGuid().ToString("D") };
        }

        var registry = JsonSerializer.Deserialize(json, OpenAiJsonContext.Default.ProfileRegistry);
        if (registry is not { SchemaVersion: 1 } ||
            !registry.HostId.StartsWith("urn:uuid:", StringComparison.Ordinal) ||
            !Guid.TryParse(registry.HostId[9..], out var host) ||
            host.Version != 4 ||
            registry.Registrations.Any(item =>
                item.Id == Guid.Empty ||
                string.IsNullOrEmpty(item.ClientId) ||
                item.ClientId == OpenAiProtocol.DynamicClientId) ||
            registry.Registrations.Select(item => item.Id).Distinct().Count() != registry.Registrations.Count)
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.Storage, "registry_invalid"));
        }

        return registry;
    }

    private Task WriteRegistryAsync(ProfileRegistry registry, CancellationToken cancellationToken) =>
        storage.WriteAsync(
            RegistryKey,
            JsonSerializer.Serialize(registry, OpenAiJsonContext.Default.ProfileRegistry),
            cancellationToken);

    private async Task UpdateRegistryAsync(
        Action<ProfileRegistry> update,
        long expectedGeneration,
        CancellationToken cancellationToken
    )
    {
        await _registryOperations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var ownership = await storage.AcquireAsync(RegistryKey, cancellationToken).ConfigureAwait(false);
            lock (_gate) EnsureGeneration(expectedGeneration);

            var registry = await ReadRegistryUnderLeaseAsync(cancellationToken).ConfigureAwait(false);
            update(registry);
            await WriteRegistryAsync(registry, cancellationToken).ConfigureAwait(false);
            lock (_gate) EnsureGeneration(expectedGeneration);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AuthenticationException)
        {
            throw;
        }
        catch
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.Storage, "registry_write_failed"));
        }
        finally
        {
            _registryOperations.Release();
        }
    }

    private ProfileRuntime GetOrCreateRuntime(Registration registration)
    {
        if (_profiles.TryGetValue(registration.Id, out var existing)) return existing;

        var session = new ChatGptSession(
            new ProtectedCredentialPersistence(storage, CredentialKey(registration.Id)),
            transport,
            _identity,
            registration.ClientId);
        session.Changed += (_, _) => ProfilesChanged?.Invoke(this, EventArgs.Empty);

        var runtime = new ProfileRuntime(registration, session);
        _profiles.Add(registration.Id, runtime);
        return runtime;
    }

    private ProfileRuntime GetRuntime(Guid id)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _profiles.TryGetValue(id, out var runtime) ? runtime : throw MissingProfile();
        }
    }

    private void EnsureGeneration(long expected)
    {
        if (_disposed || _generation != expected)
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.SignIn, "session_changed"));
        }
    }

    private static ChatGptProfile Project(ProfileRuntime runtime)
    {
        var session = runtime.Session.Snapshot;
        var metadata = ChatGptSession.ReadMetadata(runtime.Session.ReadProtectedMetadata());
        return new ChatGptProfile(
            runtime.Registration.Id,
            runtime.Registration.ClientId,
            metadata?.Identity ?? runtime.Registration.Identity,
            session.Connected,
            session.Connected && metadata is not null && CanUsePlan(metadata),
            session.Lifetime,
            session.Persistence,
            session.Failure);
    }

    private static bool CanUsePlan(GrantMetadata metadata) =>
        metadata.Scopes.Contains("chatgpt.tokens.use.direct", StringComparer.Ordinal) &&
        metadata.Scopes.Contains("resource.invoke", StringComparer.Ordinal);

    private static string CredentialKey(Guid id) => "profile_" + id.ToString("N");

    private static AuthenticationException MissingProfile() =>
        new(new AuthenticationFailure(AuthenticationRecovery.SignIn, "profile_unavailable"));

    public void Dispose()
    {
        ProfileRuntime[] runtimes;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            _pendingAuthorization?.Cancel();
            _shutdown.Cancel();
            runtimes = [.. _profiles.Values];
            _profiles.Clear();
        }

        foreach (var runtime in runtimes)
        {
            runtime.Session.Dispose();
        }

        transport.Dispose();
    }

    private sealed class ProfileRuntime(Registration registration, ChatGptSession session)
    {
        internal Registration Registration { get; set; } = registration;

        internal ChatGptSession Session { get; } = session;

        internal bool RestoreAttempted { get; set; }
    }
}
