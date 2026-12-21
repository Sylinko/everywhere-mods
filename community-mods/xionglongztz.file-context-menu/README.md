# Ask Everywhere File Menu

<a href="https://everywhere.sylinko.com/mods/install/xionglongztz.file-context-menu">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://everywhere.sylinko.com/badges/mod.svg?theme=dark&lang=en" />
    <img alt="Install in Everywhere" src="https://everywhere.sylinko.com/badges/mod.svg?theme=light&lang=en" height="42" />
  </picture>
</a>

Mod ID: `xionglongztz.file-context-menu` · Assembly: `xionglongztz.FileContextMenu`

Adds **“Ask Everywhere”** to the Windows file right-click menu and opens the selected file in a
**new chat** in Everywhere — with the file already attached to the message composer. Files passed
to `Everywhere.exe` as a command-line argument are handled the same way.

## Features

1. **Settings → General switch**

   A new switch appears in the default row of **Settings → General**, right after
   **Software Update**, **Automatic Update** and **Launch at Startup**:

   | Setting | Default | Description |
   | :--- | :--- | :--- |
   | 文件添加菜单项 / File context menu item | **On** | Adds “问问 Everywhere” / “Ask Everywhere” to the file right-click menu. |

   The switch always reflects the real Windows registry state. Turning it off removes the entry
   again; the preference is stored in the mod's `DataDirectory/settings.json`.

2. **Windows file context menu entry**

   While the switch is on, the mod maintains `HKEY_CLASSES_ROOT\*\shell\Everywhere`:

   | Registry value | Data |
   | :--- | :--- |
   | `(Default)` | `问问 Everywhere` (zh-Hans) / `Ask Everywhere` (other UI languages) |
   | `Icon` | `"<path to Everywhere.exe>",0` |
   | `command\(Default)` | `"<path to Everywhere.exe>" "sylinko-everywhere://ask-everywhere?path=%1"` |

   **Administrator rights:** Everywhere normally runs as a standard user. When the entry is missing
   or outdated, the mod tries in this order:

   1. write `HKLM\Software\Classes\*\shell\Everywhere` directly (works when Everywhere is already elevated);
   2. ask for administrator rights with **one UAC prompt** that runs `reg.exe import` on a temporary
      `.reg` file in the mod's `DataDirectory` (deleted again right after);
   3. if UAC is declined or unavailable, fall back to the per-user key
      `HKCU\Software\Classes\*\shell\Everywhere`, which Explorer merges into `HKEY_CLASSES_ROOT` for the
      current user without administrator rights.

   Turning the switch off removes both the machine-wide and the per-user entry (elevating only if a
   machine-wide entry exists). `SHChangeNotify(SHCNE_ASSOCCHANGED)` asks Explorer to refresh its menu.

   The mod never raises UAC prompts in the isolated Mod Dev Host (`--dev-host`) or when the
   environment variable `EVERYWHERE_FILE_MENU_NO_ELEVATION=1` is set; in those cases step 3 is used.

3. **Files open in a new chat**

   Two inputs are supported:

   - the context-menu verb, which launches
     `Everywhere.exe "sylinko-everywhere://ask-everywhere?path=<file>"`;
   - a file path passed directly on the command line, e.g. `Everywhere.exe "C:\Reports\Q4.pdf"`.

   For both, the mod starts a new conversation in the chat window, attaches the file (a normal Everywhere
   file attachment — images get a preview, documents are read by file tools) and brings the chat window
   to the front with the input box focused. Several paths are supported; the host attachment limit
   (`PersistentState.MaxChatAttachmentCount`) still applies.

   **Why a URL protocol?** Everywhere is single-instance: when it is already running, a second
   `Everywhere.exe` process only forwards `sylinko-everywhere://` callback URLs (and "show chat window")
   to the running instance and exits before mods are loaded. The registry verb therefore passes the file
   through the host's own URL activation pipe. The mod adds a handler for its own URL host
   `ask-everywhere` to the host's `UrlProtocolRouter` while it is active, and removes it on unload.
   Hosts owned by Everywhere itself (`mods` for mod deep links, `callback` for OAuth) are never touched.

### Known limitations

- Plain command-line file paths are only picked up when that process becomes the main Everywhere
  instance (cold start). If Everywhere is already running and something launches
  `Everywhere.exe "C:\file.pdf"` directly, the host only forwards “show chat window” and the path is
  lost. Use the right-click menu (or the URL form above) in that case.
- Only files (`*`) are registered; folders and the desktop background are not.
- The attached file is referenced by its path (it is not copied). If the file disappears before the
  message is sent, Everywhere reports the usual attachment error.
- A machine-wide entry that was registered before the mod is disabled/uninstalled stays in
  `HKLM\Software\Classes` until the switch is turned off while the mod is active (hot unload never
  prompts for elevation, so hot reload does not show UAC twice). A click on such a leftover entry simply
  shows the chat window.

## Security and side-effect disclosure

- Writes the registry key `*\shell\Everywhere` under `HKLM\Software\Classes` and/or
  `HKCU\Software\Classes`, and deletes it when disabled.
- On demand (switch turned on / stale entry, never elevated host) starts `reg.exe import <temp .reg>`
  through a UAC prompt. The temporary `.reg` file is stored in the mod's `DataDirectory` and removed
  immediately.
- Registers an `IUrlProtocolHandler` for `sylinko-everywhere://ask-everywhere` in the host's
  `UrlProtocolRouter` while active; the handler only accepts the `path=` query of that host.
- Reads the process command line once at startup to find existing file paths.
- Reads and attaches local files that the user selected in Explorer or passed on the command line.
- No network access, no telemetry.

## Build

Requires the .NET 11 SDK and an Everywhere installation containing `mod-host.json`:

```powershell
dotnet build -c Release -t:EverywherePack
```

The package is written to `bin/Release/net11.0/xionglongztz.file-context-menu-1.0.0.zip` and can be
imported with **Mods → Import**.

## License

Apache-2.0. See [LICENSE](LICENSE).