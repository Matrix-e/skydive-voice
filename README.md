# Skydive Voice

让 Windows 用本机中文语音读出 Skydive 屏幕标注。打开后可以切回原来的应用，不需要框选区域。标注逐步展开时，只朗读识别稳定的新增部分。

**Windows x64 · v0.1.0 公开测试版 · 非官方独立项目**

[下载 Windows 便携版](https://github.com/Matrix-e/skydive-voice/releases/download/v0.1.0/SkydiveVoice-v0.1.0-windows-x64.zip) · [版本说明与校验值](https://github.com/Matrix-e/skydive-voice/releases/tag/v0.1.0) · [反馈问题](https://github.com/Matrix-e/skydive-voice/issues)

> **首次打开会自动检测，符合条件的标注会通过默认设备出声。** 请先清除敏感标注，在适合播放声音的环境测试。暂停可结束捕获，最小化后仍在运行。

![Skydive Voice 模拟界面，当前已定位但尚未提交朗读，示例音色为 Microsoft Yaoyao](docs/window.png)

*界面示例使用模拟数据。可用音色取决于本机安装情况。*

## 开始使用

1. 准备 Windows 10 2004 或更高版本、.NET Framework 4.8、Windows 中文 OCR 和至少一种中文系统语音。需要支持 Windows 窗口捕获与 Direct3D 11。
2. 从上方版本页下载名称含 **windows-x64** 的压缩包。解压到有写入权限的独立目录，双击 `SkydiveVoice.exe`。程序未做代码签名，建议先核对 SHA-256，或自行从源码构建。请保留系统安全提示。
3. 选择本地音色，点击**试听**。试听只读内置短句，期间暂停标注检测。语速范围为 −10 到 +10，0 为标准语速。
4. 在支持的 Skydive 客户端创建一条无敏感内容的短标注，保持可见数秒。查看“本次朗读统计”里的请求和引擎完成次数。

| 操作 | 效果 |
| --- | --- |
| F8 或暂停、恢复按钮 | 暂停检测和朗读，保留已读记录。恢复时重新计数 |
| Esc 或停止按钮 | 结束检测和朗读，清空去重记录。下次启用重新判断当前标注 |
| 最小化 | 收到系统托盘，继续检测。双击托盘图标返回 |
| 关闭窗口 | 退出程序。下次打开沿用已保存的模式、音色和语速 |

快捷键仅在主窗口有焦点时生效。设置保存在同目录的 `SkydiveVoice.settings`。升级时退出旧版，保留设置文件。

## 兼容性和隐私

- 只支持使用特定独立标注窗口的客户端。当前校验包族 `OpenAI.Codex_2p2nqsd0c76g0` 和窗口类 `OpenAI.Skydive.Overlay`，还会检查窗口样式、可见性、保护状态、布局和遮挡。其他版本可能始终静默。
- 检查顶层窗口的身份与几何信息，仅通过 Windows 窗口捕获访问校验通过的独立图层。只将可分离的单个标注区域送入 OCR。没有整屏截图或聊天正文回退路径。不会绕过系统捕获提示，监控期间显示器可能持续出现黄框。
- 默认使用 Windows 本地 OCR 和语音，程序不接入 Skydive API，不使用麦克风，不上传或保存标注正文、图像、录音。语音会被附近的人听到。
- 双屏下只有一个图层含可分离的标注、其他图层明确为空时才可能朗读。多个候选、遮挡或来源不明确时保持静默。相同文字跨屏重建可能重新朗读。
- 这是早期版本。小字、标点、快速擦除和反复变化的图层可能导致漏读、错读、取消或重复。新版双屏间歇恢复仍需更多实机验证。安装包不含 Kokoro 权重、音色或推理环境，实验适配器尚未通过真实合成验收。

## 没有听到声音？

| 窗口显示 | 如何判断 |
| --- | --- |
| 等待标注文字 | 已连接的图层为空。试着只保留一条清晰、短小的白底标注 |
| 来源未确认、图层布局未确认 | 查看下方原因和复查轮次。程序会自动复查，无需反复启停 |
| 标注不可见、发现多个候选 | 移开遮挡，检查另一块屏幕是否仍有标注 |
| 已定位标注区域，请求为 0 | 尚未提交朗读。文字可能还不稳定，或没有新增内容 |
| 引擎完成增加，听不到声音 | 用试听检查默认输出设备和程序音量。引擎完成不保证扬声器实际发声 |

反馈时请提供系统版本、显示器数量和缩放、状态文字、四项计数和复现步骤。请用自造短句复现，不要上传私人聊天、完整桌面、设置文件或录音。

## 从源码构建

在 Windows x64 的 PowerShell 中，从仓库根目录执行以下命令。使用系统自带的 .NET Framework C# 编译器、WinMetadata 和 System.Speech，无需 NuGet 还原。构建前请关闭同目录中正在运行的程序。

```powershell
.\build.cmd
.\test.cmd --window
.\test.cmd --core
.\test.cmd --restart
```

产物是根目录的 `SkydiveVoice.exe`。只检查编译可用 `.\build.cmd check`。上面三组测试使用模拟来源和临时设置。开发细节及其他测试见[开发说明](docs/development.md)。

## English

Skydive Voice is an independent Windows utility that reads newly recognized Chinese text from a verified Skydive annotation window. It uses local Windows OCR and speech. It starts monitoring on first launch and may speak aloud. F8 pauses or resumes while the window has focus. Esc stops and clears the reading history. Capture borders may remain visible while monitoring. Only specific overlay builds are supported.

## 许可证

Copyright © 2026 Matrix-e and contributors. 本项目按 [MIT 许可证](LICENSE)（`MIT`）发布，不提供担保。项目与 OpenAI、Microsoft 没有官方隶属关系。
