using System.ComponentModel;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Extensions;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Abstractions.Audio;
using Everywhere.Mods.Speech.Audio;
using Everywhere.Mods.Speech.Configuration;
using Microsoft.Extensions.Logging;

namespace Everywhere.Mods.Speech.Services;

/// <summary>
/// Coordinates active speech recognition sessions across system-hosted, streaming, and batch engines
/// while managing microphone capture, audio levels, and collectible mod unload draining.
/// </summary>
public sealed partial class SpeechRecognitionService : ObservableObject, IAsyncDisposable
{
    private const int MaxBatchDurationSeconds = 120;

    private readonly SpeechSettings _settings;
    private readonly IMicrophoneDeviceManager? _audioDevices;
    private readonly ILogger<SpeechRecognitionService> _logger;
    private readonly SemaphoreSlim _stateGate = new(1, 1);

    private ActiveSession? _activeSession;
    private bool _isDisposed;

    /// <summary>
    /// Gets the current list of registered speech recognition engines.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<ISpeechRecognitionEngine> Engines { get; private set; } = [];

    /// <summary>
    /// Gets the active or fallback speech recognition engine.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable))]
    public partial ISpeechRecognitionEngine? SelectedEngine { get; private set; }

    /// <summary>
    /// Gets the current lifecycle status of the speech recognition pipeline.
    /// </summary>
    [ObservableProperty]
    public partial SpeechRecognitionStatus Status { get; private set; } = SpeechRecognitionStatus.NotAvailable;

    /// <summary>
    /// Gets the normalized RMS microphone input level in [0, 1].
    /// </summary>
    [ObservableProperty]
    public partial double AudioLevel { get; private set; }

    /// <summary>
    /// Gets whether a supported engine is currently available for dictation.
    /// </summary>
    public bool IsAvailable => SelectedEngine is { IsSupported: true };

    internal SpeechRecognitionService(
        SpeechSettings settings,
        IMicrophoneDeviceManager? audioDevices,
        ILogger<SpeechRecognitionService> logger
    )
    {
        _settings = settings;
        _audioDevices = audioDevices;
        _logger = logger;

        _settings.PropertyChanged += HandleSettingsPropertyChanged;
        SpeechRecognitionRegistry.EnginesChanged += HandleRegistryEnginesChanged;
        SpeechRecognitionRegistry.EngineRetiring += HandleRegistryEngineRetiringAsync;

        RefreshEngineSelection();
    }

    /// <summary>
    /// Starts a new speech recognition session using the active engine.
    /// Propagates <see cref="SpeechEngineNotReadyException"/> to callers so UI prompts can guide setup.
    /// </summary>
    public async Task StartSessionAsync(
        Action<string> onPreview,
        Action<string> onCommit,
        Action? onReset = null,
        Action<Exception>? onError = null,
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        var selectedEngine = SelectedEngine ?? throw new InvalidOperationException("No speech recognition engine is registered.");
        var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var captureCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);

        SpeechRecognitionRegistry.EngineLease? lease = null;
        ActiveSession? active = null;
        ISpeechRecognitionSession? session = null;
        IMicrophoneCapture? capture = null;
        var hasStartedPump = false;

        try
        {
            await _stateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_activeSession is not null)
                {
                    await StopActiveSessionLockedAsync(cancel: true).ConfigureAwait(false);
                }

                lease = SpeechRecognitionRegistry.TryAcquireLease(selectedEngine.Id, sessionCts)
                    ?? throw new InvalidOperationException($"Speech recognition engine '{selectedEngine.Id}' is unavailable.");

                active = new ActiveSession(lease, sessionCts, captureCts);
                _activeSession = active;
                UpdateStatusLocked(SpeechRecognitionStatus.Starting);
            }
            finally
            {
                _stateGate.Release();
            }

            await lease.Engine.InitializeAsync(sessionCts.Token).ConfigureAwait(false);

            var request = BuildRequest();
            session = await lease.Engine.CreateSessionAsync(request, sessionCts.Token).ConfigureAwait(false);
            active.Session = session;

            if (session is IStreamingSpeechRecognitionSession or IBatchSpeechRecognitionSession)
            {
                if (_audioDevices is null)
                {
                    throw new InvalidOperationException("No microphone device manager is available.");
                }

                capture = _audioDevices.CreateCapture(_settings.MicrophoneDeviceId, new HighPassFilterProcessor());
                active.Capture = capture;
                capture.AudioLevelChanged += HandleCaptureAudioLevelChanged;
            }

            var pumpTask = session switch
            {
                ISystemHostedSpeechRecognitionSession systemSession => RunSystemHostedAsync(
                    active,
                    systemSession,
                    onPreview,
                    onCommit,
                    onReset,
                    onError),
                IStreamingSpeechRecognitionSession streamingSession => RunStreamingAsync(
                    active,
                    streamingSession,
                    capture!,
                    onPreview,
                    onCommit,
                    onReset,
                    onError),
                IBatchSpeechRecognitionSession batchSession => RunBatchAsync(
                    active,
                    batchSession,
                    capture!,
                    request,
                    onCommit,
                    onError),
                _ => throw new NotSupportedException($"Unsupported speech session type '{session.GetType().FullName}'.")
            };

            if (capture is not null)
            {
                var captureOptions = session switch
                {
                    IStreamingSpeechRecognitionSession streaming => streaming.CaptureOptions,
                    IBatchSpeechRecognitionSession batch => batch.CaptureOptions,
                    _ => new MicrophoneCaptureOptions()
                };
                await capture.StartAsync(captureOptions, sessionCts.Token).ConfigureAwait(false);
            }

            active.SetPumpTask(pumpTask);
            pumpTask.Detach();
            hasStartedPump = true;
        }
        finally
        {
            if (!hasStartedPump)
            {
                if (capture is not null)
                {
                    capture.AudioLevelChanged -= HandleCaptureAudioLevelChanged;
                    await SafeDisposeAsync(capture).ConfigureAwait(false);
                }

                if (session is not null)
                {
                    await SafeDisposeAsync(session).ConfigureAwait(false);
                }

                await ClearActiveSessionIfSameAsync(active).ConfigureAwait(false);
                lease?.Dispose();
                captureCts.Dispose();
                sessionCts.Dispose();
            }
        }
    }

    /// <summary>
    /// Ends audio capture and requests finalization of any buffered or streaming hypotheses.
    /// </summary>
    public async Task StopSessionAsync()
    {
        ActiveSession? active;
        await _stateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            active = _activeSession;
            if (active is null) return;

            if (active.Session is IStreamingSpeechRecognitionSession or IBatchSpeechRecognitionSession)
            {
                PostUi(() =>
                {
                    if (Status == SpeechRecognitionStatus.Recording) Status = SpeechRecognitionStatus.Transcribing;
                });
            }
        }
        finally
        {
            _stateGate.Release();
        }

        await active.RequestStopAsync().ConfigureAwait(false);
        await active.AwaitPumpAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Immediately aborts the active recognition session without committing trailing hypotheses.
    /// </summary>
    public async Task CancelSessionAsync()
    {
        await _stateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopActiveSessionLockedAsync(cancel: true).ConfigureAwait(false);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _settings.PropertyChanged -= HandleSettingsPropertyChanged;
        SpeechRecognitionRegistry.EnginesChanged -= HandleRegistryEnginesChanged;
        SpeechRecognitionRegistry.EngineRetiring -= HandleRegistryEngineRetiringAsync;

        await CancelSessionAsync().ConfigureAwait(false);
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            try
            {
                await Dispatcher.UIThread.InvokeAsync(ClearStateOnUiThread).GetTask().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // UI dispatcher is shutting down during app exit.
            }
        }
        else
        {
            ClearStateOnUiThread();
        }

        _stateGate.Dispose();
    }

    private void ClearStateOnUiThread()
    {
        Engines = [];
        SelectedEngine = null;
        AudioLevel = 0d;
        Status = SpeechRecognitionStatus.NotAvailable;
    }

    private static SpeechRecognitionRequest BuildRequest() => new();

    private async Task RunSystemHostedAsync(
        ActiveSession active,
        ISystemHostedSpeechRecognitionSession session,
        Action<string> onPreview,
        Action<string> onCommit,
        Action? onReset,
        Action<Exception>? onError
    )
    {
        try
        {
            PostUi(() => Status = SpeechRecognitionStatus.Recording);

            await foreach (var update in session.RecognizeAsync(active.SessionCts.Token).ConfigureAwait(false))
            {
                HandleUpdate(update, onPreview, onCommit, onReset);
                if (update is SpeechRecognitionUpdate.Completed) break;
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop or cancellation.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "System-hosted speech recognition session failed.");
            InvokeUiCallback(() => onError?.Invoke(ex));
        }
        finally
        {
            await FinalizeActiveSessionAsync(active).ConfigureAwait(false);
        }
    }

    private async Task RunStreamingAsync(
        ActiveSession active,
        IStreamingSpeechRecognitionSession session,
        IMicrophoneCapture capture,
        Action<string> onPreview,
        Action<string> onCommit,
        Action? onReset,
        Action<Exception>? onError
    )
    {
        try
        {
            PostUi(() => Status = SpeechRecognitionStatus.Recording);

            await foreach (var update in session.RecognizeAsync(capture.Frames, active.SessionCts.Token).ConfigureAwait(false))
            {
                HandleUpdate(update, onPreview, onCommit, onReset);
                if (update is SpeechRecognitionUpdate.Completed) break;
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop or cancellation.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Streaming speech recognition session failed.");
            InvokeUiCallback(() => onError?.Invoke(ex));
        }
        finally
        {
            capture.AudioLevelChanged -= HandleCaptureAudioLevelChanged;
            await SafeDisposeAsync(capture).ConfigureAwait(false);
            await FinalizeActiveSessionAsync(active).ConfigureAwait(false);
        }
    }

    private async Task RunBatchAsync(
        ActiveSession active,
        IBatchSpeechRecognitionSession session,
        IMicrophoneCapture capture,
        SpeechRecognitionRequest request,
        Action<string> onCommit,
        Action<Exception>? onError
    )
    {
        var sampleRate = Math.Max(session.CaptureOptions.SampleRate, 8000);
        var maxSamples = sampleRate * MaxBatchDurationSeconds;
        var buffer = new List<float>(sampleRate * 8);

        try
        {
            PostUi(() => Status = SpeechRecognitionStatus.Recording);

            await foreach (var frame in capture.Frames.WithCancellation(active.SessionCts.Token).ConfigureAwait(false))
            {
                var span = frame.Samples.Span;
                if (span.IsEmpty) continue;

                var remaining = maxSamples - buffer.Count;
                if (remaining <= 0)
                {
                    await active.RequestStopAsync().ConfigureAwait(false);
                    break;
                }

                var take = Math.Min(remaining, span.Length);
                for (var i = 0; i < take; i++)
                {
                    buffer.Add(span[i]);
                }

                if (buffer.Count >= maxSamples)
                {
                    await active.RequestStopAsync().ConfigureAwait(false);
                    break;
                }
            }

            if (active.SessionCts.IsCancellationRequested || buffer.Count == 0) return;

            PostUi(() =>
            {
                AudioLevel = 0d;
                Status = SpeechRecognitionStatus.Transcribing;
            });

            await session.CompleteAsync(active.SessionCts.Token).ConfigureAwait(false);
            var text = await session.TranscribeAsync(
                    buffer.ToArray(),
                    sampleRate,
                    request,
                    active.SessionCts.Token)
                .ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(text))
            {
                var committed = text;
                InvokeUiCallback(() => onCommit(committed));
            }
        }
        catch (OperationCanceledException)
        {
            // Normal cancellation.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Batch speech recognition session failed.");
            InvokeUiCallback(() => onError?.Invoke(ex));
        }
        finally
        {
            capture.AudioLevelChanged -= HandleCaptureAudioLevelChanged;
            await SafeDisposeAsync(capture).ConfigureAwait(false);
            await FinalizeActiveSessionAsync(active).ConfigureAwait(false);
        }
    }

    private void HandleUpdate(
        SpeechRecognitionUpdate update,
        Action<string> onPreview,
        Action<string> onCommit,
        Action? onReset
    )
    {
        switch (update)
        {
            case SpeechRecognitionUpdate.Started:
                PostUi(() => Status = SpeechRecognitionStatus.Recording);
                break;
            case SpeechRecognitionUpdate.Processing:
                PostUi(() => Status = SpeechRecognitionStatus.Transcribing);
                break;
            case SpeechRecognitionUpdate.Partial partial:
                InvokeUiCallback(() => onPreview(partial.Text));
                break;
            case SpeechRecognitionUpdate.Committed committed:
                InvokeUiCallback(() => onCommit(committed.Text));
                break;
            case SpeechRecognitionUpdate.Reset:
                InvokeUiCallback(() => onReset?.Invoke());
                break;
            case SpeechRecognitionUpdate.Diagnostic diagnostic:
                _logger.Log(diagnostic.Level, "[SpeechEngine] {Message}", diagnostic.Message);
                break;
        }
    }

    private async Task FinalizeActiveSessionAsync(ActiveSession active)
    {
        if (active.Session is not null)
        {
            await SafeDisposeAsync(active.Session).ConfigureAwait(false);
        }

        await ClearActiveSessionIfSameAsync(active).ConfigureAwait(false);
        active.Lease.Dispose();
        active.CaptureCts.Dispose();
        active.SessionCts.Dispose();
    }

    private async Task ClearActiveSessionIfSameAsync(ActiveSession? active)
    {
        if (active is null) return;

        await _stateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(_activeSession, active))
            {
                _activeSession = null;
                UpdateStatusLocked(IsAvailable ? SpeechRecognitionStatus.Standby : SpeechRecognitionStatus.NotAvailable);
                PostUi(() => AudioLevel = 0d);
            }
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private async Task StopActiveSessionLockedAsync(bool cancel)
    {
        var active = _activeSession;
        if (active is null) return;

        if (cancel)
        {
            await active.SessionCts.CancelAsync().ConfigureAwait(false);
        }
        else
        {
            await active.RequestStopAsync().ConfigureAwait(false);
        }

        var pumpTask = active.PumpTask;
        _stateGate.Release();
        try
        {
            if (pumpTask is not null)
            {
                await pumpTask.ConfigureAwait(false);
            }
        }
        finally
        {
            await _stateGate.WaitAsync().ConfigureAwait(false);
        }
    }

    private void HandleCaptureAudioLevelChanged(float rmsLevel)
    {
        var scaled = Math.Clamp(rmsLevel * 4.5d, 0d, 1d);
        PostUi(() => AudioLevel = scaled);
    }

    private void HandleSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SpeechSettings.SelectedEngineId))
        {
            RefreshEngineSelection();
        }
    }

    private void HandleRegistryEnginesChanged(object? sender, EventArgs e) => RefreshEngineSelection();

    private async ValueTask HandleRegistryEngineRetiringAsync(string engineId)
    {
        ActiveSession? toAbort = null;
        await _stateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_activeSession is { } active &&
                string.Equals(active.Lease.Engine.Id, engineId, StringComparison.OrdinalIgnoreCase))
            {
                toAbort = active;
            }
        }
        finally
        {
            _stateGate.Release();
        }

        if (toAbort is not null)
        {
            await toAbort.SessionCts.CancelAsync().ConfigureAwait(false);
            await toAbort.AwaitPumpAsync().ConfigureAwait(false);
        }

        RefreshEngineSelection();
    }

    private void RefreshEngineSelection()
    {
        var snapshot = SpeechRecognitionRegistry.Engines;
        var selectedId = _settings.SelectedEngineId;
        var resolved = (!string.IsNullOrWhiteSpace(selectedId) ?
                snapshot.FirstOrDefault(e => string.Equals(e.Id, selectedId, StringComparison.OrdinalIgnoreCase)) :
                null)
            ?? snapshot.FirstOrDefault(e => e.IsSupported)
            ?? snapshot.FirstOrDefault();

        PostUi(() =>
        {
            Engines = snapshot;
            SelectedEngine = resolved;

            if (_activeSession is null)
            {
                Status = resolved is { IsSupported: true } ? SpeechRecognitionStatus.Standby : SpeechRecognitionStatus.NotAvailable;
            }
        });
    }

    private void UpdateStatusLocked(SpeechRecognitionStatus nextStatus) => PostUi(() => Status = nextStatus);

    private static void PostUi(Action action)
    {
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(action);
        }
        else
        {
            action();
        }
    }

    private static void InvokeUiCallback(Action action)
    {
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(action);
        }
        else
        {
            action();
        }
    }

    private static async ValueTask SafeDisposeAsync(IAsyncDisposable disposable)
    {
        try
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Swallow disposal exceptions during unwind.
        }
    }

    private sealed class ActiveSession(
        SpeechRecognitionRegistry.EngineLease lease,
        CancellationTokenSource sessionCts,
        CancellationTokenSource captureCts
    )
    {
        private int _stopRequested;

        public SpeechRecognitionRegistry.EngineLease Lease { get; } = lease;

        public CancellationTokenSource SessionCts { get; } = sessionCts;

        public CancellationTokenSource CaptureCts { get; } = captureCts;

        public ISpeechRecognitionSession? Session { get; set; }

        public IMicrophoneCapture? Capture { get; set; }

        public Task? PumpTask { get; private set; }

        public void SetPumpTask(Task pumpTask) => PumpTask = pumpTask;

        public async Task RequestStopAsync()
        {
            if (Interlocked.Exchange(ref _stopRequested, 1) != 0) return;

            if (Capture is not null)
            {
                try
                {
                    await Capture.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore stop races on teardown.
                }
            }

            if (Session is not null)
            {
                try
                {
                    await Session.CompleteAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore completion races on teardown.
                }
            }
        }

        public async Task AwaitPumpAsync()
        {
            if (PumpTask is { } pump)
            {
                await pump.ConfigureAwait(false);
            }
        }
    }
}
