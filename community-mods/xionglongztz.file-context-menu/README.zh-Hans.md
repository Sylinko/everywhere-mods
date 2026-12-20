# 文件右键菜单（问问 Everywhere）

<a href="https://everywhere.sylinko.com/mods/install/xionglongztz.file-context-menu">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://everywhere.sylinko.com/badges/mod.svg?theme=dark&lang=zh" />
    <img alt="一键安装至 Everywhere" src="https://everywhere.sylinko.com/badges/mod.svg?theme=light&lang=zh" height="42" />
  </picture>
</a>

模组 ID：`xionglongztz.file-context-menu` · 程序集：`xionglongztz.FileContextMenu`

在 Windows 文件右键菜单里添加 **“问问 Everywhere”**，点击后在 Everywhere 的聊天窗口里**新建一个聊天**并自动附上该文件；
直接以命令行参数启动 `Everywhere.exe "文件路径"` 时也会做同样的处理。

## 功能

1. **设置 → 通用里的开关**

   在 **设置 → 通用** 的默认那一排（“软件更新”、“自动更新”、“开机时启动”所在的同一行）末尾新增一个开关：

   | 设置项 | 默认值 | 说明 |
   | :--- | :--- | :--- |
   | 文件添加菜单项 | **开启** | 在文件右键菜单里添加“问问 Everywhere”，点击后在新聊天里附上该文件。 |

   开关始终反映注册表的真实状态：关闭会移除右键菜单项，开启会重新写入；选择保存在模组的
   `DataDirectory/settings.json` 中。

2. **文件右键菜单项**

   开关开启时，模组维护 `HKEY_CLASSES_ROOT\*\shell\Everywhere`：

   | 注册表值 | 数据 |
   | :--- | :--- |
   | `(默认)` | `问问 Everywhere`（简体中文界面）/ `Ask Everywhere`（其他界面语言） |
   | `Icon` | `"<Everywhere.exe 的完整路径>",0` |
   | `command\(默认)` | `"<Everywhere.exe 的完整路径>" "sylinko-everywhere://ask-everywhere?path=%1"` |

   **管理员权限：** Everywhere 平时以普通用户运行。当菜单项缺失或已过期时，模组按以下顺序处理：

   1. 直接写入 `HKLM\Software\Classes\*\shell\Everywhere`（Everywhere 本身已提权时成功）；
   2. 弹出**一次 UAC 提示**，运行 `reg.exe import` 导入放在模组 `DataDirectory` 下的临时 `.reg` 文件（导入后立即删除）；
   3. 如果用户拒绝了 UAC 或无法提权，则改为按用户注册到
      `HKCU\Software\Classes\*\shell\Everywhere`（Explorer 会把它合并进 `HKEY_CLASSES_ROOT`，效果相同，不需要管理员权限）。

   关闭开关会同时移除机器级与用户级两项（只有存在机器级项时才会请求提权）。修改后会调用
   `SHChangeNotify(SHCNE_ASSOCCHANGED)` 让资源管理器刷新菜单缓存。

   在隔离的模组开发宿主（`--dev-host`）中，或设置了环境变量 `EVERYWHERE_FILE_MENU_NO_ELEVATION=1` 时，
   模组不会弹 UAC，直接使用第 3 步的按用户注册。

3. **在新聊天里附上文件**

   支持两种入口：

   - 右键菜单：`Everywhere.exe "sylinko-everywhere://ask-everywhere?path=<文件路径>"`；
   - 命令行直接传入文件路径：`Everywhere.exe "C:\报告\Q4.pdf"`。

   两种情况都会在聊天窗口里新建一个聊天、把文件作为普通附件附上（图片会显示预览，文档由文件工具读取），
   并把聊天窗口带到前台、聚焦输入框。支持一次传入多个路径，仍然遵守宿主的附件数量上限
   （`PersistentState.MaxChatAttachmentCount`）。

   **为什么要借助 URL 协议？** Everywhere 是单实例的：已经在运行时，再启动的 `Everywhere.exe`
   只会在加载模组之前把 `sylinko-everywhere://` 回调 URL（以及“显示聊天窗口”）转发给正在运行的实例然后退出。
   因此右键菜单命令把文件路径放进宿主自己的 URL 激活通道：模组激活期间向宿主的 `UrlProtocolRouter`
   添加一个属于本模组的 URL 主机 `ask-everywhere` 的处理器，卸载时移除。Everywhere 自己的 URL 主机
   （`mods` 模组深链、`callback` OAuth 回调）不会被改动。

### 已知限制

- 直接以普通命令行参数传入的文件路径只在本次进程成为主实例（冷启动）时生效。若 Everywhere 已经在运行，
  又有人直接执行 `Everywhere.exe "C:\file.pdf"`，宿主只会转发“显示聊天窗口”，路径会丢失；这种情况请用右键菜单
  （或上面 URL 形式）。
- 只注册文件（`*`），不包括文件夹、桌面背景。
- 附件按原路径引用（不复制文件）；发送前文件被移动/删除时，会像普通附件一样报错。
- 模组被禁用/卸载时采用“静默卸载”：不会弹 UAC，所以之前写入 `HKLM\Software\Classes` 的机器级项会保留，
  直到用户在模组启用状态下关闭过开关。残留项被点击时只会显示聊天窗口。

## 安全与副作用声明

- 读写并删除注册表键 `*\shell\Everywhere`（`HKLM\Software\Classes` 和/或 `HKCU\Software\Classes`）。
- 按需（开启开关 / 菜单项过期且宿主未提权时）通过 UAC 启动 `reg.exe import <临时 .reg>`；临时文件位于模组
  `DataDirectory`，导入后立即删除。
- 模组激活期间向宿主的 `UrlProtocolRouter` 注册 `sylinko-everywhere://ask-everywhere` 的
  `IUrlProtocolHandler`，只接受该主机下 `path=` 查询参数。
- 启动时读取一次进程命令行，用于查找已存在的文件路径。
- 读取并附上用户在资源管理器中选择或通过命令行传入的本地文件。
- 不访问网络，不收集遥测。

## 构建

需要 .NET 11 SDK 以及包含 `mod-host.json` 的 Everywhere 安装目录：

```powershell
dotnet build -c Release -t:EverywherePack
```

生成的包位于 `bin/Release/net11.0/xionglongztz.file-context-menu-1.0.0.zip`，可在 **模组 → 导入** 中安装。

## 许可证

Apache-2.0，见 [LICENSE](LICENSE)。