# 语音识别（`everywhere.speech`）

面向 Everywhere 的可扩展语音输入基础模组。

## 主要功能

- 为聊天输入框与划词工具栏提供语音输入按钮及可配置快捷键（默认 `Ctrl+R`，支持点击切换与按住说话）。
- 基于 `miniaudio` 提供统一的麦克风设备选择、实时音量测试与轻量级 16 kHz 单声道音频采集管线。
- 在 **设置** 中注册 **语音识别** 分类，提供统一引擎选择器及派生引擎的嵌套设置承载能力。
- 内置 Windows（WinRT）与 macOS（Apple Speech）系统原生引擎，并作为 `everywhere.speech.sherpa-onnx` 等离线/第三方语音识别模组的共享基础依赖。
