# Toast Notifications

Mod ID: `xionglongztz.toast-notification` · Assembly: `xionglongztz.ToastNotification`

Sends modern Windows system toast notifications (WinRT `ToastNotificationManager`, `ToastGeneric` template — not the legacy balloon tips), notifies you when Everywhere is working in the background, and exposes a small toast API that other mods can call.

## Features

1. **AI tool `send_notification`** — the assistant can call it to pop a Windows toast notification immediately (`title`, `message`, `icon`).
2. **Background notifications for chat** — only when **no Everywhere window is in the foreground (focused)**:
   - **Reply finished**: title = conversation topic, body = a plain-text summary of the reply.
   - **Approval required**: a long-duration toast with **Allow / Deny** buttons. Clicking **Allow** approves the pending operation once (`AllowOnce`), clicking **Deny** denies it. Clicking the body brings the chat window to the front.
     - Title: `Approval required`
     - Body line 1: `Everywhere wants: {description}` (the description supplied by the assistant/app); the script/command itself is not embedded in the toast.
     - Body line 2: `Click here for details >>`. Clicking the message brings the chat window to the front so you can review the full content.
   - **Question for you**: when the assistant asks a question with `ask_user_question`.
3. **Modern toast API** — `ToastGeneric` XML with `appLogoOverride` icon, action buttons (`hint-buttonStyle`), optional long duration, silent audio, tag/replace and expiration.
4. **Icons** — default is the blue `i` (information) icon; choose any of `ToastIcon.Information`, `Warning`, `Error`, `Success`, `Question`, `Shield`, `Everywhere` (the Everywhere app icon) or `None`.
5. **Public API for other mods** — `ToastNotificationApi`.

## Settings (Mod details page)

| Setting | Default | Description |
| :--- | :--- | :--- |
| Notify when a reply finishes | On | Toast when a reply finishes while Everywhere is not in the foreground. |
| Notify when approval is needed | On | Allow / Deny toast when approval is pending while Everywhere is not in the foreground. |
| Notify when an answer is needed | On | Toast when the assistant asks a question while Everywhere is not in the foreground. |
| Only when Everywhere is not in the foreground | On | Turn off to receive the notifications above even while an Everywhere window is focused. |

## API for other mods

Declare the dependency in your `.csproj`:

```xml
<ItemGroup>
  <EverywhereModDependency Include="xionglongztz.toast-notification"
                           Version="[1.0.0,)"
                           Assemblies="xionglongztz.ToastNotification" />
  <!-- Compile-time reference to the mod assembly (not shipped in your zip). -->
  <Reference Include="xionglongztz.ToastNotification">
    <HintPath>..\xionglongztz.toast-notification\bin\Release\net11.0\xionglongztz.ToastNotification.dll</HintPath>
    <Private>false</Private>
  </Reference>
</ItemGroup>
```

Then call the static API from anywhere (thread-safe):

```csharp
using xionglongztz.ToastNotification;

// Fire-and-forget:
ToastNotificationApi.Show(new ToastRequest
{
    Title = "Download finished",
    Message = "The installer is ready on your desktop.",
    Icon = ToastIcon.Success
});

// Wait for the user's reaction (clicked / dismissed / expired / canceled):
using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
var result = await ToastNotificationApi.ShowAsync(new ToastRequest
{
    Title = "Deploy to production?",
    Message = "Version 1.2.3 is ready to publish.",
    Icon = ToastIcon.Shield,
    Duration = ToastDuration.Long,
    Actions =
    [
        new ToastAction("Deploy", "deploy") { Style = ToastButtonStyle.Success },
        new ToastAction("Cancel", "cancel") { Style = ToastButtonStyle.Critical }
    ]
}, cts.Token);

if (result.Kind == ToastResultKind.Activated && result.Argument == "deploy")
{
    // ...
}
```

`ToastRequest` properties: `Message` (required), `Title`, `Icon`, `Actions` (up to 5), `IsSilent`, `Duration` (`Default` / `Long`), `Expiration`, `Tag` (same tag replaces the previous toast).

`ToastNotificationApi.Show(...)` returns an `IDisposable` handle — dispose it to withdraw the toast. `ToastNotificationApi.IsAvailable` reports whether the mod is active and the backend usable. Callbacks run on an arbitrary thread.

## Platform notes

- Targets `net11.0-windows10.0.19041.0` (Windows 10 1809+ / Windows 11): full feature set via WinRT toasts. Notifications use the same AppUserModelID as Everywhere (`com.Sylinko.Everywhere`), so they are grouped under Everywhere in the Action Center.
- **Linux / macOS** are not supported yet: the host treats the mod as incompatible on those platforms because its entry framework is Windows-specific.
- If the WinRT toast backend cannot be initialised on Windows, the mod falls back to the host's desktop notification helper (`INativeHelper.ShowDesktopNotificationAsync`), which only supports title + message.

## Limitations

- Background notifications watch the **currently displayed conversation** (the one shown in the chat window). Approvals that happen in another conversation while you switched away are not toasted in this version.
- "Everywhere is in the foreground" means any Everywhere window (chat window, main window, …) is visible and has focus.
- Action buttons rely on in-process toast activation (the same mechanism the host uses for its own notifications). If Windows is configured to suppress notifications, nothing is shown; the tool reports that the toast was handed to Windows.

## Build

```bash
dotnet build -c Release -t:EverywherePack
```

Requires the .NET 11 SDK and an `Everywhere.local.props` pointing `EverywhereHost` to an installed Everywhere directory (see `Everywhere.local.props.example`).

The project targets `net11.0-windows10.0.19041.0`, so the .NET SDK supplies the WinRT projections (`Microsoft.Windows.SDK.NET`, `WinRT.Runtime`) at compile time; the mod SDK keeps these platform runtime-pack assemblies out of the package and the Everywhere host provides them at runtime. Two properties in the `.csproj` are intentional:

- `<WindowsSdkPackageVersion>10.0.19041.38</WindowsSdkPackageVersion>` pins the projection to the revision the Everywhere host ships (the host resolves that assembly from its own deployment catalog).
- `<CsWinRTAotOptimizerEnabled>false</CsWinRTAotOptimizerEnabled>` stops the CsWinRT source generator from emitting a `[ModuleInitializer]` that registers vtable-lookup callbacks in the shared `WinRT.Runtime`; that static registration would pin the collectible mod `AssemblyLoadContext` and break hot unload.

`tools/generate-icons.ps1` regenerates `Assets/Icons/*.png`.