# 系统通知（Toast）

模组 ID：`xionglongztz.toast-notification` · 程序集：`xionglongztz.ToastNotification`

使用 Windows 现代 Toast API（WinRT `ToastNotificationManager`，`ToastGeneric` 模板，而非传统气泡）发送系统通知；聊天窗口不在前台时，在回答完成、需要审批操作、需要你回答提问时弹出通知；并向其它模组开放一套通知接口。

## 功能

1. **AI 工具 `send_notification`** — 助手调用后立即发送一条 Windows 系统通知（标题、正文、图标）。
2. **聊天后台通知** — 仅当 **Everywhere 的任意窗口都不处于焦点**时：
   - **回答生成完毕**：标题为会话标题，正文为回答的纯文本摘要；
   - **需要审批操作**：弹出带「允许 / 拒绝」按钮的长时通知，点击「允许」= 允许一次（`AllowOnce`），点击「拒绝」= 拒绝，点击正文 = 打开聊天窗口；
     - 标题：`需要审批操作`
     - 正文第一行：`Everywhere 想要：{说明}`（助手或应用提供的说明），要执行的脚本/命令本身不放进通知里；
     - 正文第二行：`点击此处查看详情 >>`，直接点通知正文即可把聊天窗口置于前台查看完整内容；
   - **需要你的回答**：助手通过 `ask_user_question` 提问时弹出提醒（点击打开聊天窗口）。
3. **微软较新的 Toast API** — `ToastGeneric` XML：支持 `appLogoOverride` 圆形图标、操作按钮（`hint-buttonStyle`）、长时显示、静音、按标签替换、过期移除。
4. **图标** — 默认蓝色 `i`（information）图标；可选 `ToastIcon` 枚举：`Information`、`Warning`、`Error`、`Success`、`Question`、`Shield`、`Everywhere`（Everywhere 应用图标）、`None`。
5. **给其它模组的公共接口** — `ToastNotificationApi`。

## 设置（模组详情页）

| 设置 | 默认 | 说明 |
| :--- | :--- | :--- |
| 回答完成时通知 | 开 | Everywhere 不在前台时，回答生成完毕弹出通知。 |
| 需要审批操作时通知 | 开 | Everywhere 不在前台时，等待审批弹出带「允许 / 拒绝」按钮的通知。 |
| 需要回答提问时通知 | 开 | Everywhere 不在前台时，助手提问弹出提醒。 |
| 仅在 Everywhere 不在前台时通知 | 开 | 关闭后，即使 Everywhere 窗口处于焦点也会弹出以上通知。 |

## 给其它模组使用的 API

在 `.csproj` 中声明依赖：

```xml
<ItemGroup>
  <EverywhereModDependency Include="xionglongztz.toast-notification"
                           Version="[1.0.0,)"
                           Assemblies="xionglongztz.ToastNotification" />
  <!-- 编译期引用本模组程序集（不要打包进你的 zip） -->
  <Reference Include="xionglongztz.ToastNotification">
    <HintPath>..\xionglongztz.toast-notification\bin\Release\net11.0\xionglongztz.ToastNotification.dll</HintPath>
    <Private>false</Private>
  </Reference>
</ItemGroup>
```

在任意线程调用：

```csharp
using xionglongztz.ToastNotification;

// 即发即忘：
ToastNotificationApi.Show(new ToastRequest
{
    Title = "下载完成",
    Message = "安装包已经保存到桌面。",
    Icon = ToastIcon.Success
});

// 等待用户操作（点击 / 关闭 / 超时 / 取消）：
using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
var result = await ToastNotificationApi.ShowAsync(new ToastRequest
{
    Title = "要发布到生产环境吗？",
    Message = "1.2.3 版本已准备好发布。",
    Icon = ToastIcon.Shield,
    Duration = ToastDuration.Long,
    Actions =
    [
        new ToastAction("发布", "deploy") { Style = ToastButtonStyle.Success },
        new ToastAction("取消", "cancel") { Style = ToastButtonStyle.Critical }
    ]
}, cts.Token);

if (result.Kind == ToastResultKind.Activated && result.Argument == "deploy")
{
    // ...
}
```

`ToastRequest` 属性：`Message`（必填）、`Title`、`Icon`、`Actions`（最多 5 个）、`IsSilent`、`Duration`（`Default` / `Long`）、`Expiration`、`Tag`（相同标签会替换旧通知）。

`ToastNotificationApi.Show(...)` 返回 `IDisposable` 句柄，释放即可撤销该通知。`ToastNotificationApi.IsAvailable` 表示模组是否已启用且后端可用。回调在任意线程执行。

## 平台说明

- 目标框架为 `net11.0-windows10.0.19041.0`（Windows 10 1809+ / Windows 11）：通过 WinRT Toast 提供完整功能。通知与 Everywhere 共用 AppUserModelID（`com.Sylinko.Everywhere`），在操作中心中归组到 Everywhere 下。
- **Linux / macOS 暂不支持**：由于入口框架为 Windows 专用，宿主在这些平台上会将该模组视为不兼容。
- 如果 WinRT Toast 后端在 Windows 上初始化失败，会降级为宿主的桌面通知（`INativeHelper.ShowDesktopNotificationAsync`），仅支持标题 + 正文。

## 已知限制

- 后台通知仅监听**当前显示的会话**（聊天窗口里的会话）；切换到别的会话后，其它会话中的审批不会弹出通知。
- 「Everywhere 在前台」指任意一个 Everywhere 窗口（聊天窗口、主窗口等）可见且处于焦点。
- 操作按钮依赖进程内 Toast 激活（与宿主自身通知相同的机制）。如果 Windows 关闭了通知，通知不会显示。

## 构建

```bash
dotnet build -c Release -t:EverywherePack
```

需要 .NET 11 SDK 以及指向已安装 Everywhere 目录的 `Everywhere.local.props`（参考 `Everywhere.local.props.example`）。

项目目标框架为 `net11.0-windows10.0.19041.0`，WinRT 投影程序集（`Microsoft.Windows.SDK.NET`、`WinRT.Runtime`）由 .NET SDK 在编译期提供；模组 SDK 会把这些平台运行时包排除在 zip 之外，运行时由 Everywhere 宿主提供。`.csproj` 中有两个属性是刻意设置的：

- `<WindowsSdkPackageVersion>10.0.19041.38</WindowsSdkPackageVersion>`：与 Everywhere 宿主自带的投影版本对齐（宿主会从自己的部署目录解析该程序集）。
- `<CsWinRTAotOptimizerEnabled>false</CsWinRTAotOptimizerEnabled>`：阻止 CsWinRT 源生成器生成向共享的 `WinRT.Runtime` 注册 vtable 查找回调的 `[ModuleInitializer]`，否则会永久固定模组的可收集 `AssemblyLoadContext`，导致热卸载失败。

`tools/generate-icons.ps1` 用于重新生成 `Assets/Icons/*.png`。