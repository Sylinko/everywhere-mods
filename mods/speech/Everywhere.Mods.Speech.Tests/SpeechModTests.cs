using System.Reflection;
using System.Runtime.CompilerServices;
using Everywhere.Modding;
using Everywhere.Modding.Abstractions;
using Everywhere.Modding.Testing;
using Everywhere.ViewModels;
using Everywhere.Views.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace Everywhere.Mods.Speech.Tests;

[TestFixture]
public sealed class SpeechModTests
{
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertRegistryPopulated()
    {
        var registryType = ModReflection.GetType(
            "Everywhere.Mods.Speech",
            "Everywhere.Mods.Speech.Abstractions.SpeechRecognitionRegistry");

        var audioDevices = registryType.GetProperty("AudioDevices", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
        Assert.That(audioDevices, Is.Not.Null);

#if WINDOWS
        var winrt = registryType.GetMethod("TryGetEngine", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, ["winrt"]);
        Assert.That(winrt, Is.Not.Null);
#elif MACOS
        var apple = registryType.GetMethod("TryGetEngine", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, ["apple-speech"]);
        Assert.That(apple, Is.Not.Null);
#endif
    }
}
