<p align="center">
  <strong>简体中文</strong>　/　<a href="README.en.md">English</a>
</p>

<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/type-dark.png">
    <img src="docs/assets/type.png" width="354" alt="Skydive Voice">
  </picture>
</h1>

<p align="center">
  <strong>让 Windows 读出 Skydive 的新标注，你可以继续手上的操作。</strong><br>
  本地识别与朗读　·　无需框选　·　无需 API Key
</p>

<p align="center">
  <a href="https://github.com/Matrix-e/skydive-voice/releases/download/v0.1.0/SkydiveVoice-v0.1.0-windows-x64.zip"><strong>↓ 下载 Windows x64 便携版</strong></a>　·　<a href="https://github.com/Matrix-e/skydive-voice/releases/tag/v0.1.0">v0.1.0 测试版</a>　·　<a href="https://github.com/Matrix-e/skydive-voice/issues">反馈问题</a>
</p>

<p align="center">
  <img src="docs/assets/example.gif" width="900" alt="模拟标注先显示“先打开设置。”，随后追加“再选择声音。”。第二次只朗读新增的一句，前后共完成两次请求。">
</p>

**只读新加的那一句。** 图中标注先写着“先打开设置。”，后来多了“再选择声音。”。第二次只读后半句。动图使用自造标注和模拟窗口，时间经过剪辑。[查看静态窗口](docs/window.png)

> [!IMPORTANT]
> 首次启动会自动检测，符合条件的标注会通过默认音频设备出声。请先清除敏感标注。最小化后仍会检测，暂停或停止才会结束捕获。Windows 可能持续显示黄色边框。

## 第一次使用

需要 Windows 10 2004 或更高版本的 x64 系统、.NET Framework 4.8、Direct3D 11、Windows 窗口捕获、中文 OCR 和至少一种本地中文语音。**仅支持能提供独立标注图层的特定 Skydive 客户端**，其他版本可能一直保持静默。

1. 在[发布页](https://github.com/Matrix-e/skydive-voice/releases/tag/v0.1.0)下载 **SkydiveVoice-v0.1.0-windows-x64.zip**。程序未签名，请保留系统安全提示。可对照 [SHA-256](https://github.com/Matrix-e/skydive-voice/releases/download/v0.1.0/SHA256SUMS.txt) 核对文件，或从源码构建。
2. 完整解压到可写的独立目录，双击 `SkydiveVoice.exe`。在「本地音色」里选择声音，点「试听」。试听期间暂停检测，只播放内置短句。语速从 −10 到 +10，0 为标准语速。
3. 在 Skydive 中创建一条不含敏感信息的白底短标注，保持几秒。看到「已定位标注区域」后，观察「请求」和「引擎完成」是否增加。

| 操作 | 结果 |
| --- | --- |
| 按 `F8` 或点暂停、恢复 | 暂停时中断播放，保留已读记录。恢复后重新计数 |
| 按 `Esc` 或点停止 | 停止检测并清空已读记录。下次启用会重新判断当前标注 |
| 最小化 | 继续在托盘运行，双击托盘图标返回 |
| 关闭窗口 | 退出程序。下次启动沿用保存的模式、音色和语速 |

快捷键仅在主窗口有焦点时生效。升级前退出旧版，保留同目录下的 `SkydiveVoice.settings` 即可。

## 如果没有听到声音

| 窗口状态 | 可以怎么做 |
| --- | --- |
| 等待标注文字 | 当前图层为空。先在一块显示器上保留一条清晰的短标注 |
| 来源未确认、图层布局未确认 | 看原因和复查轮次。程序会自动复查。若一直未通过，可能不兼容当前客户端 |
| 标注不可见、发现多个候选 | 移开遮挡，确认另一块屏幕没有标注 |
| 已定位标注区域，但请求为 0 | 已找到区域，还没有提交朗读。等待文字稳定，或追加一小句 |
| 引擎完成增加，听不到声音 | 使用「试听」检查默认输出设备和应用音量。引擎完成只表示调用成功返回 |

## 隐私与兼容性

- 程序检查顶层窗口的身份和几何信息，仅捕获通过验证的独立标注窗口。只把可分离的单个标注区域送入 OCR。不会改为截取整个桌面或读取聊天正文。
- 使用 Windows 本机 OCR 和语音。程序不接入 Skydive API，不使用麦克风，不上传或保存标注正文、图像或录音。播放出来的内容可能被附近的人听到。
- 当前校验包族 `OpenAI.Codex_2p2nqsd0c76g0`、窗口类 `OpenAI.Skydive.Overlay`、样式、可见性、保护状态、布局和遮挡。双屏时只有一个图层含可分离标注、其他图层明确为空，才可能朗读。换屏重建可能再次读出相同内容。
- 小字、标点、快速擦除或图层反复变化可能导致错读、取消、漏读或重复。双屏间歇恢复仍待更多实机验证。便携版不含 Kokoro 模型、音色或推理环境，实验适配器尚未通过真实合成验收。

## 构建与反馈

在 Windows x64 的 PowerShell 中打开源码目录。使用系统自带的 C# 编译器、WinMetadata 和 System.Speech，无需 NuGet 还原。构建前请退出同目录的程序。

```powershell
.\build.cmd
.\test.cmd --window
.\test.cmd --core
.\test.cmd --restart
```

产物是根目录的 `SkydiveVoice.exe`。只检查编译可用 `.\build.cmd check`。上面三组测试使用模拟来源和临时设置。详见[开发说明](docs/development.md)。

[提交问题](https://github.com/Matrix-e/skydive-voice/issues)时，请附上系统版本、屏幕数量与缩放、状态、四项计数和复现步骤。请用自造短句，避免上传完整桌面、私人对话、录音或设置文件。

---

[MIT 许可证](LICENSE)　·　[更新记录](CHANGELOG.md)　·　[Logo 源文件](docs/assets/swift.svg)

独立非官方项目，与 OpenAI、Microsoft 无隶属关系。Copyright © 2026 Matrix-e and contributors.
