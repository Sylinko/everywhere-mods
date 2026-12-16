# 聊天标题栏按钮扩展 API

<a href="https://everywhere.sylinko.com/mods/install/xionglongztz.chat-titlebar">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://everywhere.sylinko.com/badges/mod.svg?theme=dark&lang=zh" />
    <img alt="一键安装至 Everywhere" src="https://everywhere.sylinko.com/badges/mod.svg?theme=light&lang=zh" height="42" />
  </picture>
</a>

模组 ID：`xionglongztz.chat-titlebar`

允许其它模组在 Everywhere 聊天窗口标题栏右上角新增按钮。新增按钮显示在宿主内置按钮
（更新、临时会话、历史、新建、置顶、关闭）的**左侧**，窗口标题会自动让出位置并以省略号截断。

## 供其它模组使用

1. 在 `.csproj` 中声明依赖，并在编译期引用本模组的程序集：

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

2. 继承 `ChatWindowTitleBarButton`（它本身就是样式与内置标题栏按钮一致的标准 `Button`），
   注册按钮并把返回的 token 交给 `IModContext.Register(...)`：

   ```csharp
   public sealed class MyButton : ChatWindowTitleBarButton
   {
       public override string Id => "alice.my-button";

       public MyButton()
       {
           Content = new TablerIcon { Kind = TablerIconKind.Eye, Size = 16 };
           ToolTip.SetTip(this, "我的按钮");
           Click += OnClick;
       }
   }

   // 在 IMod.InitializeAsync 中 —— Avalonia 控件有 UI 线程亲和性，
   // 必须在 UI 线程创建并注册按钮。
   await Dispatcher.UIThread.InvokeAsync(() =>
   {
       context.Register(ChatWindowTitleBar.Register(new MyButton()));
   });
   ```

按钮按注册顺序从左到右排列。释放返回的 token 会移除按钮（可收集热卸载需要）。

## 公共 API

- `ChatWindowTitleBarButton` — 标准标题栏按钮的抽象基类。
- `ChatWindowTitleBar.Register(ChatWindowTitleBarButton)` — 注册按钮，返回可撤销的 token。
- `ChatWindowTitleBar.IsAvailable` / `ChatWindowTitleBar.Count` — 状态查询。

## 许可证

Apache-2.0，详见 [LICENSE](LICENSE)。