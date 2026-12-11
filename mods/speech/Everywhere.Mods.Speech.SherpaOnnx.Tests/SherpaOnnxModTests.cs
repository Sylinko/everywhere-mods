using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.Modding;
using Everywhere.Modding.Abstractions;
using Everywhere.Modding.Testing;
using Everywhere.ViewModels;
using Everywhere.Views.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Everywhere.Mods.Speech.SherpaOnnx.Tests;

[TestFixture]
public sealed class SherpaOnnxModTests
{
    private const string SpeechAsm = "Everywhere.Mods.Speech";
    private const string SherpaAsm = "Everywhere.Mods.Speech.SherpaOnnx";
    private const string SherpaEngineId = "sherpa-onnx";

    [EverywhereModTest]
    public void ModelRegistry_ContainsOnlyZipformerStreamingModels()
    {
        AssertRegistryOnlyZipformer();
    }

    [EverywhereModTest]
    public async Task ModelInstaller_TracksInstalledCorruptedAndDeletedStates()
    {
        await VerifyInstallerStatesAsync();
    }

    [EverywhereModTest]
    public async Task EngineCreateSession_WhenModelMissing_ThrowsSpeechEngineNotReadyException()
    {
        await VerifyMissingModelThrowsAsync();
    }

    [EverywhereModTest]
    public async Task ModelInstaller_RefreshDoesNotClobberInFlightDownloadAndCancelStopsIt()
    {
        await VerifyInFlightDownloadPreservedAsync();
    }

    [EverywhereModTest]
    public async Task DualMod_LoadsAndHotUnloadsIndependentlyWithoutRestartRequired()
    {
        var context = ModTestHost.Current;

        Assert.That(context.Mods.TryGetInfo("everywhere.speech", out var baseInfo), Is.True);
        Assert.That(baseInfo?.State, Is.EqualTo(ModState.Active));
        Assert.That(context.Mods.TryGetInfo("everywhere.speech.sherpa-onnx", out var sherpaInfo), Is.True);
        Assert.That(sherpaInfo?.State, Is.EqualTo(ModState.Active));

        AssertSherpaRegisteredWithSettings();

        if (context.Services.GetService<MainViewModel>() is { } mainViewModel)
        {
            mainViewModel.NavigateTo($"{nameof(SettingsPage)}/SpeechRecognition");
            Assert.That(mainViewModel.SelectedItem, Is.Not.Null);
        }

        // 1. Unload only the derived Sherpa-ONNX mod while keeping everywhere.speech running.
        var unloadSherpa = await context.ModManager.SetEnabledAsync("everywhere.speech.sherpa-onnx", isEnabled: false);
        Assert.That(unloadSherpa.Status, Is.EqualTo(ModOperationStatus.Applied));
        Assert.That(context.ModManager.IsRestartRequired, Is.False);
        Assert.That(context.ModManager.RestartDiagnostics, Is.Empty);

        AssertSherpaRemovedWhileBaseActive();

        // 2. Unload base speech mod cleanly afterward.
        var unloadBase = await context.ModManager.SetEnabledAsync("everywhere.speech", isEnabled: false);
        var restartDiagText = string.Join(" | ", context.ModManager.RestartDiagnostics.Select(d => $"{d.Code}: {d.Detail}"));
        Assert.That(unloadBase.Status, Is.EqualTo(ModOperationStatus.Applied), $"Restart diagnostics: {restartDiagText}");
        Assert.That(context.ModManager.IsRestartRequired, Is.False, $"Restart diagnostics: {restartDiagText}");
        Assert.That(context.ModManager.RestartDiagnostics, Is.Empty);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertRegistryOnlyZipformer()
    {
        var registryType = ModReflection.GetType(SherpaAsm, "Everywhere.Mods.Speech.SherpaOnnx.Models.SherpaOnnxModelRegistry");
        var defaultModelId = (string)registryType.GetField("DefaultModelId", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var registry = Activator.CreateInstance(registryType)!;
        var models = ((IEnumerable)registryType.GetProperty("Models")!.GetValue(registry)!).Cast<object>().ToList();
        var defaultModel = registryType.GetMethod("GetDefaultModel")!.Invoke(registry, null)!;
        var idProp = models[0].GetType().GetProperty("Id")!;

        Assert.That(models, Has.Count.EqualTo(4));
        Assert.That((string)idProp.GetValue(defaultModel)!, Is.EqualTo(defaultModelId));
        Assert.That(models.All(m => ((string)idProp.GetValue(m)!).Contains("zipformer", StringComparison.OrdinalIgnoreCase)), Is.True);
        Assert.That(models.Any(m => ((string)idProp.GetValue(m)!).Contains("sense", StringComparison.OrdinalIgnoreCase)), Is.False);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task VerifyInstallerStatesAsync()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"sherpa-installer-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var sherpa = ModReflection.GetLoadedAssembly(SherpaAsm);
            var registryType = sherpa.GetType("Everywhere.Mods.Speech.SherpaOnnx.Models.SherpaOnnxModelRegistry", true)!;
            var installerType = sherpa.GetType("Everywhere.Mods.Speech.SherpaOnnx.Models.SherpaOnnxModelInstaller", true)!;

            var registry = Activator.CreateInstance(registryType)!;
            var loggerType = typeof(NullLogger<>).MakeGenericType(installerType);
            var logger = loggerType.GetField("Instance", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            var installer = Activator.CreateInstance(installerType, [tempRoot, registry, null, logger])!;

            var model = registryType.GetMethod("GetDefaultModel")!.Invoke(registry, null)!;
            var modelId = (string)model.GetType().GetProperty("Id")!.GetValue(model)!;
            var refreshMethod = installerType.GetMethod("RefreshStateAsync")!;
            var getPathMethod = installerType.GetMethod("GetInstalledModelPath")!;
            var writeManifestMethod = installerType.GetMethod("WriteManifestAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var deleteMethod = installerType.GetMethod("DeleteModelAsync")!;

            async Task<string> RefreshStateAsync()
            {
                var task = (Task)refreshMethod.Invoke(installer, [modelId, CancellationToken.None])!;
                await task.ConfigureAwait(false);
                return task.GetType().GetProperty("Result")!.GetValue(task)!.ToString()!;
            }

            Assert.That(await RefreshStateAsync(), Is.EqualTo("NotInstalled"));

            var modelRoot = (string)getPathMethod.Invoke(installer, [model])!;
            Directory.CreateDirectory(modelRoot);
            Assert.That(await RefreshStateAsync(), Is.EqualTo("Corrupted"));

            var requiredFiles = model.GetType().GetProperty("RequiredFiles")!.GetValue(model)!;
            var enumeratePaths = (IEnumerable<string>)requiredFiles.GetType().GetMethod("EnumerateRequiredPaths")!.Invoke(requiredFiles, null)!;
            foreach (var relPath in enumeratePaths)
            {
                var fullPath = Path.Combine(modelRoot, relPath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                await File.WriteAllBytesAsync(fullPath, [1, 2, 3]);
            }

            await ((Task)writeManifestMethod.Invoke(null, [model, modelRoot, CancellationToken.None])!).ConfigureAwait(false);
            Assert.That(await RefreshStateAsync(), Is.EqualTo("Installed"));

            await ((Task)deleteMethod.Invoke(installer, [modelId, CancellationToken.None])!).ConfigureAwait(false);
            Assert.That(await RefreshStateAsync(), Is.EqualTo("NotInstalled"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task VerifyMissingModelThrowsAsync()
    {
        var speech = ModReflection.GetLoadedAssembly(SpeechAsm);
        var registryType = speech.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionRegistry", true)!;
        var requestType = speech.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionRequest", true)!;
        var notReadyType = speech.GetType("Everywhere.Mods.Speech.Abstractions.SpeechEngineNotReadyException", true)!;

        var engine = registryType.GetMethod("TryGetEngine")!.Invoke(null, [SherpaEngineId]);
        Assert.That(engine, Is.Not.Null);

        var request = Activator.CreateInstance(requestType, [null])!;
        var createTask = (Task)engine!.GetType().GetMethod("CreateSessionAsync")!.Invoke(engine, [request, CancellationToken.None])!;

        Exception? captured = null;
        try
        {
            await createTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            captured = ex;
        }

        Assert.That(captured, Is.Not.Null);
        Assert.That(captured!.GetType().FullName, Is.EqualTo(notReadyType.FullName));
        Assert.That(captured.GetType().GetProperty("EngineId")!.GetValue(captured), Is.EqualTo(SherpaEngineId));
        Assert.That(captured.GetType().GetProperty("ShouldOpenSettings")!.GetValue(captured), Is.True);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertSherpaRegisteredWithSettings()
    {
        var registryType = ModReflection.GetType(SpeechAsm, "Everywhere.Mods.Speech.Abstractions.SpeechRecognitionRegistry");
        var engine = registryType.GetMethod("TryGetEngine")!.Invoke(null, [SherpaEngineId]);
        Assert.That(engine, Is.Not.Null);

        var descriptor = engine!.GetType().GetProperty("Descriptor")!.GetValue(engine)!;
        var caps = descriptor.GetType().GetProperty("Capabilities")!.GetValue(descriptor)!.ToString()!;
        Assert.That(caps, Does.Contain("Offline"));
        Assert.That(caps, Does.Contain("Streaming"));

        var settingsItems = engine.GetType().GetMethod("CreateSettingsItems")!.Invoke(engine, null) as SettingsItems;
        Assert.That(settingsItems, Is.Not.Null);
        Assert.That(settingsItems!.Count, Is.GreaterThan(0));
        Assert.That(settingsItems[0], Is.TypeOf<SettingsGroupItem>());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task VerifyInFlightDownloadPreservedAsync()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"sherpa-download-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var downloadService = new ControlledDownloadService();
        try
        {
            var sherpa = ModReflection.GetLoadedAssembly(SherpaAsm);
            var registryType = sherpa.GetType("Everywhere.Mods.Speech.SherpaOnnx.Models.SherpaOnnxModelRegistry", true)!;
            var installerType = sherpa.GetType("Everywhere.Mods.Speech.SherpaOnnx.Models.SherpaOnnxModelInstaller", true)!;

            var registry = Activator.CreateInstance(registryType)!;
            var loggerType = typeof(NullLogger<>).MakeGenericType(installerType);
            var logger = loggerType.GetField("Instance", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            using var installer = (IDisposable)Activator.CreateInstance(installerType, [tempRoot, registry, downloadService, logger])!;

            var defaultModel = registryType.GetMethod("GetDefaultModel")!.Invoke(registry, null)!;
            var modelId = (string)defaultModel.GetType().GetProperty("Id")!.GetValue(defaultModel)!;

            installerType.GetMethod("StartDownload")!.Invoke(installer, [modelId]);
            await downloadService.Started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            downloadService.ReportProgress(0.42);

            await ((Task)installerType.GetMethod("RefreshStateAsync")!.Invoke(installer, [modelId, CancellationToken.None])!)
                .ConfigureAwait(false);
            await ((Task)installerType.GetMethod("RefreshAllStatesAsync")!.Invoke(installer, [CancellationToken.None])!)
                .ConfigureAwait(false);

            var status = installerType.GetMethod("GetModelStatus")!.Invoke(installer, [modelId])!;
            var stateName = status.GetType().GetProperty("State")!.GetValue(status)!.ToString();
            var progress = (double)status.GetType().GetProperty("Progress")!.GetValue(status)!;

            Assert.That(stateName, Is.EqualTo("Downloading"));
            Assert.That(progress, Is.EqualTo(0.42).Within(0.001));

            installerType.GetMethod("CancelDownload")!.Invoke(installer, [modelId]);
            await downloadService.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        finally
        {
            downloadService.Release();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private sealed class ControlledDownloadService : IFileDownloadService
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IProgress<double>? _progress;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReportProgress(double value) => _progress?.Report(value);

        public void Release() => _release.TrySetResult();

        public async Task<string> DownloadAsync(
            FileDownloadRequest request,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            _progress = progress;
            Started.TrySetResult();
            using var reg = cancellationToken.Register(() => Canceled.TrySetResult());
            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return request.DestinationPath;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertSherpaRemovedWhileBaseActive()
    {
        var registryType = ModReflection.GetType(SpeechAsm, "Everywhere.Mods.Speech.Abstractions.SpeechRecognitionRegistry");
        var engine = registryType.GetMethod("TryGetEngine")!.Invoke(null, [SherpaEngineId]);
        var audioDevices = registryType.GetProperty("AudioDevices")!.GetValue(null);

        Assert.That(engine, Is.Null);
        Assert.That(audioDevices, Is.Not.Null);
    }
}
