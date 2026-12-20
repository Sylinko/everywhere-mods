# Window Opacity

<a href="https://everywhere.sylinko.com/mods/install/xionglongztz.window-opacity">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://everywhere.sylinko.com/badges/mod.svg?theme=dark&lang=en" />
    <img alt="Install in Everywhere" src="https://everywhere.sylinko.com/badges/mod.svg?theme=light&lang=en" height="42" />
  </picture>
</a>

Mod ID: `xionglongztz.window-opacity`

Adds a button to the Everywhere chat window title bar (through the title bar extensions zone of the official `everywhere.api` mod) that controls the window's opacity.

The button is pinned to the title bar by default: it sits to the left of the built-in title bar buttons, right next to the 🧩 Extensions button. You can unpin it at any time from the 🧩 Extensions drawer — it then stays in the drawer as a "Window Opacity" row and can be pinned back the same way.

## Button states

Click the button to cycle through three states:

1. **Off** (crossed-out eye, dimmed icon): the window keeps its normal, fully opaque appearance.
2. **Dim when unfocused** (hollow eye on the highlighted button): the chat window becomes the configured opacity (default 70%) while it is not focused, and returns to fully opaque when it gets focus back.
3. **Always transparent** (solid eye on the highlighted button): the chat window stays at the configured opacity whether it is focused or not.

While the button is in the "dim when unfocused" or "always transparent" state, scroll the mouse wheel over it to adjust the opacity by 5% per notch.

- Both adjustable states share the same opacity value (default **70%**).
- The value is clamped between **50%** and **100%**; scrolling past either limit silently does nothing (no popup, no sound).
- The tooltip always shows the current opacity value and state, and follows Everywhere's UI language (English and Simplified Chinese are included).

The last selected state and opacity value are remembered across restarts (stored in the mod's data directory as `settings.json`).

## Usage notes

- Everywhere hides an unpinned chat window when it loses focus. To see the "dim when unfocused" effect, keep the chat window pinned (the pin button in the title bar or `Ctrl+D`).
- While the window is actually semi-transparent, the mod replaces the window's `AcrylicBlur` transparency level with `Transparent` so the content behind the window is shown clearly instead of being blurred; the original transparency level is restored once the window becomes opaque again.
- When the mod is disabled or unloaded, the chat window opacity is restored to 100% and all window event subscriptions are removed.

## Dependencies

This mod uses the official **Everywhere API** built-in mod (`everywhere.api`), which is enabled by default. No third-party dependency is required.

## Build

```bash
dotnet build -c Release -t:EverywherePack
```

## License

Apache-2.0 — see [LICENSE](LICENSE).