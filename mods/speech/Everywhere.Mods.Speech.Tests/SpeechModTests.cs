using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Everywhere.Collections;
using Everywhere.Common.Notification;
using Everywhere.I18N;
using Everywhere.Modding;
using Everywhere.Modding.Abstractions;
using Everywhere.Modding.Testing;
using Everywhere.ViewModels;
using Everywhere.Views.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Everywhere.Mods.Speech.Tests;

[TestFixture]
public sealed class SpeechModTests
{
    private const string ModAsm = "Everywhere.Mods.Speech";

    [EverywhereModTest]
    public async Task BaseSpeechMod_LoadsRegistersServicesAndUnloadsWithoutRestartRequired()
    {
        var context = ModTestHost.Current;

        Assert.That(context.Mods.TryGetInfo("everywhere.speech", out var modInfo), Is.True);
        Assert.That(modInfo, Is.Not.Null);
        Assert.That(modInfo!.State, Is.EqualTo(ModState.Active));

        AssertRegistryPopulated();

        if (context.Services.GetService<MainViewModel>() is { } mainViewModel)
        {
            mainViewModel.NavigateTo($"{nameof(SettingsPage)}/SpeechRecognition");
            Assert.That(mainViewModel.SelectedItem, Is.Not.Null);
        }

        var disableResult = await context.ModManager.SetEnabledAsync("everywhere.speech", isEnabled: false);
        var diag = string.Join(" | ", context.ModManager.RestartDiagnostics.Select(d => $"{d.Code}: {d.Detail}"));
        Assert.That(disableResult.Status, Is.EqualTo(ModOperationStatus.Applied), diag);
        Assert.That(context.ModManager.IsRestartRequired, Is.False, diag);
        Assert.That(context.ModManager.RestartDiagnostics, Is.Empty, diag);
    }

    [EverywhereModTest]
    public async Task SpeechMod_WithBuiltInEngineOverride_RegistersAndDisposesEngine()
    {
        await VerifyBuiltInEngineOverrideAsync();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertRegistryPopulated()
    {
        var registryType = ModReflection.GetType(
            ModAsm,
            "Everywhere.Mods.Speech.Abstractions.SpeechRecognitionRegistry");

        var audioDevices = registryType.GetProperty("AudioDevices", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
        Assert.That(audioDevices, Is.Not.Null);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task VerifyBuiltInEngineOverrideAsync()
    {
        var asm = ModReflection.GetLoadedAssembly(ModAsm);
        var speechModType = asm.GetType("Everywhere.Mods.Speech.SpeechMod", true)!;
        var registryType = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionRegistry", true)!;
        var engineIface = asm.GetType("Everywhere.Mods.Speech.Abstractions.ISpeechRecognitionEngine", true)!;
        var descriptorType = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionEngineDescriptor", true)!;
        var capsType = asm.GetType("Everywhere.Mods.Speech.Abstractions.SpeechRecognitionCapabilities", true)!;

        var isDisposed = false;
        var descriptor = Activator.CreateInstance(
            descriptorType,
            [new DirectLocaleKey("mock-native"), new DirectLocaleKey("mock-native"), Enum.ToObject(capsType, 2), new[] { "en-US" }])!;
        var notifications = new BindableList<DynamicNotification>();

        var mockEngine = ModReflection.CreateInterfaceProxy(
            engineIface,
            (methodName, _) => methodName switch
            {
                "get_Id" => "mock-native",
                "get_IsSupported" => true,
                "get_Descriptor" => descriptor,
                "get_SupportedLanguages" => (IReadOnlyList<string>)["en-US"],
                "get_Notifications" => notifications,
                "InitializeAsync" => Task.CompletedTask,
                "CreateSettingsItems" => null,
                "Dispose" => MarkDisposed(),
                _ => null
            },
            typeof(IDisposable));

        object? MarkDisposed()
        {
            isDisposed = true;
            return null;
        }

        var mod = CreateSpeechModWithEngine(speechModType, engineIface, () => mockEngine);
        var tempDataDir = Path.Combine(Path.GetTempPath(), $"speech-mod-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDataDir);

        try
        {
            var services = Substitute.For<IServiceProvider>();
            services.GetService(typeof(ILoggerFactory)).Returns(NullLoggerFactory.Instance);

            var modContext = Substitute.For<IModContext>();
            modContext.ModId.Returns("everywhere.speech");
            modContext.Services.Returns(services);
            modContext.DataDirectory.Returns(tempDataDir);
            modContext.InstallationDirectory.Returns(tempDataDir);

            await ((IMod)mod).InitializeAsync(modContext, CancellationToken.None);

            var tryGetEngine = registryType.GetMethod("TryGetEngine", BindingFlags.Public | BindingFlags.Static)!;
            var registered = tryGetEngine.Invoke(null, ["mock-native"]);
            Assert.That(registered, Is.SameAs(mockEngine));

            await ((IAsyncDisposable)mod).DisposeAsync();

            Assert.That(tryGetEngine.Invoke(null, ["mock-native"]), Is.Null);
            Assert.That(isDisposed, Is.True);
        }
        finally
        {
            if (Directory.Exists(tempDataDir))
            {
                Directory.Delete(tempDataDir, recursive: true);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object CreateSpeechModWithEngine(Type speechModType, Type engineIface, Func<object?> engineFactory)
    {
        var baseMethod = speechModType.GetMethod(
            "CreateBuiltInEngine",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        var dynamicAsm = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName($"CollectibleSpeechMod_{Guid.NewGuid():N}"),
            AssemblyBuilderAccess.RunAndCollect);
        var module = dynamicAsm.DefineDynamicModule("Main");
        var typeBuilder = module.DefineType(
            "MockPlatformSpeechMod",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class,
            speechModType);

        var factoryField = typeBuilder.DefineField(
            "_engineFactory",
            typeof(Func<object?>),
            FieldAttributes.Public);

        var paramTypes = baseMethod.GetParameters().Select(p => p.ParameterType).ToArray();
        var overrideMethod = typeBuilder.DefineMethod(
            baseMethod.Name,
            MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.ReuseSlot | MethodAttributes.HideBySig,
            engineIface,
            paramTypes);

        var il = overrideMethod.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, factoryField);
        il.Emit(OpCodes.Callvirt, typeof(Func<object?>).GetMethod(nameof(Func<object?>.Invoke))!);
        il.Emit(OpCodes.Castclass, engineIface);
        il.Emit(OpCodes.Ret);

        typeBuilder.DefineMethodOverride(overrideMethod, baseMethod);

        var subType = typeBuilder.CreateType();
        var instance = Activator.CreateInstance(subType)!;
        subType.GetField("_engineFactory")!.SetValue(instance, engineFactory);
        return instance;
    }
}
