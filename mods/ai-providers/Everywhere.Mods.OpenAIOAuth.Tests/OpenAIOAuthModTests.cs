using System.Buffers.Text;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Everywhere.AI;
using Everywhere.Authentication;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.Extensions;
using Everywhere.Harness;
using Everywhere.Modding;
using Everywhere.Modding.Abstractions;
using Everywhere.Modding.Testing;
using Everywhere.Views;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Everywhere.Mods.OpenAIOAuth.Tests;

/// <summary>
/// End-to-end headless integration tests for <c>everywhere.openai-oauth</c> inside <see cref="ModTestHost"/>.
/// Exercises real host extension registries, encrypted mod-isolated storage, RS256 OIDC + PKCE sign-in,
/// SIWC policy enforcement, bounded single-retry 401 token refresh, hot reload, and collectible unload.
/// </summary>
[NonParallelizable]
public sealed class OpenAIOAuthModTests
{
    private const string ModId = "everywhere.openai-oauth";

    [EverywhereModTest]
    public async Task PackagedMod_RegistersAuthModelAndSettingsProviders_AndCollectiblyUnloads()
    {
        var context = ModTestHost.Current;
        Assert.That(context.Mods.TryGetInfo(ModId, out var info), Is.True);
        Assert.That(info?.State, Is.EqualTo(ModState.Active));

        var authRegistry = context.Services.GetRequiredService<IAuthenticationProviderRegistry>();
        var settingsRegistry = context.Services.GetRequiredService<IModSettingsRegistry>();

        await ExerciseModAndUiAsync(context, authRegistry, settingsRegistry);
        await context.DrainUIAsync();

        // Hot unload must revoke registrations and release the collectible ALC cleanly.
        var unloadResult = await context.ModManager.SetEnabledAsync(ModId, isEnabled: false);
        await context.DrainUIAsync();

        Assert.That(
            unloadResult.Status,
            Is.EqualTo(ModOperationStatus.Applied),
            () => $"{unloadResult}; Diagnostics: {string.Join("; ", context.ModManager.RestartDiagnostics.Select(d => d.ToString()))}");
        Assert.That(context.ModManager.IsRestartRequired, Is.False);
        Assert.That(context.ModManager.RestartDiagnostics, Is.Empty);
        Assert.That(authRegistry.TryGetProvider(ModId, out _), Is.False);
        Assert.That(settingsRegistry.HasSettings(ModId), Is.False);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task ExerciseModAndUiAsync(
        IModTestContext context,
        IAuthenticationProviderRegistry authRegistry,
        IModSettingsRegistry settingsRegistry)
    {
        Assert.That(authRegistry.TryGetProvider(ModId, out var authProvider), Is.True);
        Assert.That(authProvider, Is.InstanceOf<IAccountModelCatalogProvider>());
        Assert.That(settingsRegistry.HasSettings(ModId), Is.True);
        Assert.That(authProvider!.SupportsCustomRequestHeaders, Is.False);
        Assert.That(authProvider.SupportsSamplingParameters, Is.False);
        Assert.That(authProvider.SupportsEndpoint(ModelProviderSchema.OpenAIResponses, "https://api.openai.com/v1"), Is.True);
        Assert.That(authProvider.SupportsEndpoint(ModelProviderSchema.OpenAI, "https://api.openai.com/v1"), Is.False);
        Assert.That(authProvider.SupportsEndpoint(ModelProviderSchema.OpenAIResponses, "https://evil.example/v1"), Is.False);

        // Render host management UI inside the headless window to verify ModTestAvaloniaSession resources.
        var form = new ManageAuthenticationAccountsForm(authRegistry, context.Services.GetRequiredService<Settings>())
        {
            ProviderId = ModId,
            ShowProviderHeader = false
        };
        var window = new Window { Content = form };
        window.Show();
        await context.DrainUIAsync();
        Assert.That(form.IsProviderAvailable, Is.True);
        Assert.That(form.IsEmpty, Is.True);
        window.Close();
        await context.DrainUIAsync();
    }

    [Test]
    public async Task OpenAIOAuth_SignInPersistenceReloadAndSignOut_IsolatesCredentialsAndRestoresAccounts()
    {
        using var server = new FakeOpenAiServer();

        await ModTestHost.RunAsync(
            async host =>
            {
                var authRegistry = host.Services.GetRequiredService<IAuthenticationProviderRegistry>();
                var catalog = host.Services.GetRequiredService<AssistantCatalog>();

                var signedInAccountId = await SignInAndBindConfigurationAsync(authRegistry, catalog);

                // Encrypted envelopes reside strictly inside the mod's data directory.
                var credentialRoot = Path.Combine(host.GetModDataDirectory(ModId), "credentials", "openai-oauth");
                Assert.That(Directory.Exists(credentialRoot), Is.True, $"Missing credential dir: {credentialRoot}");
                Assert.That(Directory.EnumerateFiles(credentialRoot).Any(), Is.True);

                // Reloading the mod restores the signed-in account from protected storage without network renewal.
                var disableResult = await host.ModManager.SetEnabledAsync(ModId, isEnabled: false);
                Assert.That(
                    disableResult.Status,
                    Is.EqualTo(ModOperationStatus.Applied),
                    () => $"{disableResult}; Diagnostics: {string.Join("; ", host.ModManager.RestartDiagnostics.Select(d => d.ToString()))}");
                Assert.That(host.ModManager.IsRestartRequired, Is.False);
                await host.DrainUIAsync();
                Assert.That(authRegistry.TryGetProvider(ModId, out _), Is.False);

                var enableResult = await host.ModManager.SetEnabledAsync(ModId, isEnabled: true);
                Assert.That(enableResult.Status, Is.EqualTo(ModOperationStatus.Applied), enableResult.ToString());
                await host.DrainUIAsync();

                await VerifyRestoredAccountAndSignOutAsync(authRegistry, signedInAccountId, server);
            },
            CreateServerOptions(server));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<string> SignInAndBindConfigurationAsync(
        IAuthenticationProviderRegistry authRegistry,
        AssistantCatalog catalog)
    {
        Assert.That(authRegistry.TryGetProvider(ModId, out var authProvider), Is.True);
        var account = await authProvider!.SignInAsync();
        Assert.That(account, Is.Not.Null);
        Assert.That(account!.DisplayName, Is.EqualTo("Ada Lovelace"));
        Assert.That(account.SecondaryLabel, Is.EqualTo("ada@example.com"));
        Assert.That(account.Status, Is.EqualTo(AuthenticationAccountStatus.Connected));

        // Reference saved in assistant config carries no tokens or secrets.
        var assistantConfig = new PresetAssistantConfiguration();
        var openaiProvider = PresetModelTemplates.Providers.Single(static t => t.Id == "openai");
        catalog.ApplyPresetProvider(assistantConfig, openaiProvider);
        assistantConfig.SelectExternalAuthentication(ModId, account.Id, account.DisplayName);
        catalog.Synchronize(assistantConfig);

        var extAuth = assistantConfig.Authentication as ExternalAuthentication;
        Assert.That(extAuth, Is.Not.Null);
        Assert.That(extAuth!.ProviderId, Is.EqualTo(ModId));
        Assert.That(extAuth.AccountId, Is.EqualTo(account.Id));

        return account.Id;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task VerifyRestoredAccountAndSignOutAsync(
        IAuthenticationProviderRegistry authRegistry,
        string accountId,
        FakeOpenAiServer server)
    {
        Assert.That(authRegistry.TryGetProvider(ModId, out var reloadedProvider), Is.True);
        var restoredAccounts = reloadedProvider!.ListAccounts();
        Assert.That(restoredAccounts.Count, Is.EqualTo(1));
        Assert.That(restoredAccounts[0].Id, Is.EqualTo(accountId));
        Assert.That(restoredAccounts[0].DisplayName, Is.EqualTo("Ada Lovelace"));
        Assert.That(restoredAccounts[0].Status, Is.EqualTo(AuthenticationAccountStatus.Connected));

        // Signing out revokes token and removes account registration cleanly.
        await reloadedProvider.SignOutAsync(accountId);
        Assert.That(reloadedProvider.ListAccounts(), Is.Empty);
        Assert.That(server.RevocationCount, Is.GreaterThanOrEqualTo(1));
    }

    [Test]
    public async Task OpenAIOAuth_CatalogRefreshPolicyEnforcementAndSingleRetry401Refresh_Succeeds()
    {
        using var server = new FakeOpenAiServer { FailFirstResponsesWith401 = true };

        await ModTestHost.RunAsync(
            async host =>
            {
                var authRegistry = host.Services.GetRequiredService<IAuthenticationProviderRegistry>();
                var catalog = host.Services.GetRequiredService<AssistantCatalog>();
                var sessionFactory = host.Services.GetRequiredService<IModelSessionFactory>();

                Assert.That(authRegistry.TryGetProvider(ModId, out var authProvider), Is.True);
                var accountCatalog = authProvider as IAccountModelCatalogProvider;
                Assert.That(accountCatalog, Is.Not.Null);

                var account = await authProvider!.SignInAsync();
                Assert.That(account, Is.Not.Null);

                await accountCatalog!.RefreshCatalogAsync(account!.Id);
                var state = accountCatalog.GetCatalog(account.Id);
                Assert.That(state.IsAuthoritative, Is.True);
                Assert.That(state.IsSignInRequired, Is.False);
                Assert.That(state.Models.Select(m => m.ModelId), Is.EqualTo(new[] { "gpt-5.3-codex" }));

                var config = new PresetAssistantConfiguration();
                var openaiProvider = PresetModelTemplates.Providers.Single(static t => t.Id == "openai");
                catalog.ApplyPresetProvider(config, openaiProvider);
                config.SelectExternalAuthentication(ModId, account.Id, account.DisplayName);
                config.ModelId = "gpt-5.3-codex";
                Assert.That(catalog.Synchronize(config), Is.True);
                Assert.That(config.ModelId, Is.EqualTo("gpt-5.3-codex"));
                Assert.That(config.HasEditableEndpoint, Is.False);
                Assert.That(config.SupportsCustomRequestHeaders, Is.False);
                Assert.That(config.SupportsSamplingParameters, Is.False);

                var assistant = new CustomAssistant
                {
                    Configuration = config
                };
                assistant.RequestHeaders.Add(new ObservableKeyValuePair<string, string>("X-Custom-Forbidden", "should-be-dropped"));
                assistant.OpenAIResponsesOptions.ReasoningEffort = "medium";
                assistant.OpenAIResponsesOptions.Temperature = "0.7";
                assistant.OpenAIResponsesOptions.TopP = "0.95";

                var localTool = AIFunctionFactory.Create(() => "ok", "lookup_status", "Checks status");
                using var session = sessionFactory.Create(assistant);
                var updates = new List<string>();
                var chatOptions = session.CreateChatOptions([localTool]);
                await foreach (var update in session.ChatClient.GetStreamingResponseAsync(
                    [
                        new ChatMessage(ChatRole.System, "You are concise."),
                        new ChatMessage(ChatRole.User, "Say hello")
                    ],
                    chatOptions))
                {
                    if (!string.IsNullOrEmpty(update.Text))
                    {
                        updates.Add(update.Text);
                    }
                }

                Assert.That(string.Concat(updates), Does.Contain("Hello from ChatGPT OAuth!"));
                Assert.That(server.ResponsesCallCount, Is.EqualTo(2));
                Assert.That(server.RefreshCount, Is.EqualTo(1));
                Assert.That(server.LastResponsesBearer, Is.EqualTo("atk_refreshed_1"));
                Assert.That(server.LastForbiddenHeaderSeen, Is.False);

                var payload = server.LastResponsesBody!;
                Assert.That(payload["store"]?.GetValue<bool>(), Is.False);
                Assert.That(payload["temperature"], Is.Null);
                Assert.That(payload["top_p"], Is.Null);
                Assert.That(payload["tools"], Is.Null);

                var inputArray = payload["input"]!.AsArray();
                Assert.That(inputArray[0]!["type"]?.GetValue<string>(), Is.EqualTo("additional_tools"));
                Assert.That(inputArray[0]!["role"]?.GetValue<string>(), Is.EqualTo("developer"));
                Assert.That(
                    inputArray.Any(item => item?["role"]?.GetValue<string>() == "system"),
                    Is.False);
                Assert.That(
                    inputArray.Any(item =>
                        item?["role"]?.GetValue<string>() == "developer" &&
                        item["type"]?.GetValue<string>() != "additional_tools"),
                    Is.True);
            },
            CreateServerOptions(server));
    }

    [Test]
    public async Task OpenAIOAuth_400JsonError_CapturesDetailAndEnrichesExceptionEvidence()
    {
        using var server = new FakeOpenAiServer
        {
            FixedResponsesErrorStatus = HttpStatusCode.BadRequest,
            FixedResponsesErrorJson = """{"error":{"message":"Unsupported parameter 'store' value","type":"invalid_request_error","param":"input","code":null}}"""
        };

        await ModTestHost.RunAsync(
            async host =>
            {
                var authRegistry = host.Services.GetRequiredService<IAuthenticationProviderRegistry>();
                var catalog = host.Services.GetRequiredService<AssistantCatalog>();
                var sessionFactory = host.Services.GetRequiredService<IModelSessionFactory>();

                Assert.That(authRegistry.TryGetProvider(ModId, out var authProvider), Is.True);
                var account = await authProvider!.SignInAsync();
                Assert.That(account, Is.Not.Null);

                var config = new AdvancedAssistantConfiguration
                {
                    Endpoint = "https://api.openai.com/v1",
                    Schema = ModelProviderSchema.OpenAIResponses,
                    ModelId = "gpt-5.3-codex",
                    Authentication = new ExternalAuthentication
                    {
                        ProviderId = ModId,
                        AccountId = account!.Id,
                        AccountDisplayName = account.DisplayName
                    }
                };
                catalog.Synchronize(config);

                var assistant = new CustomAssistant { Configuration = config };
                using var session = sessionFactory.Create(assistant);
                var requestException = await Assert.CatchAsync<ChatRequestException>(async () =>
                {
                    await foreach (var _ in session.StreamRequestAsync(
                        [new ChatMessage(ChatRole.User, "Say hello")],
                        session.CreateChatOptions(),
                        new ChatRequestOptions(0),
                        CancellationToken.None))
                    {
                    }
                });

                var exception = requestException?.InnerException as HandledChatException;
                Assert.That(exception, Is.Not.Null);
                var evidence = exception!.Diagnostics?.Evidence;
                Assert.That(evidence, Is.Not.Null);
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(evidence!.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                    Assert.That(evidence.ErrorCode, Is.EqualTo("invalid_request_error"));
                    Assert.That(evidence.Parameter, Is.EqualTo("input"));
                    Assert.That(evidence.ErrorMessage, Is.EqualTo("Unsupported parameter 'store' value"));
                }
            },
            CreateServerOptions(server));
    }

    private static ModTestHostOptions CreateServerOptions(FakeOpenAiServer server) =>
        new()
        {
            ConfigureServices = services =>
            {
                services.RemoveAll<IAuthenticationHttpHandlerFactory>();
                services.AddSingleton<IAuthenticationHttpHandlerFactory>(server);
                services.RemoveAll<ILauncher>();
                services.AddSingleton<ILauncher>(server);
            }
        };

    private sealed class FakeOpenAiServer : IAuthenticationHttpHandlerFactory, ILauncher, IDisposable
    {
        private const string Kid = "k1";
        private readonly RSA _rsa = RSA.Create(2048);
        private readonly HttpClient _loopbackClient = new();
        private readonly Lock _gate = new();

        private string? _expectedNonce;
        private string? _expectedChallenge;
        private string? _issuedClientId;
        private string? _currentRefreshToken;
        private long? _authTime;

        public bool FailFirstResponsesWith401 { get; init; }

        public HttpStatusCode? FixedResponsesErrorStatus { get; init; }

        public string? FixedResponsesErrorJson { get; init; }

        public int ResponsesCallCount { get; private set; }

        public int RefreshCount { get; private set; }

        public int RevocationCount { get; private set; }

        public string? LastResponsesBearer { get; private set; }

        public bool LastForbiddenHeaderSeen { get; private set; }

        public JsonObject? LastResponsesBody { get; private set; }

        public HttpMessageHandler CreateHandler(bool allowAutoRedirect = false, bool useCookies = false) =>
            new FakeRouterHandler(this);

        public Task<bool> LaunchUriAsync(Uri uri)
        {
            var query = ParseQueryString(uri.Query);
            var redirectUri = Uri.UnescapeDataString(query["redirect_uri"]);
            var state = Uri.UnescapeDataString(query["state"]);
            var nonce = Uri.UnescapeDataString(query["nonce"]);
            var challenge = Uri.UnescapeDataString(query["code_challenge"]);

            lock (_gate)
            {
                _expectedNonce = nonce;
                _expectedChallenge = challenge;
                _issuedClientId ??= "client_issued_" + Guid.NewGuid().ToString("N")[..8];
            }

            Task.Run(async () =>
            {
                var callbackUri =
                    $"{redirectUri}?code=code_123&state={Uri.EscapeDataString(state)}&client_id={Uri.EscapeDataString(_issuedClientId!)}";
                await _loopbackClient.GetAsync(callbackUri).ConfigureAwait(false);
            }).Detach();

            return Task.FromResult(true);
        }

        public Task<bool> LaunchFileAsync(IStorageItem storageItem) => Task.FromResult(false);

        private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "auth.openai.com")
            {
                return uri.AbsolutePath switch
                {
                    "/.well-known/openid-configuration" => JsonResponse(
                        HttpStatusCode.OK,
                        """
                        {
                          "issuer": "https://auth.openai.com",
                          "jwks_uri": "https://auth.openai.com/.well-known/jwks.json",
                          "revocation_endpoint": "https://auth.openai.com/api/accounts/oauth/revoke"
                        }
                        """),
                    "/.well-known/jwks.json" => JsonResponse(HttpStatusCode.OK, BuildJwksJson()),
                    "/api/accounts/oauth/token" => await HandleTokenAsync(request, cancellationToken).ConfigureAwait(false),
                    "/api/accounts/oauth/revoke" => HandleRevoke(),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound)
                };
            }

            if (uri.Host == "api.openai.com")
            {
                if (request.Headers.Contains("OpenAI-Organization") ||
                    request.Headers.Contains("OpenAI-Project") ||
                    request.Headers.Contains("ew-device-id") ||
                    request.Headers.Contains("X-Custom-Forbidden") ||
                    request.Headers.Contains("Cookie"))
                {
                    LastForbiddenHeaderSeen = true;
                }

                return (request.Method.Method, uri.AbsolutePath) switch
                {
                    ("GET", "/v1/models") => JsonResponse(
                        HttpStatusCode.OK,
                        """
                        {
                          "models": [
                            { "slug": "gpt-5.3-codex", "display_name": "GPT-5.3 Codex", "visibility": "list" },
                            { "slug": "internal-hidden", "display_name": "Hidden", "visibility": "hidden" }
                          ]
                        }
                        """),
                    ("POST", "/v1/responses") => await HandleResponsesAsync(request, cancellationToken).ConfigureAwait(false),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private async Task<HttpResponseMessage> HandleTokenAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var formText = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var form = ParseQueryString("?" + formText);
            var grantType = form["grant_type"];

            if (grantType == "authorization_code")
            {
                var verifier = form["code_verifier"];
                var computedChallenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

                string nonce;
                string clientId;
                lock (_gate)
                {
                    if (!string.Equals(computedChallenge, _expectedChallenge, StringComparison.Ordinal))
                    {
                        return JsonResponse(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
                    }

                    nonce = _expectedNonce!;
                    clientId = _issuedClientId!;
                    _authTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    _currentRefreshToken = "rtk_1";
                }

                var idToken = CreateSignedIdToken(clientId, nonce, _authTime!.Value);
                return JsonResponse(
                    HttpStatusCode.OK,
                    $$"""
                    {
                      "access_token": "atk_initial",
                      "refresh_token": "rtk_1",
                      "id_token": "{{idToken}}",
                      "token_type": "Bearer",
                      "expires_in": 3600,
                      "scope": "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct"
                    }
                    """);
            }

            if (grantType == "refresh_token")
            {
                string nonce;
                string clientId;
                int nextCount;
                string nextRefresh;
                lock (_gate)
                {
                    if (!string.Equals(form["refresh_token"], _currentRefreshToken, StringComparison.Ordinal))
                    {
                        return JsonResponse(HttpStatusCode.Unauthorized, """{"error":"invalid_grant"}""");
                    }

                    RefreshCount++;
                    nextCount = RefreshCount;
                    nextRefresh = $"rtk_{nextCount + 1}";
                    _currentRefreshToken = nextRefresh;
                    nonce = _expectedNonce!;
                    clientId = _issuedClientId!;
                }

                var idToken = CreateSignedIdToken(clientId, nonce, _authTime!.Value);
                return JsonResponse(
                    HttpStatusCode.OK,
                    $$"""
                    {
                      "access_token": "atk_refreshed_{{nextCount}}",
                      "refresh_token": "{{nextRefresh}}",
                      "id_token": "{{idToken}}",
                      "token_type": "Bearer",
                      "expires_in": 3600,
                      "scope": "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct"
                    }
                    """);
            }

            return JsonResponse(HttpStatusCode.BadRequest, """{"error":"unsupported_grant_type"}""");
        }

        private HttpResponseMessage HandleRevoke()
        {
            lock (_gate)
            {
                RevocationCount++;
                _currentRefreshToken = null;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        private async Task<HttpResponseMessage> HandleResponsesAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ResponsesCallCount++;
            LastResponsesBearer = request.Headers.Authorization?.Parameter;

            var bodyText = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            LastResponsesBody = JsonNode.Parse(bodyText)?.AsObject();

            if (FixedResponsesErrorStatus is { } errorStatus)
            {
                return JsonResponse(errorStatus, FixedResponsesErrorJson ?? """{"error":{"message":"Forced error","type":"invalid_request_error"}}""");
            }

            if (FailFirstResponsesWith401 && ResponsesCallCount == 1)
            {
                return JsonResponse(
                    HttpStatusCode.Unauthorized,
                    """{"error":{"code":"token_expired","message":"Access token expired"}}""");
            }

            const string sse =
                "event: response.created\n" +
                "data: {\"type\":\"response.created\",\"sequence_number\":0,\"response\":{\"id\":\"resp_1\",\"object\":\"response\",\"created_at\":1,\"status\":\"in_progress\",\"model\":\"gpt-5.3-codex\",\"output\":[]}}\n\n" +
                "event: response.output_text.delta\n" +
                "data: {\"type\":\"response.output_text.delta\",\"sequence_number\":1,\"item_id\":\"msg_1\",\"output_index\":0,\"content_index\":0,\"delta\":\"Hello from ChatGPT OAuth!\"}\n\n" +
                "event: response.output_item.done\n" +
                "data: {\"type\":\"response.output_item.done\",\"sequence_number\":2,\"output_index\":0,\"item\":{\"id\":\"msg_1\",\"type\":\"message\",\"status\":\"completed\",\"role\":\"assistant\",\"content\":[{\"type\":\"output_text\",\"text\":\"Hello from ChatGPT OAuth!\",\"annotations\":[]}]}}\n\n" +
                "event: response.completed\n" +
                "data: {\"type\":\"response.completed\",\"sequence_number\":3,\"response\":{\"id\":\"resp_1\",\"object\":\"response\",\"created_at\":1,\"status\":\"completed\",\"model\":\"gpt-5.3-codex\",\"output\":[]}}\n\n";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
            };
        }

        private string BuildJwksJson()
        {
            var parameters = _rsa.ExportParameters(includePrivateParameters: false);
            var n = Base64Url.EncodeToString(parameters.Modulus!);
            var e = Base64Url.EncodeToString(parameters.Exponent!);
            return $$"""
            {
              "keys": [
                {
                  "kty": "RSA",
                  "use": "sig",
                  "alg": "RS256",
                  "kid": "{{Kid}}",
                  "n": "{{n}}",
                  "e": "{{e}}"
                }
              ]
            }
            """;
        }

        private string CreateSignedIdToken(string clientId, string nonce, long authTime)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var headerJson = $$"""{"alg":"RS256","typ":"JWT","kid":"{{Kid}}"}""";
            var payloadJson = $$"""
            {
              "iss": "https://auth.openai.com",
              "sub": "sub_user_1",
              "aud": "{{clientId}}",
              "nonce": "{{nonce}}",
              "email": "ada@example.com",
              "name": "Ada Lovelace",
              "auth_time": {{authTime}},
              "iat": {{now}},
              "exp": {{now + 600}}
            }
            """;

            var header = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(headerJson));
            var payload = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payloadJson));
            var signingInput = Encoding.ASCII.GetBytes($"{header}.{payload}");
            var signature = Base64Url.EncodeToString(_rsa.SignData(signingInput, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            return $"{header}.{payload}.{signature}";
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = part.IndexOf('=');
                if (idx <= 0) continue;
                var key = Uri.UnescapeDataString(part[..idx].Replace('+', ' '));
                var val = Uri.UnescapeDataString(part[(idx + 1)..].Replace('+', ' '));
                result[key] = val;
            }

            return result;
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
            new(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

        public void Dispose()
        {
            _loopbackClient.Dispose();
            _rsa.Dispose();
        }

        private sealed class FakeRouterHandler(FakeOpenAiServer server) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                server.HandleAsync(request, cancellationToken);
        }
    }
}
