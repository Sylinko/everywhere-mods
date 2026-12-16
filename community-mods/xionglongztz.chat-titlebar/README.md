# Chat Title Bar API

<a href="https://everywhere.sylinko.com/mods/install/xionglongztz.chat-titlebar">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://everywhere.sylinko.com/badges/mod.svg?theme=dark&lang=en" />
    <img alt="Install in Everywhere" src="https://everywhere.sylinko.com/badges/mod.svg?theme=light&lang=en" height="42" />
  </picture>
</a>

Mod ID: `xionglongztz.chat-titlebar`

Lets other mods add buttons to the top-right corner of the Everywhere chat window title bar.
Contributed buttons are shown to the **left** of the built-in buttons (update, temporary chat,
history, new chat, pin, close); the window title automatically shrinks and truncates with an ellipsis.

## For consumer mods

1. Declare a dependency in your `.csproj` and reference this mod's assembly at compile time:

   ```xml
   <ItemGroup>
     <EverywhereModDependency Include="xionglongztz.chat-titlebar"
                              Version="[1.0.0,)"
                              Assemblies="xionglongztz.ChatTitleBar" />
     <ProjectReference Include="..\xionglongztz.chat-titlebar\ChatTitleBarApi.csproj"
                       Private="false"
                       ReferenceOutputAssembly="true" />
   </ItemGroup>
   ```

2. Subclass `ChatWindowTitleBarButton` (which is already a standard `Button` styled like the
   built-in title bar buttons), then register it and hand the returned token to
   `IModContext.Register(...)`:

   ```csharp
   public sealed class MyButton : ChatWindowTitleBarButton
   {
       public override string Id => "alice.my-button";

       public MyButton()
       {
           Content = new TablerIcon { Kind = TablerIconKind.Eye, Size = 16 };
           ToolTip.SetTip(this, "My button");
           Click += OnClick;
       }
   }

   // In IMod.InitializeAsync — Avalonia controls are UI-thread affine,
   // so create and register the button on the UI thread.
   await Dispatcher.UIThread.InvokeAsync(() =>
   {
       context.Register(ChatWindowTitleBar.Register(new MyButton()));
   });
   ```

Buttons are ordered left-to-right in registration order. Disposing the returned token removes the
button again (required for collectible hot-unload).

## Public API

- `ChatWindowTitleBarButton` — abstract base class for a standard title bar button.
- `ChatWindowTitleBar.Register(ChatWindowTitleBarButton)` — registers a button, returns a revocable token.
- `ChatWindowTitleBar.IsAvailable` / `ChatWindowTitleBar.Count` — diagnostics.

## License

Apache-2.0 — see [LICENSE](LICENSE).