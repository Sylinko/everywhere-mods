using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Everywhere.Authentication;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.Extensions;
using Everywhere.I18N;
using Everywhere.Interop;
using Everywhere.Modding.Abstractions;
using Everywhere.Mods.OpenAIOAuth.Auth;
using Everywhere.Mods.OpenAIOAuth.Inference;
using Microsoft.Extensions.DependencyInjection;

namespace Everywhere.Mods.OpenAIOAuth;

/// <summary>
/// Entry point for the official <c>everywhere.openai-oauth</c> authentication mod.
/// Registers ChatGPT OAuth multi-account authentication, account-scoped model filtering
/// (fused with host <c>models.dev</c> metadata), and account management controls inside Mod Settings.
/// </summary>
public sealed class OpenAIOAuthMod : IMod, IAsyncDisposable
{
    /// <summary>
    /// Stable mod and authentication provider identifier registered with host extension points.
    /// </summary>
    public const string ModId = "everywhere.openai-oauth";

    private IModContext? _context;
    private ChatGptAuthenticationClient? _authenticationClient;
    private ChatGptModelCatalogClient? _catalogClient;
    private OpenAIOAuthAuthenticationProvider? _authProvider;
    private IAsyncDisposable? _authRegistration;
    private IAsyncDisposable? _settingsRegistration;

    /// <inheritdoc />
    public async ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        context.Register(
            LocaleManager.RegisterProvider(
                typeof(OpenAIOAuthMod).Assembly,
                static () => new ResourceManagerLocaleResourceProvider(
                    "Everywhere.Mods.OpenAIOAuth.I18N.Strings",
                    typeof(OpenAIOAuthMod).Assembly)));

        var httpHandlerFactory = context.Services.GetRequiredService<IAuthenticationHttpHandlerFactory>();
        var launcher = context.Services.GetService<ILauncher>() ?? BetterBclLauncher.Shared;
        var storage = context.CreateProtectedStorage("openai-oauth");
        var authHttpClient = new HttpClient(httpHandlerFactory.CreateHandler(allowAutoRedirect: false, useCookies: false))
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        _authenticationClient = new ChatGptAuthenticationClient(
            storage,
            authHttpClient,
            (uri, ct) => LaunchBrowserAsync(launcher, uri, ct));
        await _authenticationClient.RestoreAsync(cancellationToken).ConfigureAwait(false);

        _catalogClient = new ChatGptModelCatalogClient(_authenticationClient, httpHandlerFactory);
        _authProvider = new OpenAIOAuthAuthenticationProvider(_authenticationClient, _catalogClient);

        var authRegistry = context.Services.GetRequiredService<IAuthenticationProviderRegistry>();
        _authRegistration = authRegistry.Register(context, _authProvider);

        foreach (var profile in _authenticationClient.ListProfiles())
        {
            if (profile is { Connected: true, CanUseChatGptPlan: true })
            {
                _catalogClient
                    .RefreshCatalogAsync(profile.Id.ToString("D"), CancellationToken.None)
                    .Detach(IExceptionHandler.DangerouslyIgnoreAllException);
            }
        }

        if (context.Services.GetService<IModSettingsRegistry>() is { } settingsRegistry)
        {
            var settings = new OpenAIOAuthSettings(authRegistry, context.Services.GetRequiredService<Settings>());
            _settingsRegistration = settingsRegistry.Register(context, () => settings.SettingsItems);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_settingsRegistration is { } settingsRegistration)
            {
                if (_context?.StopReason == ModStopReason.Exit)
                {
                    await settingsRegistration.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    await Dispatcher.UIThread.InvokeAsync(() => settingsRegistration.DisposeAsync().AsTask()).ConfigureAwait(false);
                }
            }

            if (_authRegistration is { } authRegistration)
            {
                await authRegistration.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _authProvider?.Dispose();
            _catalogClient?.Dispose();
            _authenticationClient?.Dispose();

            _settingsRegistration = null;
            _authRegistration = null;
            _catalogClient = null;
            _authProvider = null;
            _authenticationClient = null;
        }
    }

    private static async Task LaunchBrowserAsync(
        ILauncher launcher,
        Uri uri,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await launcher.LaunchUriAsync(uri).ConfigureAwait(false))
        {
            throw new AuthenticationException(
                new AuthenticationFailure(AuthenticationRecovery.RetryLater, "browser_launch_failed"));
        }
    }
}
