<p align="center">
  <a href="README.md">简体中文</a>　/　<strong>English</strong>
</p>

<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/type-dark.png">
    <img src="docs/assets/type.png" width="354" alt="Skydive Voice">
  </picture>
</h1>

<p align="center">
  <strong>Hear new Skydive annotations in Chinese while you keep working.</strong><br>
  Local OCR and speech · No manual selection · No API key
</p>

<p align="center">
  <a href="https://github.com/Matrix-e/skydive-voice/releases/download/v0.1.0/SkydiveVoice-v0.1.0-windows-x64.zip"><strong>↓ Download for Windows x64</strong></a>　·　<a href="https://github.com/Matrix-e/skydive-voice/releases/tag/v0.1.0">v0.1.0 beta</a>　·　<a href="https://github.com/Matrix-e/skydive-voice/issues">Report an issue</a>
</p>

<p align="center">
  <img src="docs/assets/example-en.gif" width="900" alt="Simulated example. The first annotation says Open settings. When Then select Sound appears, only that addition is read. Two requests complete.">
</p>

**Only the new words are read.** In this simulated example, the first line says “Open Settings.” When “Then select Sound” appears, the app reads just that addition. Timing is edited. [View the static window](docs/window.png)

> [!IMPORTANT]
> Monitoring starts on first launch. Annotations can be spoken aloud through your default audio device. Clear sensitive annotations first. Minimizing keeps monitoring active. Pause or stop to end capture. Windows may show a yellow border throughout capture.

## Get started

You need 64-bit Windows 10 version 2004 or later, .NET Framework 4.8, Direct3D 11, Windows window capture, Chinese OCR, and at least one local Chinese voice. **The app only recognizes specific Skydive clients that create a separate annotation overlay.** It may remain silent on other builds. The interface and voices are currently Chinese.

1. Download **SkydiveVoice-v0.1.0-windows-x64.zip** from the [release page](https://github.com/Matrix-e/skydive-voice/releases/tag/v0.1.0). The executable is unsigned. Keep Windows security prompts enabled. Check the [SHA-256 checksum](https://github.com/Matrix-e/skydive-voice/releases/download/v0.1.0/SHA256SUMS.txt) or build from source.
2. Extract the entire archive into a writable folder and open `SkydiveVoice.exe`. Choose a local voice under **本地音色** and click **试听** to hear a built-in sample. Monitoring pauses during preview. **语速** adjusts the speed from −10 to +10, with 0 at normal speed.
3. Create a short, non-sensitive annotation on a white background in Skydive. Leave it visible for a few seconds. Watch **请求** (requests) and **引擎完成** (engine completions). **取消** counts cancellations and **失败** counts failures.

| Control | What happens |
| --- | --- |
| `F8` or 暂停朗读 / 恢复朗读 | Pause monitoring and speech, keeping the reading history. Counters restart on resume. |
| `Esc` or 停止 | Stop monitoring and clear the reading history. The next start reevaluates visible text. |
| Minimize | Continue monitoring in the system tray. Double-click the tray icon to return. |
| Close | Quit. The saved mode, voice and speed carry over to the next launch. |

Keyboard shortcuts work while the window has focus. To upgrade, exit the app and keep `SkydiveVoice.settings` beside the executable.

## If you hear nothing

| What the window says | What to check |
| --- | --- |
| 等待标注文字 · Waiting for text | The overlay is empty. Try a single clear annotation on one monitor. |
| 来源未确认 / 图层布局未确认 · Unverified source or layout | Check the reason and retry counter. The app retries automatically. Persistent rejection may mean this client is unsupported. |
| 标注不可见 / 发现多个候选 · Obscured or ambiguous | Remove obstructions and clear annotations on the other monitor. |
| 已定位标注区域 · Located, with zero requests | The app found a region. Wait for stable text or add a short sentence. |
| Engine completions increase but there is no sound | Use **试听** to check the default output device and app volume. Completion reports engine success only. |

## Privacy and limitations

- Skydive Voice checks top-level window identity and geometry, then captures only verified overlay windows. Only a single isolated annotation region reaches OCR. There is no full-desktop capture fallback or chat reader.
- Windows handles OCR and speech locally. The app does not use the microphone or Skydive API, and it does not upload or save annotation text, images or audio. People nearby may hear the output.
- The verifier checks the package family `OpenAI.Codex_2p2nqsd0c76g0`, window class `OpenAI.Skydive.Overlay`, styles, visibility, capture protection, layout and occlusion. Across monitors, one layer must contain an isolated annotation and the others must be confirmed empty. Recreating the same text on another monitor can trigger another reading.
- Small text, punctuation, fast erasure and layout changes can cause errors, cancellations, missed words or repeats. Intermittent multi-monitor recovery needs more real-world testing. The portable package includes no Kokoro models, voices or runtime. The experimental adapter has yet to pass real synthesis tests.

## Build and contribute

Open PowerShell in the source directory on Windows x64. Close any copy running from that folder first. The build uses the system C# compiler, WinMetadata and System.Speech. No NuGet restore is required.

```powershell
.\build.cmd
.\test.cmd --window
.\test.cmd --core
.\test.cmd --restart
```

The output is `SkydiveVoice.exe` in the project root. Use `.\build.cmd check` for a separate compile check. The three test suites above use simulated sources and temporary preferences. See the [development notes in Chinese](docs/development.md).

When [reporting a problem](https://github.com/Matrix-e/skydive-voice/issues), include the Windows version, display count and scaling, status message, all four counters and steps to reproduce. Use a made-up sentence. Please leave out private messages, desktop screenshots, recordings and settings files.

---

[MIT License](LICENSE)　·　[Changelog in Chinese](CHANGELOG.md)　·　[Vector logo](docs/assets/swift.svg)

An independent, unofficial project with no affiliation to OpenAI or Microsoft. Copyright © 2026 Matrix-e and contributors.
