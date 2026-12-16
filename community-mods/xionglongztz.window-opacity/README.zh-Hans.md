# 窗口透明度

<a href="https://everywhere.sylinko.com/mods/install/xionglongztz.window-opacity">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://everywhere.sylinko.com/badges/mod.svg?theme=dark&lang=zh" />
    <img alt="一键安装至 Everywhere" src="https://everywhere.sylinko.com/badges/mod.svg?theme=light&lang=zh" height="42" />
  </picture>
</a>

模组 ID：`xionglongztz.window-opacity`

在 Everywhere 聊天窗口标题栏右上角（内置按钮左侧）添加一个按钮，用来控制聊天窗口的透明度。

## 按钮状态

点击按钮可在三种状态间循环切换：

1. **关闭**（打叉的眼睛）：窗口保持宿主默认的完全不透明外观。
2. **失焦时变暗**（实心眼睛 + 按钮外圈的主题强调色圆环，效果与"固定窗口"按钮的置顶状态一致）：聊天窗口失去焦点时变为设定的透明度（默认 70%），恢复焦点时恢复不透明。
3. **始终透明**（强调色实心圆形底色 + 自适应前景色的实心眼睛）：无论窗口是否有焦点，都保持设定的透明度。

当按钮处于"失焦时变暗"或"始终透明"状态时，把鼠标放在按钮上滚动滚轮即可每次调整 5% 的透明度。

- 两种可调状态共用同一个透明度数值（默认 **70%**）。
- 透明度数值被钳位在 **50%–100%** 之间；继续向 100% 以上或 50% 以下滚动时静默不生效（不弹窗、不发声）。
- 鼠标悬停的 Tooltip 会显示当前的透明度数值，且跟随 Everywhere 的界面语言（内置英文与简体中文）。

上次选择的状态与透明度数值会被记住，重启后保留（保存在模组数据目录的 `settings.json` 中）。

## 使用提示

- Everywhere 在聊天窗口未置顶时会于失焦时直接隐藏窗口。想看到"失焦时变暗"的效果，请把聊天窗口置顶（标题栏的置顶按钮或 `Ctrl+D`）。
- 当窗口真正处于半透明状态时，模组会把窗口的 `AcrylicBlur` 透明级别替换为 `Transparent`，让窗口背后的内容清晰可见而不再被高斯模糊；窗口恢复不透明后还原宿主原本的透明级别。
- 禁用或卸载模组时，聊天窗口的透明度会恢复为 100%，并移除所有窗口事件监听。

## 依赖

本模组依赖**聊天标题栏按钮扩展 API**模组（`xionglongztz.chat-titlebar`）。

## 构建

```bash
dotnet build -c Release -t:EverywherePack
```

## 许可证

Apache-2.0，详见 [LICENSE](LICENSE)。