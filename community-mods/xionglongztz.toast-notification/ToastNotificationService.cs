using Everywhere.Interop;
using Microsoft.Extensions.Logging;
using xionglongztz.ToastNotification.Internal;

namespace xionglongztz.ToastNotification;

internal interface IToastNotificationService : IDisposable
{
    bool IsAvailable { get; }
    Task<ToastResult> ShowAsync(ToastRequest request, CancellationToken cancellationToken);
    IDisposable Show(ToastRequest request, Action<ToastResult>? onCompleted);
}

/// <summary>
/// 通知服务：负责归一化请求、维护活动通知、图标解析与后端选择。
/// 所有成员均可从任意线程调用。
/// </summary>
internal sealed class ToastNotificationService : IToastNotificationService
{
    private const int MaxMessageLength = 800;
    private const int MaxTitleLength = 120;
    private const int MaxTagLength = 64;

    private readonly ILogger _logger;
    private readonly IToastBackend _backend;
    private readonly IconResolver _icons;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ToastEntry> _entries = new(StringComparer.Ordinal);
    private long _sequence;
    private bool _disposed;

    public bool IsAvailable
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && _backend.IsAvailable;
            }
        }
    }

    public ToastNotificationService(
        string installationDirectory,
        string dataDirectory,
        INativeHelper? nativeHelper,
        ILogger logger)
    {
        _logger = logger;
        _icons = new IconResolver(Path.Combine(installationDirectory, "Assets", "Icons"), Path.Combine(dataDirectory, "cache"), logger);
        _backend = ToastBackendFactory.Create(nativeHelper, logger);
    }

    public Task<ToastResult> ShowAsync(ToastRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var completion = new TaskCompletionSource<ToastResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.IsCancellationRequested)
        {
            completion.SetResult(new ToastResult(ToastResultKind.Canceled));
            return completion.Task;
        }

        var entry = Enqueue(request, completion, callback: null);
        if (entry is null)
        {
            completion.TrySetResult(new ToastResult(ToastResultKind.Unavailable));
            return completion.Task;
        }

        if (cancellationToken.CanBeCanceled)
        {
            entry.SetCancellation(cancellationToken);
        }

        return completion.Task;
    }

    public IDisposable Show(ToastRequest request, Action<ToastResult>? onCompleted)
    {
        ArgumentNullException.ThrowIfNull(request);

        var entry = Enqueue(request, completion: null, onCompleted);
        if (entry is not null)
        {
            return entry;
        }

        if (onCompleted is not null)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    onCompleted(new ToastResult(ToastResultKind.Unavailable));
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Toast completion callback threw.");
                }
            });
        }

        return NullDisposable.Instance;
    }

    public void Dispose()
    {
        List<ToastEntry> entries;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            entries = [.. _entries.Values];
            _entries.Clear();
        }

        foreach (var entry in entries)
        {
            entry.Complete(new ToastResult(ToastResultKind.Canceled), removeFromHistory: true);
        }

        try
        {
            _backend.Dispose();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to dispose the toast backend cleanly.");
        }
    }

    private ToastEntry? Enqueue(
        ToastRequest request,
        TaskCompletionSource<ToastResult>? completion,
        Action<ToastResult>? callback)
    {
        var title = NormalizeTitle(request.Title);
        var message = NormalizeMessage(request.Message);
        if (message.Length == 0)
        {
            throw new ArgumentException("Toast message must not be empty.", nameof(request));
        }

        var actions = request.Actions?
            .Where(static action => !string.IsNullOrWhiteSpace(action.Content))
            .Take(5)
            .ToArray() ?? [];

        string id;
        string tag;
        ToastEntry entry;
        ToastEntry? replaced;
        lock (_gate)
        {
            if (_disposed || !_backend.IsAvailable)
            {
                return null;
            }

            id = $"{Interlocked.Increment(ref _sequence):x}-{Guid.NewGuid().ToString("N")[..16]}";
            tag = Truncate(string.IsNullOrWhiteSpace(request.Tag) ? id : request.Tag.Trim(), MaxTagLength);
            entry = new ToastEntry(this, id, tag, completion, callback);
            _entries.Remove(tag, out replaced);
            _entries[tag] = entry;
        }

        replaced?.Complete(new ToastResult(ToastResultKind.Dismissed), removeFromHistory: true);

        var presentation = new ToastPresentation(
            id,
            tag,
            title,
            message,
            actions,
            _icons.Resolve(request.Icon),
            request.IsSilent,
            request.Duration,
            request.Expiration is { } expiration && expiration > TimeSpan.Zero ?
                DateTimeOffset.Now.Add(expiration) :
                null);

        try
        {
            _backend.Show(presentation, result => entry.Complete(result, removeFromHistory: false));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The toast backend failed to show a notification.");
            entry.Complete(new ToastResult(ToastResultKind.Failed), removeFromHistory: false);
        }

        return entry;
    }

    private void OnEntryCompleted(ToastEntry entry, bool removeFromHistory)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(entry.Tag, out var current) && ReferenceEquals(current, entry))
            {
                _entries.Remove(entry.Tag);
            }
        }

        if (removeFromHistory)
        {
            try
            {
                _backend.Remove(entry.Tag);
            }
            catch (Exception exception)
            {
                _logger.LogDebug(exception, "Failed to withdraw toast {Tag}.", entry.Tag);
            }
        }
    }

    private static string? NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var normalized = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length == 0 ? null : Truncate(normalized, MaxTitleLength);
    }

    private static string NormalizeMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        var lines = message
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static line => line.Length > 0);
        return Truncate(string.Join('\n', lines), MaxMessageLength);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 1)].TrimEnd() + "…";

    /// <summary>
    /// 一条活动通知；同时作为 <see cref="ToastNotificationApi.Show"/> 返回给调用方的撤销句柄。
    /// </summary>
    internal sealed class ToastEntry : IDisposable
    {
        private readonly ToastNotificationService _owner;
        private readonly TaskCompletionSource<ToastResult>? _completion;
        private readonly Action<ToastResult>? _callback;
        private CancellationTokenRegistration _registration;
        private int _completed;

        public string Id { get; }
        public string Tag { get; }

        public ToastEntry(
            ToastNotificationService owner,
            string id,
            string tag,
            TaskCompletionSource<ToastResult>? completion,
            Action<ToastResult>? callback)
        {
            _owner = owner;
            Id = id;
            Tag = tag;
            _completion = completion;
            _callback = callback;
        }

        public void SetCancellation(CancellationToken cancellationToken)
        {
            var registration = cancellationToken.Register(static state => ((ToastEntry)state!).Cancel(), this);
            _registration = registration;
            if (Volatile.Read(ref _completed) != 0)
            {
                registration.Unregister();
            }
        }

        public void Cancel() => Complete(new ToastResult(ToastResultKind.Canceled), removeFromHistory: true);

        public void Complete(ToastResult result, bool removeFromHistory)
        {
            if (Interlocked.Exchange(ref _completed, 1) != 0)
            {
                return;
            }

            _registration.Unregister();
            _owner.OnEntryCompleted(this, removeFromHistory);
            _completion?.TrySetResult(result);

            if (_callback is not null)
            {
                try
                {
                    _callback(result);
                }
                catch (Exception exception)
                {
                    _owner._logger.LogWarning(exception, "Toast completion callback threw.");
                }
            }
        }

        public void Dispose() => Complete(new ToastResult(ToastResultKind.Dismissed), removeFromHistory: true);
    }
}

/// <summary>
/// 把 <see cref="ToastIcon"/> 解析为可被 Toast 引用的 PNG 文件路径。
/// </summary>
internal sealed class IconResolver(string iconDirectory, string cacheDirectory, ILogger logger)
{
    private readonly Lock _gate = new();
    private string? _everywhereIconPath;
    private bool _everywhereResolved;

    public string? Resolve(ToastIcon icon)
    {
        if (icon == ToastIcon.None)
        {
            return null;
        }

        if (icon == ToastIcon.Everywhere)
        {
            return ResolveEverywhereIcon();
        }

        var fileName = icon switch
        {
            ToastIcon.Information => "info.png",
            ToastIcon.Warning => "warning.png",
            ToastIcon.Error => "error.png",
            ToastIcon.Success => "success.png",
            ToastIcon.Question => "question.png",
            ToastIcon.Shield => "shield.png",
            _ => null
        };

        if (fileName is null)
        {
            return null;
        }

        var path = Path.Combine(iconDirectory, fileName);
        if (File.Exists(path))
        {
            return path;
        }

        logger.LogDebug("Toast icon file {Path} was not found.", path);
        return null;
    }

    private string? ResolveEverywhereIcon()
    {
        lock (_gate)
        {
            if (_everywhereResolved)
            {
                return _everywhereIconPath;
            }

            _everywhereResolved = true;
            try
            {
                var target = Path.Combine(cacheDirectory, "everywhere-app-icon.png");
                if (File.Exists(target))
                {
                    _everywhereIconPath = target;
                    return target;
                }

                if (!OperatingSystem.IsWindows())
                {
                    return null;
                }

                var iconFile = Path.Combine(AppContext.BaseDirectory, "Everywhere.ico");
                if (!File.Exists(iconFile))
                {
                    logger.LogDebug("Host icon {Path} was not found; cannot extract the Everywhere toast icon.", iconFile);
                    return null;
                }

                Directory.CreateDirectory(cacheDirectory);
                var temp = target + ".tmp";
                using (var icon = new System.Drawing.Icon(iconFile, new System.Drawing.Size(128, 128)))
                using (var bitmap = icon.ToBitmap())
                {
                    bitmap.Save(temp, System.Drawing.Imaging.ImageFormat.Png);
                }

                File.Move(temp, target, overwrite: true);
                _everywhereIconPath = target;
                return target;
            }
            catch (Exception exception)
            {
                logger.LogDebug(exception, "Failed to prepare the Everywhere toast icon.");
                return null;
            }
        }
    }
}