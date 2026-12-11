using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Everywhere.Collections;
using Everywhere.Common.Notification;
using Everywhere.I18N;
using Everywhere.Modding.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Everywhere.Mods.Speech.Tests;

[TestFixture]
public sealed class SpeechRecognitionServiceTests
{
    private const string ModAsm = "Everywhere.Mods.Speech";

    [EverywhereModTest]
    public async Task SystemHostedSession_StreamsPartialAndCommittedUpdates()
    {
        var asm = ModReflection.GetLoadedAssembly(ModAsm);
        var sessionIface = asm.GetType("Everywhere.Mods.Speech.Abstractions.ISystemHostedSpeechRecognitionSession", true)!;
        var updateBase = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionUpdate", true)!;
        var startedType = updateBase.GetNestedType("Started", BindingFlags.Public)!;
        var partialType = updateBase.GetNestedType("Partial", BindingFlags.Public)!;
        var committedType = updateBase.GetNestedType("Committed", BindingFlags.Public)!;
        var completedType = updateBase.GetNestedType("Completed", BindingFlags.Public)!;

        var enumHelper = typeof(SpeechRecognitionServiceTests)
            .GetMethod(nameof(CreateUpdateStreamGeneric), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(updateBase);

        var items = new object[]
        {
            Activator.CreateInstance(startedType)!,
            Activator.CreateInstance(partialType, "hel")!,
            Activator.CreateInstance(partialType, "hello")!,
            Activator.CreateInstance(committedType, "hello world")!,
            Activator.CreateInstance(completedType)!
        };

        var session = ModReflection.CreateInterfaceProxy(
            sessionIface,
            (methodName, _) => methodName switch
            {
                "RecognizeAsync" => enumHelper.Invoke(null, [items]),
                "CompleteAsync" => ValueTask.CompletedTask,
                "DisposeAsync" => ValueTask.CompletedTask,
                _ => null
            });

        var engine = CreateFakeEngine(asm, "test-system", capabilitiesFlag: 2 | 4, () => Task.FromResult(session));
        await using var engineReg = RegisterEngine(asm, engine);
        await using var service = CreateService(asm, "test-system", audioManager: null);

        var previews = new List<string>();
        var commits = new List<string>();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        ((INotifyPropertyChanged)service).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == "Status" &&
                GetPropertyString(service, "Status") == "Standby" &&
                commits.Count > 0)
            {
                completed.TrySetResult();
            }
        };

        await InvokeStartAsync(service, text => previews.Add(text), text => commits.Add(text));
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(previews, Is.EqualTo(["hel", "hello"]));
        Assert.That(commits, Is.EqualTo(["hello world"]));
        Assert.That(GetPropertyString(service, "Status"), Is.EqualTo("Standby"));
    }

    [EverywhereModTest]
    public async Task BatchSession_TransitionsToTranscribingThenCommitsFinalText()
    {
        var asm = ModReflection.GetLoadedAssembly(ModAsm);
        var sessionIface = asm.GetType("Everywhere.Mods.Speech.Abstractions.IBatchSpeechRecognitionSession", true)!;
        var captureOptionsType = asm.GetType("Everywhere.Mods.Speech.Abstractions.Audio.MicrophoneCaptureOptions", true)!;
        var captureOptions = Activator.CreateInstance(captureOptionsType, [null, 16000, 1, 320])!;

        var session = ModReflection.CreateInterfaceProxy(
            sessionIface,
            (methodName, args) => methodName switch
            {
                "get_CaptureOptions" => captureOptions,
                "TranscribeAsync" => HandleBatchTranscribe(args!),
                "CompleteAsync" => ValueTask.CompletedTask,
                "DisposeAsync" => ValueTask.CompletedTask,
                _ => null
            });

        var engine = CreateFakeEngine(asm, "test-batch", capabilitiesFlag: 8 | 64, () => Task.FromResult(session));
        await using var engineReg = RegisterEngine(asm, engine);
        var (audioManager, firstFrame) = CreateFakeAudioManager(asm);
        await using var service = CreateService(asm, "test-batch", audioManager);

        var observedStatuses = new List<string>();
        ((INotifyPropertyChanged)service).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == "Status")
            {
                observedStatuses.Add(GetPropertyString(service, "Status")!);
            }
        };

        var commits = new List<string>();
        await InvokeStartAsync(service, _ => { }, text => commits.Add(text));
        await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await InvokeStopAsync(service);

        Assert.That(commits, Is.EqualTo(["transcribed sentence"]));
        Assert.That(observedStatuses, Contains.Item("Starting"));
        Assert.That(observedStatuses, Contains.Item("Recording"));
        Assert.That(observedStatuses, Contains.Item("Transcribing"));
        Assert.That(GetPropertyString(service, "Status"), Is.EqualTo("Standby"));

        static Task<string> HandleBatchTranscribe(object?[] args)
        {
            var samples = (ReadOnlyMemory<float>)args[0]!;
            Assert.That(samples.Length, Is.GreaterThan(0));
            return Task.FromResult("transcribed sentence");
        }
    }

    [EverywhereModTest]
    public async Task StartSessionAsync_PropagatesSpeechEngineNotReadyException()
    {
        var asm = ModReflection.GetLoadedAssembly(ModAsm);
        var notReadyType = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechEngineNotReadyException", true)!;

        var engine = CreateFakeEngine(
            asm,
            "test-not-ready",
            capabilitiesFlag: 1,
            () =>
            {
                var ex = (Exception)Activator.CreateInstance(
                    notReadyType,
                    ["test-not-ready", new DirectLocaleKey("NotReady"), new DirectLocaleKey("Missing model"), null, true, null])!;
                return Task.FromException<object>(ex);
            });

        await using var engineReg = RegisterEngine(asm, engine);
        await using var service = CreateService(asm, "test-not-ready", audioManager: null);

        Exception? captured = null;
        try
        {
            await InvokeStartAsync(service, _ => { }, _ => { });
        }
        catch (Exception ex)
        {
            captured = ex;
        }

        Assert.That(captured, Is.Not.Null);
        Assert.That(captured!.GetType().FullName, Is.EqualTo(notReadyType.FullName));
        Assert.That(captured.GetType().GetProperty("EngineId")!.GetValue(captured), Is.EqualTo("test-not-ready"));
        Assert.That(GetPropertyString(service, "Status"), Is.EqualTo("Standby"));
    }

    [EverywhereModTest]
    public async Task RegistryUnregister_CancelsAndDrainsActiveLeaseBeforeReturning()
    {
        var asm = ModReflection.GetLoadedAssembly(ModAsm);
        var sessionIface = asm.GetType("Everywhere.Mods.Speech.Abstractions.IStreamingSpeechRecognitionSession", true)!;
        var updateBase = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionUpdate", true)!;
        var frameType = asm.GetType("Everywhere.Mods.Speech.Abstractions.Audio.AudioFrame", true)!;
        var captureOptionsType = asm.GetType("Everywhere.Mods.Speech.Abstractions.Audio.MicrophoneCaptureOptions", true)!;
        var captureOptions = Activator.CreateInstance(captureOptionsType, [null, 16000, 1, 320])!;
        var startedUpdate = Activator.CreateInstance(updateBase.GetNestedType("Started", BindingFlags.Public)!)!;

        var consumeMethod = typeof(SpeechRecognitionServiceTests)
            .GetMethod(nameof(ConsumeUntilCancelledGeneric), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(updateBase, frameType);

        var wasDisposed = false;
        var session = ModReflection.CreateInterfaceProxy(
            sessionIface,
            (methodName, args) => methodName switch
            {
                "get_CaptureOptions" => captureOptions,
                "RecognizeAsync" => consumeMethod.Invoke(null, [args![0]!, startedUpdate, (CancellationToken)args[1]!]),
                "CompleteAsync" => ValueTask.CompletedTask,
                "DisposeAsync" => MarkDisposed(),
                _ => null
            });

        ValueTask MarkDisposed()
        {
            wasDisposed = true;
            return ValueTask.CompletedTask;
        }

        var engine = CreateFakeEngine(asm, "test-drain", capabilitiesFlag: 4 | 64, () => Task.FromResult(session));
        var engineReg = RegisterEngine(asm, engine);
        var (audioManager, firstFrame) = CreateFakeAudioManager(asm);
        await using var service = CreateService(asm, "test-drain", audioManager);

        await InvokeStartAsync(service, _ => { }, _ => { });
        await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await engineReg.DisposeAsync();

        var registryType = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionRegistry", true)!;
        var afterUnregister = registryType.GetMethod("TryGetEngine")!.Invoke(null, ["test-drain"]);

        Assert.That(wasDisposed, Is.True);
        Assert.That(afterUnregister, Is.Null);
    }

    private static object CreateFakeEngine(Assembly asm, string id, int capabilitiesFlag, Func<Task<object>> createSession)
    {
        var engineIface = asm.GetType("Everywhere.Mods.Speech.Abstractions.ISpeechRecognitionEngine", true)!;
        var descriptorType = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionEngineDescriptor", true)!;
        var capsType = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionCapabilities", true)!;
        var sessionIface = asm.GetType("Everywhere.Mods.Speech.Abstractions.ISpeechRecognitionSession", true)!;
        var caps = Enum.ToObject(capsType, capabilitiesFlag);
        var descriptor = Activator.CreateInstance(
            descriptorType,
            [new DirectLocaleKey(id), new DirectLocaleKey(id), caps, new[] { "en-US" }])!;
        var notifications = new BindableList<DynamicNotification>();

        var castTaskHelper = typeof(SpeechRecognitionServiceTests)
            .GetMethod(nameof(CastTaskResultGeneric), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(sessionIface);

        return ModReflection.CreateInterfaceProxy(
            engineIface,
            (methodName, _) => methodName switch
            {
                "get_Id" => id,
                "get_IsSupported" => true,
                "get_Descriptor" => descriptor,
                "get_SupportedLanguages" => (IReadOnlyList<string>)["en-US"],
                "get_Notifications" => notifications,
                "InitializeAsync" => Task.CompletedTask,
                "CreateSessionAsync" => castTaskHelper.Invoke(null, [createSession()]),
                "CreateSettingsItems" => null,
                _ => null
            });
    }

    private static (object Manager, TaskCompletionSource FirstFrame) CreateFakeAudioManager(Assembly asm)
    {
        var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var managerIface = asm.GetType("Everywhere.Mods.Speech.Abstractions.Audio.IMicrophoneDeviceManager", true)!;
        var captureIface = asm.GetType("Everywhere.Mods.Speech.Abstractions.Audio.IMicrophoneCapture", true)!;
        var frameType = asm.GetType("Everywhere.Mods.Speech.Abstractions.Audio.AudioFrame", true)!;
        var descriptorType = asm.GetType("Everywhere.Mods.Speech.Abstractions.Audio.MicrophoneDeviceDescriptor", true)!;

        var channelCreate = typeof(Channel)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == nameof(Channel.CreateUnbounded) && m.GetParameters().Length == 0)
            .MakeGenericMethod(frameType);
        var channel = channelCreate.Invoke(null, null)!;
        var writer = channel.GetType().GetProperty("Writer")!.GetValue(channel)!;
        var reader = channel.GetType().GetProperty("Reader")!.GetValue(channel)!;
        var readAll = reader.GetType().GetMethod("ReadAllAsync")!.Invoke(reader, [CancellationToken.None])!;
        var writeAsync = writer.GetType().GetMethod("WriteAsync")!;
        var tryComplete = writer.GetType().GetMethod("TryComplete")!;

        CancellationTokenSource? pumpCts = null;
        Task? pumpTask = null;

        var capture = ModReflection.CreateInterfaceProxy(
            captureIface,
            (methodName, args) =>
            {
                switch (methodName)
                {
                    case "get_Frames":
                        return readAll;
                    case "StartAsync":
                    {
                        var options = args![0]!;
                        var sr = (int)options.GetType().GetProperty("SampleRate")!.GetValue(options)!;
                        var ch = (int)options.GetType().GetProperty("Channels")!.GetValue(options)!;
                        var ct = (CancellationToken)args[1]!;
                        pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        pumpTask = Task.Run(async () =>
                        {
                            var buffer = new float[160];
                            buffer[0] = 0.25f;
                            var frame = Activator.CreateInstance(frameType, [sr, ch, (ReadOnlyMemory<float>)buffer, 0.25f, null])!;
                            try
                            {
                                while (!pumpCts.IsCancellationRequested)
                                {
                                    var vt = (ValueTask)writeAsync.Invoke(writer, [frame, pumpCts.Token])!;
                                    await vt.ConfigureAwait(false);
                                    firstFrame.TrySetResult();
                                    await Task.Delay(15, pumpCts.Token).ConfigureAwait(false);
                                }
                            }
                            catch (OperationCanceledException)
                            {
                            }
                            finally
                            {
                                tryComplete.Invoke(writer, [null]);
                            }
                        });
                        return Task.CompletedTask;
                    }
                    case "StopAsync":
                        return StopCoreAsync();
                    case "DisposeAsync":
                        return new ValueTask(StopCoreAsync());
                    default:
                        return null;
                }
            });

        async Task StopCoreAsync()
        {
            if (pumpCts is not null) await pumpCts.CancelAsync().ConfigureAwait(false);
            if (pumpTask is not null) await pumpTask.ConfigureAwait(false);
        }

        var emptyDevices = Array.CreateInstance(descriptorType, 0);
        var manager = ModReflection.CreateInterfaceProxy(
            managerIface,
            (methodName, _) => methodName switch
            {
                "GetInputDevices" => emptyDevices,
                "GetDefaultInputDeviceId" => "fake-mic",
                "CreateCapture" => capture,
                _ => null
            });

        return (manager, firstFrame);
    }

    private static IAsyncDisposable RegisterEngine(Assembly asm, object engine)
    {
        var registryType = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionRegistry", true)!;
        return (IAsyncDisposable)registryType.GetMethod("RegisterEngine")!.Invoke(null, [engine])!;
    }

    private static IAsyncDisposable CreateService(Assembly asm, string selectedEngineId, object? audioManager)
    {
        var settingsType = asm.GetType("Everywhere.Mods.Speech.Configuration.SpeechSettings", true)!;
        var settings = Activator.CreateInstance(settingsType)!;
        settingsType.GetProperty("SelectedEngineId")!.SetValue(settings, selectedEngineId);

        var serviceType = asm.GetType("Everywhere.Mods.Speech.Services.SpeechRecognitionService", true)!;
        var ctor = serviceType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)[0];
        var loggerType = typeof(NullLogger<>).MakeGenericType(serviceType);
        var logger = loggerType.GetField("Instance", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        return (IAsyncDisposable)ctor.Invoke([settings, audioManager, logger]);
    }

    private static Task InvokeStartAsync(object service, Action<string> onPreview, Action<string> onCommit)
    {
        var method = service.GetType().GetMethod("StartSessionAsync")!;
        return (Task)method.Invoke(service, [onPreview, onCommit, null, null, CancellationToken.None])!;
    }

    private static Task InvokeStopAsync(object service)
    {
        var method = service.GetType().GetMethod("StopSessionAsync")!;
        return (Task)method.Invoke(service, null)!;
    }

    private static string? GetPropertyString(object instance, string propName) =>
        instance.GetType().GetProperty(propName)?.GetValue(instance)?.ToString();

    private static async Task<TSession> CastTaskResultGeneric<TSession>(Task<object> task)
        where TSession : class
    {
        var result = await task.ConfigureAwait(false);
        return (TSession)result;
    }

    private static async IAsyncEnumerable<TUpdate> CreateUpdateStreamGeneric<TUpdate>(object[] items)
    {
        foreach (var item in items)
        {
            if (Array.IndexOf(items, item) == 3)
            {
                await Task.Yield();
            }

            yield return (TUpdate)item;
        }
    }

    private static async IAsyncEnumerable<TUpdate> ConsumeUntilCancelledGeneric<TUpdate, TFrame>(
        object enumerableObj,
        object startedUpdate,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return (TUpdate)startedUpdate;

        var enumerable = (IAsyncEnumerable<TFrame>)enumerableObj;
        await foreach (var _ in enumerable.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            // Consume until cancelled.
        }
    }
}
