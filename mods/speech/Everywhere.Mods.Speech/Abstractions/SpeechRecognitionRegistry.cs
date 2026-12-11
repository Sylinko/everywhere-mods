using Everywhere.Mods.Speech.Abstractions.Audio;

namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Thread-safe registry where built-in and extension mods register <see cref="ISpeechRecognitionEngine"/>
/// implementations and track active session leases so collectible mods can hot-unload cleanly.
/// </summary>
public static class SpeechRecognitionRegistry
{
    private static readonly Lock Gate = new();
    private static readonly List<EngineRegistration> Registrations = [];
    private static readonly Dictionary<string, EngineRegistration> ById = new(StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<ISpeechRecognitionEngine> _snapshot = [];

    /// <summary>
    /// Gets a point-in-time snapshot of currently registered speech recognition engines.
    /// </summary>
    public static IReadOnlyList<ISpeechRecognitionEngine> Engines
    {
        get
        {
            lock (Gate)
            {
                return _snapshot;
            }
        }
    }

    /// <summary>
    /// Gets the shared microphone device manager provided by the base speech mod while active.
    /// </summary>
    public static IMicrophoneDeviceManager? AudioDevices { get; internal set; }

    /// <summary>
    /// Raised after engines are registered or unregistered.
    /// </summary>
    public static event EventHandler? EnginesChanged;

    /// <summary>
    /// Raised before an engine finishes unregistering so hosts can detach UI controls bound to the engine.
    /// </summary>
    internal static event Func<string, ValueTask>? EngineRetiring;

    /// <summary>
    /// Registers a speech recognition engine and returns a handle whose asynchronous disposal
    /// cancels and drains active sessions before removing the engine.
    /// </summary>
    public static IAsyncDisposable RegisterEngine(ISpeechRecognitionEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ValidateEngineId(engine.Id);

        EngineRegistration registration;
        lock (Gate)
        {
            if (ById.ContainsKey(engine.Id))
            {
                throw new InvalidOperationException($"Speech recognition engine '{engine.Id}' is already registered.");
            }

            registration = new EngineRegistration(engine);
            Registrations.Add(registration);
            ById.Add(engine.Id, registration);
            RebuildSnapshotLocked();
        }

        EnginesChanged?.Invoke(null, EventArgs.Empty);
        return registration;
    }

    /// <summary>
    /// Finds a currently active engine by identifier, or returns <see langword="null"/> if absent or retiring.
    /// </summary>
    public static ISpeechRecognitionEngine? TryGetEngine(string? engineId)
    {
        if (string.IsNullOrWhiteSpace(engineId)) return null;

        lock (Gate)
        {
            return ById.TryGetValue(engineId.Trim(), out var registration)
                ? registration.TryGetEngineLocked()
                : null;
        }
    }

    internal static EngineLease? TryAcquireLease(string? engineId, CancellationTokenSource sessionCts)
    {
        if (string.IsNullOrWhiteSpace(engineId)) return null;

        lock (Gate)
        {
            return ById.TryGetValue(engineId.Trim(), out var registration)
                ? registration.TryAcquireLeaseLocked(sessionCts)
                : null;
        }
    }

    internal static void ClearForUnload()
    {
        lock (Gate)
        {
            AudioDevices = null;
            _snapshot = [];
            Registrations.Clear();
            ById.Clear();
            EnginesChanged = null;
            EngineRetiring = null;
        }
    }

    private static void ValidateEngineId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Speech recognition engine id cannot be null or whitespace.", nameof(id));
        }

        if (id.Trim() != id)
        {
            throw new ArgumentException("Speech recognition engine id cannot have leading or trailing whitespace.", nameof(id));
        }
    }

    private static void RebuildSnapshotLocked()
    {
        var list = new List<ISpeechRecognitionEngine>(Registrations.Count);
        foreach (var registration in Registrations)
        {
            if (registration.TryGetEngineLocked() is { } engine)
            {
                list.Add(engine);
            }
        }

        _snapshot = [.. list];
    }

    internal sealed class EngineLease : IDisposable
    {
        private EngineRegistration? _owner;
        private CancellationTokenSource? _sessionCts;

        public ISpeechRecognitionEngine Engine { get; }

        internal EngineLease(EngineRegistration owner, ISpeechRecognitionEngine engine, CancellationTokenSource sessionCts)
        {
            _owner = owner;
            Engine = engine;
            _sessionCts = sessionCts;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            var cts = Interlocked.Exchange(ref _sessionCts, null);
            owner?.ReleaseLease(cts);
        }
    }

    internal sealed class EngineRegistration(ISpeechRecognitionEngine engine) : IAsyncDisposable
    {
        private readonly HashSet<CancellationTokenSource> _activeSessions = [];
        private ISpeechRecognitionEngine? _engine = engine;
        private TaskCompletionSource? _drainedTcs;
        private int _activeLeases;
        private bool _isRetiring;
        private Task? _disposeTask;

        internal ISpeechRecognitionEngine? TryGetEngineLocked() => _isRetiring ? null : _engine;

        internal EngineLease? TryAcquireLeaseLocked(CancellationTokenSource sessionCts)
        {
            if (_isRetiring || _engine is null) return null;

            _activeLeases++;
            _activeSessions.Add(sessionCts);
            return new EngineLease(this, _engine, sessionCts);
        }

        internal void ReleaseLease(CancellationTokenSource? sessionCts)
        {
            TaskCompletionSource? toComplete = null;
            lock (Gate)
            {
                if (sessionCts is not null)
                {
                    _activeSessions.Remove(sessionCts);
                }

                if (_activeLeases > 0)
                {
                    _activeLeases--;
                }

                if (_isRetiring && _activeLeases == 0)
                {
                    toComplete = _drainedTcs;
                }
            }

            toComplete?.TrySetResult();
        }

        public ValueTask DisposeAsync()
        {
            Task disposeTask;
            lock (Gate)
            {
                if (_disposeTask is not null)
                {
                    return new ValueTask(_disposeTask);
                }

                _disposeTask = DisposeCoreAsync();
                disposeTask = _disposeTask;
            }

            return new ValueTask(disposeTask);
        }

        private async Task DisposeCoreAsync()
        {
            string engineId;
            CancellationTokenSource[] activeTokens;
            Task? waitForDrain = null;

            lock (Gate)
            {
                var current = _engine;
                if (current is null) return;

                engineId = current.Id;
                _isRetiring = true;
                activeTokens = [.. _activeSessions];
                if (_activeLeases > 0)
                {
                    _drainedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    waitForDrain = _drainedTcs.Task;
                }

                ById.Remove(engineId);
                Registrations.Remove(this);
                RebuildSnapshotLocked();
            }

            foreach (var cts in activeTokens)
            {
                try
                {
                    // ReSharper disable once MethodHasAsyncOverload
                    cts.Cancel();
                }
                catch (ObjectDisposedException) { }
            }

            if (waitForDrain is not null)
            {
                await waitForDrain.ConfigureAwait(false);
            }

            if (EngineRetiring is { } retiringHandlers)
            {
                foreach (var handler in retiringHandlers.GetInvocationList().Cast<Func<string, ValueTask>>())
                {
                    await handler(engineId).ConfigureAwait(false);
                }
            }

            lock (Gate)
            {
                _engine = null;
            }

            EnginesChanged?.Invoke(null, EventArgs.Empty);
        }
    }
}
