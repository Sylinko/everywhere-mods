using System.Reflection;
using Everywhere.Navigation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace xionglongztz.FileContextMenu;

/// <summary>
/// Adds a handler for this mod's <c>sylinko-everywhere://</c> host to the host's <see cref="UrlProtocolRouter"/>.
/// The router keeps its handlers in a private dictionary and exposes no public registration API, so the handler
/// is added under a host name owned by this mod and removed again on dispose. Existing handlers are never changed.
/// </summary>
internal sealed class UrlProtocolHandlerRegistration : IDisposable
{
    private const string HandlersFieldName = "_handlers";

    private Dictionary<string, IUrlProtocolHandler>? _handlers;
    private IUrlProtocolHandler? _handler;
    private string? _host;
    private bool _disposed;

    private UrlProtocolHandlerRegistration(Dictionary<string, IUrlProtocolHandler> handlers, string host, IUrlProtocolHandler handler)
    {
        _handlers = handlers;
        _host = host;
        _handler = handler;
    }

    public static UrlProtocolHandlerRegistration? TryRegister(IServiceProvider services, IUrlProtocolHandler handler, ILogger logger)
    {
        try
        {
            var router = services.GetService<UrlProtocolRouter>();
            if (router is null)
            {
                logger.LogDebug("UrlProtocolRouter is not available; URL protocol activation is disabled.");
                return null;
            }

            var field = typeof(UrlProtocolRouter).GetField(HandlersFieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field?.GetValue(router) is not Dictionary<string, IUrlProtocolHandler> handlers)
            {
                logger.LogWarning("The host UrlProtocolRouter layout is not recognised; URL protocol activation is disabled.");
                return null;
            }

            if (handlers.TryGetValue(handler.Host, out var existing) && !ReferenceEquals(existing, handler))
            {
                logger.LogWarning("A URL protocol handler for host '{Host}' is already registered; it was left untouched.", handler.Host);
                return null;
            }

            handlers[handler.Host] = handler;
            return new UrlProtocolHandlerRegistration(handlers, handler.Host, handler);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to register the URL protocol handler; URL protocol activation is disabled.");
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var handlers = _handlers;
        var host = _host;
        var handler = _handler;
        _handlers = null;
        _host = null;
        _handler = null;
        if (handlers is null || host is null || handler is null) return;

        try
        {
            if (handlers.TryGetValue(host, out var current) && ReferenceEquals(current, handler))
            {
                handlers.Remove(host);
            }
        }
        catch
        {
            // Best effort: the router is host-owned and must stay usable.
        }
    }
}