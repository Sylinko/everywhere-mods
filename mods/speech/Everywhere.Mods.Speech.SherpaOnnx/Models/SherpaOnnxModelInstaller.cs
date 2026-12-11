using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Common;
using Everywhere.Extensions;
using Microsoft.Extensions.Logging;

namespace Everywhere.Mods.Speech.SherpaOnnx.Models;

/// <summary>
/// Downloads, verifies, extracts, and validates Sherpa-ONNX Zipformer model packages inside mod data storage.
/// Tracks per-model installation and download progress independently of UI control lifetimes so page navigation
/// never cancels or resets in-flight downloads.
/// </summary>
public sealed partial class SherpaOnnxModelInstaller : ObservableObject, IDisposable
{
    private readonly string _dataDirectory;
    private readonly SherpaOnnxModelRegistry _registry;
    private readonly IFileDownloadService? _fileDownloadService;
    private readonly ILogger<SherpaOnnxModelInstaller> _logger;
    private readonly SemaphoreSlim _installGate = new(1, 1);
    private readonly Lock _trackGate = new();
    private readonly Dictionary<string, ModelTrack> _tracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _disposeCts = new();
    private bool _isDisposed;

    public SherpaOnnxModelInstaller(
        string dataDirectory,
        SherpaOnnxModelRegistry registry,
        IFileDownloadService? fileDownloadService,
        ILogger<SherpaOnnxModelInstaller> logger)
    {
        _dataDirectory = !string.IsNullOrWhiteSpace(dataDirectory) ?
            dataDirectory :
            throw new ArgumentException("Data directory cannot be null or whitespace.", nameof(dataDirectory));
        _registry = registry;
        _fileDownloadService = fileDownloadService;
        _logger = logger;

        foreach (var package in _registry.EnumerateAllPackages())
        {
            _tracks[package.Id] = new ModelTrack(package.Id, package.ArchiveSize);
        }
    }

    public event EventHandler<string>? ModelStateChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(IsInstalled))]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    public partial SherpaOnnxModelInstallState State { get; private set; } = SherpaOnnxModelInstallState.NotInstalled;

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string? CurrentModelId { get; private set; }

    [ObservableProperty]
    public partial Exception? LastException { get; private set; }

    public bool IsBusy => State is
        SherpaOnnxModelInstallState.Downloading or
        SherpaOnnxModelInstallState.Verifying or
        SherpaOnnxModelInstallState.Installing;

    public bool IsInstalled => State == SherpaOnnxModelInstallState.Installed;

    public bool CanInstall => !IsBusy && State != SherpaOnnxModelInstallState.Installed;

    public string GetInstalledModelPath(SherpaOnnxModelMetadata metadata) =>
        GetInstalledPackagePath(metadata);

    public string GetInstalledPackagePath(ISherpaOnnxModelPackage package) =>
        Path.Combine(GetInstalledRoot(), package.Id);

    public string GetModelsDirectory()
    {
        var root = GetInstalledRoot();
        Directory.CreateDirectory(root);
        return root;
    }

    public long CalculateInstalledStorageBytes()
    {
        var root = GetInstalledRoot();
        if (!Directory.Exists(root)) return 0L;

        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch
                {
                    // Skip files moving concurrently during install/uninstall.
                }
            }
        }
        catch
        {
            // Ignore directory enumeration races.
        }

        return total;
    }

    public SherpaOnnxModelStatus GetModelStatus(string? modelId = null)
    {
        var package = _registry.GetPackage(modelId);
        lock (_trackGate)
        {
            return GetOrCreateTrackLocked(package).Status;
        }
    }

    public async Task RefreshAllStatesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var package in _registry.EnumerateAllPackages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GetModelStatus(package.Id).IsBusy)
            {
                continue;
            }

            await RefreshStateCoreAsync(package, updateCurrentTracker: false, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<SherpaOnnxModelInstallState> RefreshStateAsync(
        string? modelId = null,
        CancellationToken cancellationToken = default
    )
    {
        var package = _registry.GetPackage(modelId);
        var existing = GetModelStatus(package.Id);
        if (existing.IsBusy)
        {
            SyncPrimaryProperties(existing, error: null);
            return existing.State;
        }

        return await RefreshStateCoreAsync(package, updateCurrentTracker: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> IsInstalledAsync(string? modelId = null, CancellationToken cancellationToken = default)
    {
        var package = _registry.GetPackage(modelId);
        return await IsInstalledModelValidAsync(package, GetInstalledPackagePath(package), cancellationToken).ConfigureAwait(false);
    }

    public void StartDownload(string? modelId = null)
    {
        if (_isDisposed) return;

        var package = _registry.GetPackage(modelId);
        CancellationTokenSource cts;
        lock (_trackGate)
        {
            var track = GetOrCreateTrackLocked(package);
            if (track.Status.IsBusy || _isDisposed) return;

            track.ActiveCts?.Dispose();
            cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            track.ActiveCts = cts;
            track.Status = new SherpaOnnxModelStatus(
                package.Id,
                SherpaOnnxModelInstallState.Downloading,
                0d,
                0L,
                package.ArchiveSize);
        }

        NotifyStatusUpdated(package.Id, exception: null, makePrimary: true);
        RunBackgroundDownloadAsync(package, cts).Detach();
    }

    public void CancelDownload(string? modelId = null)
    {
        var package = _registry.GetPackage(modelId);
        CancellationTokenSource? toCancel;
        lock (_trackGate)
        {
            toCancel = GetOrCreateTrackLocked(package).ActiveCts;
        }

        try
        {
            toCancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore races with completion disposal.
        }
    }

    public async Task<string> EnsureInstalledAsync(
        string? modelId = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        var package = _registry.GetPackage(modelId);
        Task<string>? inFlightTask = null;

        lock (_trackGate)
        {
            var track = GetOrCreateTrackLocked(package);
            if (track.ActiveTask is { IsCompleted: false } existingTask)
            {
                inFlightTask = existingTask;
            }
        }

        if (inFlightTask is not null)
        {
            return await inFlightTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return await InstallModelCoreAsync(package, progress, externalCts: null, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteModelAsync(string? modelId = null, CancellationToken cancellationToken = default)
    {
        var package = _registry.GetPackage(modelId);
        CancelDownload(package.Id);

        await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SafeDeleteDirectory(GetInstalledPackagePath(package));
            var archivePath = Path.Combine(GetArchiveRoot(), package.ArchiveFileName);
            if (File.Exists(archivePath))
            {
                File.Delete(archivePath);
            }

            SetTrackStatus(
                package.Id,
                SherpaOnnxModelInstallState.NotInstalled,
                progress: 0d,
                downloadedBytes: 0L,
                totalBytes: package.ArchiveSize,
                errorMessage: null,
                exception: null,
                makePrimary: string.Equals(CurrentModelId, package.Id, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _installGate.Release();
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        ModelStateChanged = null;
        _disposeCts.Cancel();

        lock (_trackGate)
        {
            foreach (var track in _tracks.Values)
            {
                track.ActiveCts?.Dispose();
                track.ActiveCts = null;
                track.ActiveTask = null;
            }
        }

        _disposeCts.Dispose();
        _installGate.Dispose();
    }

    internal static Task WriteManifestAsync(
        SherpaOnnxModelMetadata metadata,
        string modelRoot,
        CancellationToken cancellationToken = default
    ) => WritePackageManifestAsync(metadata, modelRoot, cancellationToken);

    private static async Task WritePackageManifestAsync(
        ISherpaOnnxModelPackage package,
        string modelRoot,
        CancellationToken cancellationToken = default
    )
    {
        var manifest = new InstalledModelManifest(package.Id, NormalizeSha256(package.ArchiveSha256), DateTimeOffset.UtcNow);
        await using var stream = File.Create(GetManifestPath(modelRoot));
        await JsonSerializer.SerializeAsync(
                stream,
                manifest,
                SherpaOnnxModelManifestJsonSerializerContext.Default.InstalledModelManifest,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task RunBackgroundDownloadAsync(ISherpaOnnxModelPackage package, CancellationTokenSource cts)
    {
        var task = InstallModelCoreAsync(package, progress: null, externalCts: cts, cts.Token);
        lock (_trackGate)
        {
            GetOrCreateTrackLocked(package).ActiveTask = task;
        }

        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancellation updates status inside InstallModelCoreAsync.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Background download failed for sherpa-onnx model {ModelId}.", package.Id);
        }
        finally
        {
            lock (_trackGate)
            {
                var track = GetOrCreateTrackLocked(package);
                if (ReferenceEquals(track.ActiveCts, cts))
                {
                    track.ActiveCts = null;
                }

                if (ReferenceEquals(track.ActiveTask, task))
                {
                    track.ActiveTask = null;
                }
            }

            cts.Dispose();
        }
    }

    private async Task<SherpaOnnxModelInstallState> RefreshStateCoreAsync(
        ISherpaOnnxModelPackage package,
        bool updateCurrentTracker,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var installedPath = GetInstalledPackagePath(package);
            var isValid = await IsInstalledModelValidAsync(package, installedPath, cancellationToken).ConfigureAwait(false);
            var nextState = isValid ? SherpaOnnxModelInstallState.Installed
                : Directory.Exists(installedPath) ? SherpaOnnxModelInstallState.Corrupted
                : SherpaOnnxModelInstallState.NotInstalled;

            if (GetModelStatus(package.Id).IsBusy)
            {
                return GetModelStatus(package.Id).State;
            }

            SetTrackStatus(
                package.Id,
                nextState,
                progress: nextState == SherpaOnnxModelInstallState.Installed ? 1d : 0d,
                downloadedBytes: nextState == SherpaOnnxModelInstallState.Installed ? package.ArchiveSize : 0L,
                totalBytes: package.ArchiveSize,
                errorMessage: null,
                exception: null,
                makePrimary: updateCurrentTracker);
            return nextState;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to refresh sherpa-onnx model install state for {ModelId}.", package.Id);
            SetTrackStatus(
                package.Id,
                SherpaOnnxModelInstallState.Corrupted,
                progress: 0d,
                downloadedBytes: 0L,
                totalBytes: package.ArchiveSize,
                errorMessage: ex.Message,
                exception: ex,
                makePrimary: updateCurrentTracker);
            return SherpaOnnxModelInstallState.Corrupted;
        }
    }

    private async Task<string> InstallModelCoreAsync(
        ISherpaOnnxModelPackage package,
        IProgress<double>? progress,
        CancellationTokenSource? externalCts,
        CancellationToken cancellationToken
    )
    {
        await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var installedPath = GetInstalledPackagePath(package);
            SetTrackStatus(
                package.Id,
                SherpaOnnxModelInstallState.Verifying,
                progress: 0d,
                downloadedBytes: 0L,
                totalBytes: package.ArchiveSize,
                errorMessage: null,
                exception: null,
                makePrimary: true);

            if (await IsInstalledModelValidAsync(package, installedPath, cancellationToken).ConfigureAwait(false))
            {
                SetTrackStatus(
                    package.Id,
                    SherpaOnnxModelInstallState.Installed,
                    progress: 1d,
                    downloadedBytes: package.ArchiveSize,
                    totalBytes: package.ArchiveSize,
                    errorMessage: null,
                    exception: null,
                    makePrimary: true);
                return installedPath;
            }

            if (_fileDownloadService is null)
            {
                throw new InvalidOperationException("No host file download service is available.");
            }

            var archivePath = await DownloadArchiveAsync(package, _fileDownloadService, progress, cancellationToken).ConfigureAwait(false);
            return await InstallArchiveAsync(package, archivePath, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            var fallback = Directory.Exists(GetInstalledPackagePath(package)) ?
                SherpaOnnxModelInstallState.Corrupted :
                SherpaOnnxModelInstallState.NotInstalled;
            SetTrackStatus(
                package.Id,
                fallback,
                progress: 0d,
                downloadedBytes: 0L,
                totalBytes: package.ArchiveSize,
                errorMessage: null,
                exception: ex,
                makePrimary: true);
            throw;
        }
        catch (Exception ex)
        {
            var currentState = GetModelStatus(package.Id).State;
            var nextState = currentState == SherpaOnnxModelInstallState.Downloading ? SherpaOnnxModelInstallState.DownloadFailed
                : Directory.Exists(GetInstalledPackagePath(package)) ? SherpaOnnxModelInstallState.Corrupted
                : SherpaOnnxModelInstallState.DownloadFailed;
            SetTrackStatus(
                package.Id,
                nextState,
                progress: 0d,
                downloadedBytes: 0L,
                totalBytes: package.ArchiveSize,
                errorMessage: ex.Message,
                exception: ex,
                makePrimary: true);
            throw;
        }
        finally
        {
            if (externalCts is not null)
            {
                lock (_trackGate)
                {
                    var track = GetOrCreateTrackLocked(package);
                    if (ReferenceEquals(track.ActiveCts, externalCts))
                    {
                        track.ActiveCts = null;
                    }
                }
            }

            _installGate.Release();
        }
    }

    private string GetInstalledRoot() => Path.Combine(_dataDirectory, "models");

    private string GetArchiveRoot() => Path.Combine(_dataDirectory, "archives");

    private string GetStagingRoot() => Path.Combine(_dataDirectory, "staging");

    private static string GetManifestPath(string modelRoot) => Path.Combine(modelRoot, "manifest.json");

    private ModelTrack GetOrCreateTrackLocked(ISherpaOnnxModelPackage package)
    {
        if (!_tracks.TryGetValue(package.Id, out var track))
        {
            track = new ModelTrack(package.Id, package.ArchiveSize);
            _tracks[package.Id] = track;
        }

        return track;
    }

    private void SetTrackStatus(
        string modelId,
        SherpaOnnxModelInstallState state,
        double progress,
        long downloadedBytes,
        long totalBytes,
        string? errorMessage,
        Exception? exception,
        bool makePrimary,
        double bytesPerSecond = 0d,
        TimeSpan? estimatedRemaining = null
    )
    {
        var package = _registry.GetPackage(modelId);
        lock (_trackGate)
        {
            var track = GetOrCreateTrackLocked(package);
            track.Status = new SherpaOnnxModelStatus(
                package.Id,
                state,
                progress,
                downloadedBytes,
                totalBytes,
                errorMessage,
                bytesPerSecond,
                estimatedRemaining);
        }

        NotifyStatusUpdated(package.Id, exception, makePrimary);
    }

    private void NotifyStatusUpdated(string modelId, Exception? exception, bool makePrimary)
    {
        if (_isDisposed) return;

        var status = GetModelStatus(modelId);
        if (makePrimary || string.Equals(CurrentModelId, modelId, StringComparison.OrdinalIgnoreCase))
        {
            SyncPrimaryProperties(status, exception);
        }

        ModelStateChanged?.Invoke(this, modelId);
    }

    private void SyncPrimaryProperties(SherpaOnnxModelStatus status, Exception? error)
    {
        CurrentModelId = status.ModelId;
        LastException = error;
        Progress = status.Progress;
        State = status.State;
    }

    private static async Task<bool> IsInstalledModelValidAsync(
        ISherpaOnnxModelPackage package,
        string installedPath,
        CancellationToken cancellationToken
    )
    {
        if (!Directory.Exists(installedPath)) return false;

        var manifestPath = GetManifestPath(installedPath);
        if (!File.Exists(manifestPath)) return false;

        InstalledModelManifest? manifest;
        await using (var stream = File.OpenRead(manifestPath))
        {
            manifest = await JsonSerializer.DeserializeAsync(
                    stream,
                    SherpaOnnxModelManifestJsonSerializerContext.Default.InstalledModelManifest,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (manifest is null ||
            !string.Equals(manifest.ModelId, package.Id, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(manifest.ArchiveSha256, NormalizeSha256(package.ArchiveSha256), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return package.EnumerateRequiredPaths()
            .All(relativePath => File.Exists(Path.Combine(installedPath, relativePath)));
    }

    private async Task<string> DownloadArchiveAsync(
        ISherpaOnnxModelPackage package,
        IFileDownloadService downloadService,
        IProgress<double>? progress,
        CancellationToken cancellationToken
    )
    {
        SetTrackStatus(
            package.Id,
            SherpaOnnxModelInstallState.Downloading,
            progress: 0d,
            downloadedBytes: 0L,
            totalBytes: package.ArchiveSize,
            errorMessage: null,
            exception: null,
            makePrimary: true);

        Directory.CreateDirectory(GetArchiveRoot());

        var archivePath = Path.Combine(GetArchiveRoot(), package.ArchiveFileName);
        var sources = package.Mirrors
            .Select(mirror => new FileDownloadSource(mirror.Url, mirror.SourceId))
            .ToList();

        var speedEstimator = new DownloadSpeedEstimator(package.ArchiveSize);
        var mergedProgress = new SynchronousProgress(p =>
        {
            var clamped = Math.Clamp(p, 0d, 1d);
            var downloadedBytes = (long)(clamped * package.ArchiveSize);
            var (bytesPerSecond, eta) = speedEstimator.Update(downloadedBytes);
            SetTrackStatus(
                package.Id,
                SherpaOnnxModelInstallState.Downloading,
                progress: clamped,
                downloadedBytes: downloadedBytes,
                totalBytes: package.ArchiveSize,
                errorMessage: null,
                exception: null,
                makePrimary: true,
                bytesPerSecond: bytesPerSecond,
                estimatedRemaining: eta);
            progress?.Report(clamped);
        });

        return await downloadService.DownloadAsync(
                new FileDownloadRequest(
                    archivePath,
                    sources,
                    package.ArchiveSize,
                    package.ArchiveSha256),
                mergedProgress,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<string> InstallArchiveAsync(
        ISherpaOnnxModelPackage package,
        string archivePath,
        CancellationToken cancellationToken
    )
    {
        SetTrackStatus(
            package.Id,
            SherpaOnnxModelInstallState.Verifying,
            progress: 1d,
            downloadedBytes: package.ArchiveSize,
            totalBytes: package.ArchiveSize,
            errorMessage: null,
            exception: null,
            makePrimary: true);

        var stagingRoot = Path.Combine(GetStagingRoot(), $"{package.Id}-{Guid.CreateVersion7():N}");
        var extractionPath = Path.Combine(stagingRoot, "extract");
        Directory.CreateDirectory(extractionPath);

        try
        {
            await VerifyArchiveHashAsync(archivePath, package.ArchiveSha256, cancellationToken).ConfigureAwait(false);

            SetTrackStatus(
                package.Id,
                SherpaOnnxModelInstallState.Installing,
                progress: 1d,
                downloadedBytes: package.ArchiveSize,
                totalBytes: package.ArchiveSize,
                errorMessage: null,
                exception: null,
                makePrimary: true);

            await ExtractArchiveAsync(archivePath, extractionPath, cancellationToken).ConfigureAwait(false);

            var extractedRoot = GetSingleRootOrSelf(extractionPath);
            var modelRoot = FindModelRoot(package, extractedRoot);
            foreach (var requiredFile in package.EnumerateRequiredPaths())
            {
                var path = Path.Combine(modelRoot, requiredFile);
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException($"Required model file is missing: {requiredFile}", path);
                }
            }

            await WritePackageManifestAsync(package, modelRoot, cancellationToken).ConfigureAwait(false);

            var finalPath = GetInstalledPackagePath(package);
            var oldPath = $"{finalPath}.old-{Guid.CreateVersion7():N}";
            Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
            if (Directory.Exists(finalPath))
            {
                Directory.Move(finalPath, oldPath);
            }

            Directory.Move(modelRoot, finalPath);
            SafeDeleteDirectory(oldPath);

            SetTrackStatus(
                package.Id,
                SherpaOnnxModelInstallState.Installed,
                progress: 1d,
                downloadedBytes: package.ArchiveSize,
                totalBytes: package.ArchiveSize,
                errorMessage: null,
                exception: null,
                makePrimary: true);
            return finalPath;
        }
        finally
        {
            SafeDeleteDirectory(stagingRoot);
        }
    }

    private static async Task VerifyArchiveHashAsync(
        string archivePath,
        string expectedSha256,
        CancellationToken cancellationToken
    )
    {
        await using var stream = File.OpenRead(archivePath);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        if (!string.Equals(actual, NormalizeSha256(expectedSha256), StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(archivePath);
            throw new InvalidOperationException($"Downloaded model archive hash mismatch: {Path.GetFileName(archivePath)}.");
        }
    }

    private static async Task ExtractArchiveAsync(
        string archivePath,
        string destinationPath,
        CancellationToken cancellationToken
    )
    {
        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await ZipFile.ExtractToDirectoryAsync(archivePath, destinationPath, overwriteFiles: true, cancellationToken).ConfigureAwait(false);
            return;
        }

        using var process = Process.Start(
            new ProcessStartInfo
            {
                FileName = "tar",
                ArgumentList = { "-xf", archivePath, "-C", destinationPath },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            });
        if (process is null)
        {
            throw new InvalidOperationException("Failed to start system tar tool for extracting model archive.");
        }

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var error = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"Archive extraction failed with exit code {process.ExitCode}: {error}");
        }
    }

    private static string GetSingleRootOrSelf(string extractionPath)
    {
        var entries = Directory.GetFileSystemEntries(extractionPath);
        return entries.Length == 1 && Directory.Exists(entries[0]) ? entries[0] : extractionPath;
    }

    private static string FindModelRoot(ISherpaOnnxModelPackage package, string searchRoot)
    {
        var required = package.EnumerateRequiredPaths().ToArray();
        if (required.All(rel => File.Exists(Path.Combine(searchRoot, rel))))
        {
            return searchRoot;
        }

        foreach (var dir in Directory.GetDirectories(searchRoot, "*", SearchOption.AllDirectories))
        {
            if (required.All(rel => File.Exists(Path.Combine(dir, rel))))
            {
                return dir;
            }
        }

        return searchRoot;
    }

    private static void SafeDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of staging/old model folders.
        }
    }

    private static string NormalizeSha256(string sha256) => sha256.Trim();

    private sealed class ModelTrack(string modelId, long totalBytes)
    {
        public SherpaOnnxModelStatus Status { get; set; } = new(
            modelId,
            SherpaOnnxModelInstallState.NotInstalled,
            0d,
            0L,
            totalBytes);

        public CancellationTokenSource? ActiveCts { get; set; }

        public Task<string>? ActiveTask { get; set; }
    }

    private sealed class SynchronousProgress(Action<double> handler) : IProgress<double>
    {
        public void Report(double value) => handler(value);
    }

    private sealed class DownloadSpeedEstimator(long totalBytes)
    {
        private static readonly TimeSpan SampleWindow = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan UpdateInterval = TimeSpan.FromMilliseconds(1000);

        private readonly List<(long Timestamp, long Bytes)> _samples = [];
        private long _lastTimestamp;
        private long _lastBytes;
        private double _smoothedBytesPerSecond;
        private TimeSpan? _lastEta;

        public (double BytesPerSecond, TimeSpan? EstimatedRemaining) Update(long downloadedBytes)
        {
            var now = Stopwatch.GetTimestamp();
            if (downloadedBytes < _lastBytes)
            {
                _samples.Clear();
                _smoothedBytesPerSecond = 0d;
                _lastEta = null;
                _lastTimestamp = 0L;
            }

            _lastBytes = downloadedBytes;
            _samples.Add((now, downloadedBytes));

            if (_samples.Count > 1 && Stopwatch.GetElapsedTime(_lastTimestamp, now) < UpdateInterval && _lastTimestamp != 0L)
            {
                return (_smoothedBytesPerSecond, _lastEta);
            }

            while (_samples.Count > 2 && Stopwatch.GetElapsedTime(_samples[1].Timestamp, now) >= SampleWindow)
            {
                _samples.RemoveAt(0);
            }

            var oldest = _samples[0];
            var elapsedSeconds = Stopwatch.GetElapsedTime(oldest.Timestamp, now).TotalSeconds;
            if (elapsedSeconds < 0.2d || downloadedBytes <= oldest.Bytes)
            {
                return (_smoothedBytesPerSecond, _lastEta);
            }

            var instantSpeed = (downloadedBytes - oldest.Bytes) / elapsedSeconds;
            _smoothedBytesPerSecond = _smoothedBytesPerSecond > 0d
                ? instantSpeed * 0.35d + _smoothedBytesPerSecond * 0.65d
                : instantSpeed;
            _lastTimestamp = now;

            _lastEta = _smoothedBytesPerSecond > 1d && downloadedBytes < totalBytes
                ? TimeSpan.FromSeconds(Math.Max(1d, (totalBytes - downloadedBytes) / _smoothedBytesPerSecond))
                : null;

            return (_smoothedBytesPerSecond, _lastEta);
        }
    }
}

internal sealed record InstalledModelManifest(
    string ModelId,
    string ArchiveSha256,
    DateTimeOffset InstalledAtUtc
);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(InstalledModelManifest))]
internal sealed partial class SherpaOnnxModelManifestJsonSerializerContext : JsonSerializerContext;
