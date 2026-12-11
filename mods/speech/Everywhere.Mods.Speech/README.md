# Speech Recognition (`everywhere.speech`)

Extensible voice input base mod for Everywhere.

## Features

- Adds voice input buttons and configurable shortcuts (`Ctrl+R` by default, supporting toggle or push-to-talk) to the chat composer and text selection toolbar.
- Provides a unified microphone selector with live input level testing and lightweight 16 kHz mono capture powered by `miniaudio`.
- Registers a **Speech Recognition** category in **Settings** with an extensible engine selector and nested engine-specific settings.
- Includes built-in native speech engines on Windows (WinRT) and macOS (Apple Speech), and serves as the shared base contract for third-party or offline ASR engine mods such as `everywhere.speech.sherpa-onnx`.
